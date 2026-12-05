using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using NSubstitute;
using OpenFeature.Flagd.Grpc.Sync;
using OpenFeature.Model;
using OpenFeature.Providers.Flagd.Core;
using OpenFeature.Providers.Flagd.Resolver.InProcess;
using Xunit;

namespace OpenFeature.Providers.Flagd.Test.Resolver.InProcess;

public class InProcessResolverTests
{
    [Fact]
    public async Task Init_CancelledAttemptCanBeRetried_AndSuccessfulStreamOutlivesCallerToken()
    {
        var client = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var firstReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var secondReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondWaiting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        firstReader.MoveNext(Arg.Any<CancellationToken>()).Returns(call =>
        {
            firstStarted.TrySetResult(true);
            return Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()).ContinueWith(_ => false, TaskScheduler.Default);
        });
        var reads = 0;
        secondReader.Current.Returns(new SyncFlagsResponse { FlagConfiguration = Utils.validFlagConfig });
        secondReader.MoveNext(Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (Interlocked.Increment(ref reads) == 1)
                return Task.FromResult(true);
            var token = call.Arg<CancellationToken>();
            secondWaiting.TrySetResult(token);
            return Task.Delay(Timeout.Infinite, token).ContinueWith(_ => false, TaskScheduler.Default);
        });
        var firstCall = new AsyncServerStreamingCall<SyncFlagsResponse>(firstReader, null, null, null, null, null);
        var secondCall = new AsyncServerStreamingCall<SyncFlagsResponse>(secondReader, null, null, null, null, null);
        client.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>())
            .Returns(firstCall, secondCall);
        var resolver = new InProcessResolver(client, FlagdConfig.Builder().Build(), new FlagdCore());
        using var firstCancellation = new CancellationTokenSource();
        using var secondCancellation = new CancellationTokenSource();
        resolver.ProviderEvent += (_, evt) =>
        {
            if (evt.EventType == Constant.ProviderEventTypes.ProviderConfigurationChanged)
                secondCancellation.Cancel();
        };

        var firstInit = resolver.Init(firstCancellation.Token);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        firstCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstInit);

        await resolver.Init(secondCancellation.Token).WaitAsync(TimeSpan.FromSeconds(10));
        var streamToken = await secondWaiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(secondCancellation.IsCancellationRequested);
        Assert.False(streamToken.IsCancellationRequested);
        await resolver.Shutdown();
        Assert.True(streamToken.IsCancellationRequested);
    }

    [Fact]
    public async Task HandleEvents_CallsFlagdProviderEventHandler()
    {
        // Arrange
        var responses = new List<SyncFlagsResponse>()
        {
            new SyncFlagsResponse()
            {
                FlagConfiguration = Utils.validFlagConfig,
                SyncContext = new Google.Protobuf.WellKnownTypes.Struct()
                {
                    Fields =
                    {
                        { "source-selector", Google.Protobuf.WellKnownTypes.Value.ForString("source-selector-value") }
                    }
                }
            }
        };

        var core = new FlagdCore();
        var (mockGrpcClient, asyncStreamReader) = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder()
            .WithCache(true)
            .WithMaxEventStreamRetries(1)
            .WithSourceSelector("source-selector")
            .Build();

        FlagdProviderEvent flagdProviderEvent = null;
        var resolver = new InProcessResolver(mockGrpcClient, config, core);
        // The mocked stream keeps returning the same configuration. Only the first sync changes flags, so keep
        // that event: the later ones report no changed flags.
        resolver.ProviderEvent += (sender, evt) =>
        {
            if (evt.EventType == Constant.ProviderEventTypes.ProviderConfigurationChanged)
            {
                Interlocked.CompareExchange(ref flagdProviderEvent, evt, null);
            }
        };

        // Act
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        resolver.Init();
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed

        // Assert
        await Utils.AssertUntilAsync((ct) => { Assert.NotNull(flagdProviderEvent); return Task.CompletedTask; });

        Assert.Equal(Constant.ProviderEventTypes.ProviderConfigurationChanged, flagdProviderEvent.EventType);
        Assert.Contains("validFlag", flagdProviderEvent.FlagsChanged);
        Assert.Contains("source-selector-value", flagdProviderEvent.SyncMetadata["source-selector"].AsString);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task HandleEvents_ReportsOnlyTheFlagsASyncChanged()
    {
        // Arrange
        const string flagB = @"""flagB"": { ""state"": ""ENABLED"", ""variants"": { ""on"": true, ""off"": false }, ""defaultVariant"": ""{0}"" }";
        const string flagA = @"""flagA"": { ""state"": ""ENABLED"", ""variants"": { ""on"": true, ""off"": false }, ""defaultVariant"": ""on"" }";
        var responses = new[]
        {
            new SyncFlagsResponse() { FlagConfiguration = "{ \"flags\": { " + flagA + ", " + flagB.Replace("{0}", "on") + " } }" },
            // Only flagB changes.
            new SyncFlagsResponse() { FlagConfiguration = "{ \"flags\": { " + flagA + ", " + flagB.Replace("{0}", "off") + " } }" },
        };

        var mockGrpcClient = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var asyncStreamReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var index = -1;
        asyncStreamReader.MoveNext(Arg.Any<CancellationToken>()).Returns(callInfo =>
        {
            if (Interlocked.Increment(ref index) < responses.Length)
            {
                return Task.FromResult(true);
            }
            // Keep the stream open after the two syncs, as flagd does, until the resolver shuts down.
            return Task.Delay(Timeout.Infinite, callInfo.Arg<CancellationToken>())
                .ContinueWith(_ => false, TaskScheduler.Default);
        });
        asyncStreamReader.Current.Returns(_ => responses[Volatile.Read(ref index)]);
        var grpcEventStreamResp = new AsyncServerStreamingCall<SyncFlagsResponse>(asyncStreamReader, null, null, null, null, null);
        mockGrpcClient.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>()).Returns(grpcEventStreamResp);

        var config = FlagdConfig.Builder()
            .WithMaxEventStreamRetries(1)
            .Build();

        var events = new ConcurrentQueue<FlagdProviderEvent>();
        var resolver = new InProcessResolver(mockGrpcClient, config, new FlagdCore());
        resolver.ProviderEvent += (sender, evt) =>
        {
            if (evt.EventType == Constant.ProviderEventTypes.ProviderConfigurationChanged)
            {
                events.Enqueue(evt);
            }
        };

        // Act
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        resolver.Init();
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed

        // Assert
        await Utils.AssertUntilAsync((ct) => { Assert.Equal(2, events.Count); return Task.CompletedTask; });

        var received = events.ToArray();
        Assert.Equal(new[] { "flagA", "flagB" }, received[0].FlagsChanged.OrderBy(key => key));
        Assert.Equal(new[] { "flagB" }, received[1].FlagsChanged);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task HandleEvents_WhenRpcErrors_CallsFlagdProviderEventHandler()
    {
        // Arrange
        var core = new FlagdCore();
        var (mockGrpcClient, asyncStreamReader) = SetupGrpcStream(new List<SyncFlagsResponse>());

        asyncStreamReader.MoveNext(Arg.Any<CancellationToken>())
            .Returns(x => { throw new RpcException(new Status(StatusCode.Internal, "Unable to fetch flags")); }, x => Task.FromResult(false));

        var config = FlagdConfig.Builder()
            .WithCache(true)
            .WithMaxEventStreamRetries(1)
            .WithSourceSelector("source-selector")
            .Build();

        FlagdProviderEvent flagdProviderEvent = null;
        var resolver = new InProcessResolver(mockGrpcClient, config, core);
        resolver.ProviderEvent += (sender, evt) => flagdProviderEvent = evt;

        // Act
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        resolver.Init();
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed

        // Assert
        await Utils.AssertUntilAsync((ct) => { Assert.NotNull(flagdProviderEvent); return Task.CompletedTask; });

        Assert.Equal(Constant.ProviderEventTypes.ProviderError, flagdProviderEvent.EventType);
        Assert.Empty(flagdProviderEvent.FlagsChanged);
        Assert.Equal(Structure.Empty, flagdProviderEvent.SyncMetadata);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task HandleEvents_WhenRpcCancelled_DoesNotCallFlagdProviderEventHandler()
    {
        // Arrange
        var core = new FlagdCore();
        var (mockGrpcClient, asyncStreamReader) = SetupGrpcStream(new List<SyncFlagsResponse>());

        asyncStreamReader.MoveNext(Arg.Any<CancellationToken>())
            .Returns(x => { throw new RpcException(new Status(StatusCode.Cancelled, "Request cancelled")); }, x => Task.FromResult(false));

        var config = FlagdConfig.Builder()
            .WithCache(true)
            .WithMaxEventStreamRetries(1)
            .WithSourceSelector("source-selector")
            .Build();

        var counter = 0;
        var resolver = new InProcessResolver(mockGrpcClient, config, core);
        resolver.ProviderEvent += (sender, evt) => { counter++; };

        // Act
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        resolver.Init();
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed

        // Assert
        await Utils.AssertUntilAsync((ct) => { Assert.Equal(0, counter); return Task.CompletedTask; });

        await resolver.Shutdown();
    }

    private static (FlagSyncService.FlagSyncServiceClient, IAsyncStreamReader<SyncFlagsResponse>) SetupGrpcStream(List<SyncFlagsResponse> responses)
    {
        var mockGrpcClient = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var asyncStreamReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();

        var enumerator = responses.GetEnumerator();
        asyncStreamReader.MoveNext(Arg.Any<CancellationToken>()).Returns(enumerator.MoveNext());
        asyncStreamReader.Current.Returns(_ => enumerator.Current);

        var grpcEventStreamResp = new AsyncServerStreamingCall<SyncFlagsResponse>(asyncStreamReader, null, null, null, null, null);
        mockGrpcClient.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>()).Returns(grpcEventStreamResp);

        return (mockGrpcClient, asyncStreamReader);
    }

    [Fact]
    public void InProcessResolver_UsesDefaultRetryBackoffValues()
    {
        // Arrange
        var config = FlagdConfig.Builder().Build();

        // Act
        var core = new FlagdCore();
        var resolver = new InProcessResolver(config, core);

        // Assert
        // Default backoff is 1000ms / 1000 = 1 second
        // We can't directly access private fields, but we can verify the behavior through reflection if needed
        // For now, this test documents the expected behavior
        Assert.Equal(FlagdConfig.RetryBackoffMsDefault, config.RetryBackoffMs);
        Assert.Equal(FlagdConfig.RetryBackoffMaxMsDefault, config.RetryBackoffMaxMs);
    }

    [Fact]
    public void InProcessResolver_UsesCustomRetryBackoffValues()
    {
        // Arrange
        var config = FlagdConfig.Builder()
            .WithRetryBackoffMs(500)
            .WithRetryBackoffMaxMs(5000)
            .Build();

        // Act
        var core = new FlagdCore();
        var resolver = new InProcessResolver(config, core);

        // Assert
        Assert.Equal(500, config.RetryBackoffMs);
        Assert.Equal(5000, config.RetryBackoffMaxMs);
    }
}
