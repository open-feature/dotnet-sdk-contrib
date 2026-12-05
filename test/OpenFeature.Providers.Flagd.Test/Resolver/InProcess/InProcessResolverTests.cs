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
        using var firstCall = CreateStreamingCall(firstReader);
        using var secondCall = CreateStreamingCall(secondReader);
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
        await Utils.WaitWithTimeoutAsync(firstStarted.Task);
        firstCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstInit);

        await Utils.WaitWithTimeoutAsync(resolver.Init(secondCancellation.Token));
        var streamToken = await Utils.WaitWithTimeoutAsync(secondWaiting.Task);
        Assert.True(secondCancellation.IsCancellationRequested);
        Assert.False(streamToken.IsCancellationRequested);
        await resolver.Shutdown();
        Assert.True(streamToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Init_CancelledWhileFirstResponseIsBeingApplied_CompletesAndPublishes()
    {
        var client = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var reader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        reader.MoveNext(Arg.Any<CancellationToken>()).Returns(callInfo =>
        {
            if (Interlocked.Increment(ref reads) == 1)
                return Task.FromResult(true);
            return Task.Delay(Timeout.Infinite, callInfo.Arg<CancellationToken>()).ContinueWith(_ => false, TaskScheduler.Default);
        });
        // The caller cancels once the stream has accepted the response, but before the response is applied.
        reader.Current.Returns(_ =>
        {
            cancellation.Cancel();
            return new SyncFlagsResponse { FlagConfiguration = Utils.validFlagConfig };
        });
        using var call = CreateStreamingCall(reader);
        client.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>())
            .Returns(call);
        var core = new FlagdCore();
        var resolver = new InProcessResolver(client, FlagdConfig.Builder().Build(), core);
        var published = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        resolver.ProviderEvent += (_, evt) =>
        {
            if (evt.EventType == Constant.ProviderEventTypes.ProviderConfigurationChanged)
                published.TrySetResult(true);
        };

        // An attempt either reports cancellation or publishes, never both. Here the stream got there first.
        await Utils.WaitWithTimeoutAsync(resolver.Init(cancellation.Token));

        await Utils.WaitWithTimeoutAsync(published.Task);
        Assert.Equal(new[] { "validFlag" }, core.GetFlagKeys());
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_CancelledAttempt_DoesNotApplyLateResponseOverRetry()
    {
        const string retryFlagConfig = @"{ ""flags"": { ""retryFlag"": { ""state"": ""ENABLED"", ""variants"": { ""on"": true, ""off"": false }, ""defaultVariant"": ""on"" } } }";
        var client = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var cancelledReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var retryReader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var cancelledReadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Deliberately without RunContinuationsAsynchronously, see CompleteReadInlineAsync.
        var cancelledRead = new TaskCompletionSource<bool>();
        cancelledReader.Current.Returns(new SyncFlagsResponse { FlagConfiguration = Utils.validFlagConfig });
        cancelledReader.MoveNext(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cancelledReadStarted.TrySetResult(true);
            return cancelledRead.Task;
        });
        var retryReads = 0;
        retryReader.Current.Returns(new SyncFlagsResponse { FlagConfiguration = retryFlagConfig });
        retryReader.MoveNext(Arg.Any<CancellationToken>()).Returns(callInfo =>
        {
            if (Interlocked.Increment(ref retryReads) == 1)
                return Task.FromResult(true);
            return Task.Delay(Timeout.Infinite, callInfo.Arg<CancellationToken>()).ContinueWith(_ => false, TaskScheduler.Default);
        });
        using var cancelledCall = CreateStreamingCall(cancelledReader);
        using var retryCall = CreateStreamingCall(retryReader);
        client.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>())
            .Returns(cancelledCall, retryCall);
        var core = new FlagdCore();
        var resolver = new InProcessResolver(client, FlagdConfig.Builder().Build(), core);
        var events = new ConcurrentQueue<FlagdProviderEvent>();
        var retryPublished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        resolver.ProviderEvent += (_, evt) =>
        {
            events.Enqueue(evt);
            retryPublished.TrySetResult(true);
        };
        using var cancellation = new CancellationTokenSource();

        // The first attempt is cancelled while its stream still has a read outstanding.
        var cancelledInit = resolver.Init(cancellation.Token);
        await Utils.WaitWithTimeoutAsync(cancelledReadStarted.Task);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Utils.WaitWithTimeoutAsync(cancelledInit));

        // The retry loads its own configuration.
        await Utils.WaitWithTimeoutAsync(resolver.Init());
        await Utils.WaitWithTimeoutAsync(retryPublished.Task);

        // Only now does the cancelled attempt's read complete with a response.
        await CompleteReadInlineAsync(() => cancelledRead.SetResult(true));

        Assert.Equal(new[] { "retryFlag" }, core.GetFlagKeys());
        Assert.Single(events);
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_CancelledAttempt_DoesNotRaiseErrorForLateStreamFailure()
    {
        var client = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var reader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        var readStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Deliberately without RunContinuationsAsynchronously, see CompleteReadInlineAsync.
        var read = new TaskCompletionSource<bool>();
        reader.MoveNext(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            readStarted.TrySetResult(true);
            return read.Task;
        });
        using var call = CreateStreamingCall(reader);
        client.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>())
            .Returns(call);
        var resolver = new InProcessResolver(client, FlagdConfig.Builder().Build(), new FlagdCore());
        var events = new ConcurrentQueue<FlagdProviderEvent>();
        resolver.ProviderEvent += (_, evt) => events.Enqueue(evt);
        using var cancellation = new CancellationTokenSource();

        var cancelledInit = resolver.Init(cancellation.Token);
        await Utils.WaitWithTimeoutAsync(readStarted.Task);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Utils.WaitWithTimeoutAsync(cancelledInit));

        // Only now does the cancelled attempt's read fail with a transient error.
        await CompleteReadInlineAsync(() => read.SetException(new RpcException(new Status(StatusCode.Unavailable, "Unable to fetch flags"))));

        Assert.Empty(events);
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_WhenErrorHandlerThrows_FailsInsteadOfHanging()
    {
        var client = Substitute.For<FlagSyncService.FlagSyncServiceClient>();
        var reader = Substitute.For<IAsyncStreamReader<SyncFlagsResponse>>();
        reader.MoveNext(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new RpcException(new Status(StatusCode.Unavailable, "Unable to fetch flags"))));
        using var call = CreateStreamingCall(reader);
        client.SyncFlags(Arg.Any<SyncFlagsRequest>(), Arg.Any<Grpc.Core.Metadata>(), null, Arg.Any<CancellationToken>())
            .Returns(call);
        var resolver = new InProcessResolver(client, FlagdConfig.Builder().Build(), new FlagdCore());
        resolver.ProviderEvent += (_, _) => throw new InvalidOperationException("The handler failed.");

        // Init can no longer be cancelled once its stream reports the error, so the failing handler has to fail it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Utils.WaitWithTimeoutAsync(resolver.Init()));
        await resolver.Shutdown();
    }

    // The stream loop awaits its reads without capturing a context, so completing a read from a thread-pool
    // thread resumes the loop inline, provided that the read's TaskCompletionSource does not run continuations
    // asynchronously. The loop has then handled the outcome by the time the returned task completes, which is
    // what lets a test assert that nothing was published. Completing the read from the test body would not be
    // reliable: the test may still be running on xunit's SynchronizationContext, which prevents the inlining.
    private static Task CompleteReadInlineAsync(Action completeRead) => Task.Run(completeRead);

    // The tests dispose the calls they create, which needs a dispose action: disposing a call that was created
    // without one throws.
    private static AsyncServerStreamingCall<SyncFlagsResponse> CreateStreamingCall(IAsyncStreamReader<SyncFlagsResponse> reader)
    {
        return new AsyncServerStreamingCall<SyncFlagsResponse>(reader, null, null, null, () => { });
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
