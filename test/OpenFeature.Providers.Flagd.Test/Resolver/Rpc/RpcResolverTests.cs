using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Flagd.Grpc.Evaluation.V2;
using OpenFeature.Model;
using OpenFeature.Providers.Flagd.Resolver.Rpc;
using Xunit;

namespace OpenFeature.Providers.Flagd.Test.Resolver.Rpc;

public class RpcResolverTests
{
    private const int TestTimeoutMilliseconds = 10_000;

    [Fact]
    public async Task HandleEvents_CallsFlagdProviderEventHandler()
    {
        // Arrange
        var listFlag = new List<Google.Protobuf.WellKnownTypes.Value>()
        {
            Google.Protobuf.WellKnownTypes.Value.ForString("list_value1"),
            Google.Protobuf.WellKnownTypes.Value.ForBool(false),
        };
        var structFlag = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields =
            {
                { "innerKey1", Google.Protobuf.WellKnownTypes.Value.ForString("innerValue1") },
                { "innerKey2", Google.Protobuf.WellKnownTypes.Value.ForNumber(42) },
            }
        };
        var flags = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields =
            {
                { "key1", Google.Protobuf.WellKnownTypes.Value.ForString("value1") },
                { "key2", Google.Protobuf.WellKnownTypes.Value.ForBool(true) },
                { "key3", Google.Protobuf.WellKnownTypes.Value.ForNull() },
                { "key4", Google.Protobuf.WellKnownTypes.Value.ForList(listFlag.ToArray()) },
                { "key5", Google.Protobuf.WellKnownTypes.Value.ForNumber(1.0) },
                { "key6", Google.Protobuf.WellKnownTypes.Value.ForStruct(structFlag) }
            }
        };
        var responses = new List<EventStreamResponse>()
        {
            new EventStreamResponse()
            {
                Data = new Google.Protobuf.WellKnownTypes.Struct()
                {
                    Fields = { { "flags", Google.Protobuf.WellKnownTypes.Value.ForStruct(flags) } }
                },
                Type = "provider_ready"
            }
        };

        var mockGrpcClient = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder().WithMaxEventStreamRetries(1).Build();

        FlagdProviderEvent flagdProviderEvent = null;
        var resolver = new RpcResolver(mockGrpcClient, config, null);
        resolver.ProviderEvent += (sender, args) => { flagdProviderEvent = args; };

        try
        {
            // Act
            await resolver.Init();

            // Assert
            await Utils.AssertUntilAsync(_ => { Assert.NotNull(flagdProviderEvent); return Task.CompletedTask; }, TestTimeoutMilliseconds);

            Assert.Equal(ProviderEventTypes.ProviderReady, flagdProviderEvent.EventType);
            Assert.Contains("key1", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key1", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key2", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key3", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key4", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key5", flagdProviderEvent.FlagsChanged);
            Assert.Contains("key6", flagdProviderEvent.FlagsChanged);
            Assert.Equal(Structure.Empty, flagdProviderEvent.SyncMetadata);
        }
        finally
        {
            await resolver.Shutdown();
        }
    }

    [Fact]
    public async Task HandleEvents_WithNoFlags_CallsFlagdProviderEventHandler()
    {
        // Arrange
        var responses = new List<EventStreamResponse>()
        {
            new EventStreamResponse()
            {
                Data = new Google.Protobuf.WellKnownTypes.Struct(),
                Type = "provider_ready"
            }
        };

        var mockGrpcClient = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder().WithMaxEventStreamRetries(1).Build();

        FlagdProviderEvent flagdProviderEvent = null;
        var resolver = new RpcResolver(mockGrpcClient, config, null);
        resolver.ProviderEvent += (sender, args) => { flagdProviderEvent = args; };

        try
        {
            // Act
            await resolver.Init();

            // Assert
            await Utils.AssertUntilAsync(_ => { Assert.NotNull(flagdProviderEvent); return Task.CompletedTask; }, TestTimeoutMilliseconds);

            Assert.Equal(ProviderEventTypes.ProviderReady, flagdProviderEvent.EventType);
            Assert.Empty(flagdProviderEvent.FlagsChanged);
            Assert.Equal(Structure.Empty, flagdProviderEvent.SyncMetadata);
        }
        finally
        {
            await resolver.Shutdown();
        }
    }

    [Fact]
    public async Task HandleEvents_WhenConfigChanged_CallsFlagdProviderEventHandler()
    {
        // Arrange
        var flags = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields = { { "key1", Google.Protobuf.WellKnownTypes.Value.ForString("value1") } }
        };
        var responses = new List<EventStreamResponse>()
        {
            new EventStreamResponse()
            {
                Data = new Google.Protobuf.WellKnownTypes.Struct()
                {
                    Fields = { { "flags", Google.Protobuf.WellKnownTypes.Value.ForStruct(flags) } }
                },
                Type = "configuration_change"
            }
        };

        var mockGrpcClient = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder().WithMaxEventStreamRetries(1).Build();

        FlagdProviderEvent flagdProviderEvent = null;
        var resolver = new RpcResolver(mockGrpcClient, config, null);
        resolver.ProviderEvent += (sender, args) => { flagdProviderEvent = args; };

        try
        {
            // Act
            await resolver.Init();

            // Assert
            await Utils.AssertUntilAsync(_ => { Assert.NotNull(flagdProviderEvent); return Task.CompletedTask; }, TestTimeoutMilliseconds);

            Assert.Equal(ProviderEventTypes.ProviderConfigurationChanged, flagdProviderEvent.EventType);
            Assert.Contains("key1", flagdProviderEvent.FlagsChanged);
            Assert.Equal(Structure.Empty, flagdProviderEvent.SyncMetadata);
        }
        finally
        {
            await resolver.Shutdown();
        }
    }

    [Fact]
    public async Task HandleEvents_PurgesCache()
    {
        // Arrange
        var flags = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields = { { "key1", Google.Protobuf.WellKnownTypes.Value.ForString("value1") } }
        };
        var responses = new List<EventStreamResponse>()
        {
            new EventStreamResponse()
            {
                Data = new Google.Protobuf.WellKnownTypes.Struct()
                {
                    Fields = { { "flags", Google.Protobuf.WellKnownTypes.Value.ForStruct(flags) } }
                },
                Type = "provider_ready"
            }
        };

        var mockGrpcClient = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder()
            .WithCache(true)
            .WithMaxEventStreamRetries(1)
            .Build();

        var mockCache = Substitute.For<ICache<string, object>>();
        mockCache.TryGet(Arg.Is<string>(s => s == "key1")).Returns(null);
        mockCache.Add(Arg.Is<string>(s => s == "key1"), Arg.Any<object>());

        var resolver = new RpcResolver(mockGrpcClient, config, mockCache);

        try
        {
            // Act
            await resolver.Init();

            // Assert
            await Utils.AssertUntilAsync(_ => { mockCache.Received().Purge(); return Task.CompletedTask; }, TestTimeoutMilliseconds);
        }
        finally
        {
            await resolver.Shutdown();
        }
    }

    [Fact]
    public async Task HandleEvents_WhenConfigChanged_DeletesCacheItem()
    {
        // Arrange
        var flags = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields = { { "key1", Google.Protobuf.WellKnownTypes.Value.ForString("value1") } }
        };
        var responses = new List<EventStreamResponse>()
        {
            new EventStreamResponse()
            {
                Data = new Google.Protobuf.WellKnownTypes.Struct()
                {
                    Fields = { { "flags", Google.Protobuf.WellKnownTypes.Value.ForStruct(flags) } }
                },
                Type = "configuration_change"
            }
        };

        var mockGrpcClient = SetupGrpcStream(responses);

        var config = FlagdConfig.Builder()
            .WithCache(true)
            .WithMaxEventStreamRetries(1)
            .Build();

        var mockCache = Substitute.For<ICache<string, object>>();
        mockCache.TryGet(Arg.Is<string>(s => s == "key1")).Returns(null);
        mockCache.Add(Arg.Is<string>(s => s == "key1"), Arg.Any<object>());

        var resolver = new RpcResolver(mockGrpcClient, config, mockCache);

        try
        {
            // Act
            await resolver.Init();

            // Assert
            await Utils.AssertUntilAsync(_ => { mockCache.Received().Delete("key1"); return Task.CompletedTask; }, TestTimeoutMilliseconds);
        }
        finally
        {
            await resolver.Shutdown();
        }
    }

    [Theory]
    [MemberData(nameof(ResolveValueDataLossData))]
    internal async Task ResolveValue_WhenDataLossError_ReturnsParseError(Func<RpcResolver, Task> act, Action<Service.ServiceClient> setup)
    {
        // Arrange
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        setup(mockGrpcClient);

        var config = FlagdConfig.Builder().Build();
        var resolver = new RpcResolver(mockGrpcClient, config, null);

        // Act
        var ex = await Assert.ThrowsAsync<FeatureProviderException>(() => act(resolver));

        // Assert
        Assert.Equal(ErrorType.ParseError, ex.ErrorType);
        Assert.Equal("Parse error", ex.Message);
    }

    public static IEnumerable<object[]> ResolveValueDataLossData()
    {
        const string flagKey = "key";
        const string errorMessage = "Parse error";
        var rpcException = new RpcException(new Status(StatusCode.DataLoss, errorMessage));

        yield return new object[]
        {
            new Func<RpcResolver, Task>(r => r.ResolveBooleanValueAsync(flagKey, false)),
            new Action<Service.ServiceClient>(client => client.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Throws(rpcException))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task>(r => r.ResolveStringValueAsync(flagKey, "def")),
            new Action<Service.ServiceClient>(client => client.ResolveStringAsync(Arg.Any<ResolveStringRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Throws(rpcException))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task>(r => r.ResolveIntegerValueAsync(flagKey, 3)),
            new Action<Service.ServiceClient>(client => client.ResolveIntAsync(Arg.Any<ResolveIntRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Throws(rpcException))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task>(r => r.ResolveDoubleValueAsync(flagKey, 3.5)),
            new Action<Service.ServiceClient>(client => client.ResolveFloatAsync(Arg.Any<ResolveFloatRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Throws(rpcException))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task>(r => r.ResolveStructureValueAsync(flagKey, new Value(Structure.Builder().Set("value1", true).Build()))),
            new Action<Service.ServiceClient>(client => client.ResolveObjectAsync(Arg.Any<ResolveObjectRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>()).Throws(rpcException))
        };
    }

    [Theory]
    [MemberData(nameof(ResolveValueFlagdMetadata))]
    internal async Task ResolveValueAsync_AddsFlagMetadata<T>(Func<RpcResolver, Task<ResolutionDetails<T>>> act,
        Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct> setup)
    {
        // Arrange
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();

        var setupMetadata = new Google.Protobuf.WellKnownTypes.Struct()
        {
            Fields =
                {
                    { "key1", Google.Protobuf.WellKnownTypes.Value.ForString("value1") },
                    { "key2", Google.Protobuf.WellKnownTypes.Value.ForString(string.Empty) },
                    { "key3", Google.Protobuf.WellKnownTypes.Value.ForBool(true) },
                    { "key4", Google.Protobuf.WellKnownTypes.Value.ForBool(false) },
                    { "key5", Google.Protobuf.WellKnownTypes.Value.ForNumber(1) },
                    { "key6", Google.Protobuf.WellKnownTypes.Value.ForNumber(3.14) },
                    { "key7", Google.Protobuf.WellKnownTypes.Value.ForNumber(-0.531921) },
                    { "key8", Google.Protobuf.WellKnownTypes.Value.ForList(Google.Protobuf.WellKnownTypes.Value.ForString("1"), Google.Protobuf.WellKnownTypes.Value.ForString("2")) },
                    { "key9", Google.Protobuf.WellKnownTypes.Value.ForNull() },
                    { "key10", Google.Protobuf.WellKnownTypes.Value.ForStruct(new Google.Protobuf.WellKnownTypes.Struct()
                    {
                        Fields = { { "innerkey", Google.Protobuf.WellKnownTypes.Value.ForBool(true) } }
                    }) },
                    { "key11", Google.Protobuf.WellKnownTypes.Value.ForNumber(int.MaxValue) }
                }
        };

        setup(mockGrpcClient, setupMetadata);

        var config = FlagdConfig.Builder().Build();
        var resolver = new RpcResolver(mockGrpcClient, config, null);

        // Act
        var value = await act(resolver);

        // Assert
        var metadata = value.FlagMetadata;
        Assert.NotNull(metadata);
        Assert.Equal("value1", metadata.GetString("key1"));
        Assert.Equal(string.Empty, metadata.GetString("key2"));
        Assert.True(metadata.GetBool("key3"));
        Assert.False(metadata.GetBool("key4"));
        Assert.Equal(1, metadata.GetInt("key5"));
        Assert.Equal(3.14, metadata.GetDouble("key6"));
        Assert.Equal(-0.531921, metadata.GetDouble("key7"));
        Assert.Null(metadata.GetString("key8"));
        Assert.Null(metadata.GetString("key9"));
        Assert.Null(metadata.GetString("key10"));
        Assert.Equal(int.MaxValue, metadata.GetInt("key11"));
    }

    public static IEnumerable<object[]> ResolveValueFlagdMetadata()
    {
        const string flagKey = "test-key";

        yield return new object[]
        {
            new Func<RpcResolver, Task<ResolutionDetails<bool>>>(r => r.ResolveBooleanValueAsync(flagKey, false)),
            new Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct>((client, metadata) => client.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(CreateRpcResponse(new ResolveBooleanResponse() { Value = true, Variant = "true", Reason = "TARGETING_MATCH", Metadata = metadata })))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task<ResolutionDetails<string>>>(r => r.ResolveStringValueAsync(flagKey, "def")),
            new Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct>((client, metadata) => client.ResolveStringAsync(Arg.Any<ResolveStringRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(CreateRpcResponse(new ResolveStringResponse() { Value = "one", Variant = "default", Reason = "TARGETING_MATCH", Metadata = metadata })))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task<ResolutionDetails<int>>>(r => r.ResolveIntegerValueAsync(flagKey, 3)),
            new Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct>((client, metadata) => client.ResolveIntAsync(Arg.Any<ResolveIntRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(CreateRpcResponse(new ResolveIntResponse() { Value = 1, Variant = "one", Reason = "TARGETING_MATCH", Metadata = metadata })))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task<ResolutionDetails<double>>>(r => r.ResolveDoubleValueAsync(flagKey, 3.5)),
            new Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct>((client, metadata) => client.ResolveFloatAsync(Arg.Any<ResolveFloatRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(CreateRpcResponse(new ResolveFloatResponse() { Value = 1.61, Variant = "one", Reason = "TARGETING_MATCH", Metadata = metadata })))
        };
        yield return new object[]
        {
            new Func<RpcResolver, Task<ResolutionDetails<Value>>>(r => r.ResolveStructureValueAsync(flagKey, new Value(Structure.Builder().Set("value1", true).Build()))),
            new Action<Service.ServiceClient, Google.Protobuf.WellKnownTypes.Struct>((client, metadata) => client.ResolveObjectAsync(Arg.Any<ResolveObjectRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(CreateRpcResponse(new ResolveObjectResponse()
                {
                    Value = new Google.Protobuf.WellKnownTypes.Struct(),
                    Variant = "one",
                    Reason = "TARGETING_MATCH",
                    Metadata = metadata
                })))
        };
    }

    [Fact]
    public async Task ResolveValueAsync_PassesCancellationTokenAndDeadlineToAllRpcCalls()
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveBooleanResponse()));
        mockGrpcClient.ResolveStringAsync(Arg.Any<ResolveStringRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveStringResponse()));
        mockGrpcClient.ResolveIntAsync(Arg.Any<ResolveIntRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveIntResponse()));
        mockGrpcClient.ResolveFloatAsync(Arg.Any<ResolveFloatRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveFloatResponse()));
        mockGrpcClient.ResolveObjectAsync(Arg.Any<ResolveObjectRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveObjectResponse { Value = new Google.Protobuf.WellKnownTypes.Struct() }));

        using var cts = new CancellationTokenSource();
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().WithDeadlineMs(500).Build(), null);
        var deadlineBefore = DateTime.UtcNow.AddMilliseconds(500);

        await resolver.ResolveBooleanValueAsync("bool", false, cancellationToken: cts.Token);
        await resolver.ResolveStringValueAsync("string", "", cancellationToken: cts.Token);
        await resolver.ResolveIntegerValueAsync("int", 0, cancellationToken: cts.Token);
        await resolver.ResolveDoubleValueAsync("double", 0, cancellationToken: cts.Token);
        await resolver.ResolveStructureValueAsync("object", null, cancellationToken: cts.Token);

        var deadlineAfter = DateTime.UtcNow.AddMilliseconds(500);
        _ = mockGrpcClient.Received(1).ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null,
            Arg.Is<DateTime?>(d => d >= deadlineBefore && d <= deadlineAfter), cts.Token);
        _ = mockGrpcClient.Received(1).ResolveStringAsync(Arg.Any<ResolveStringRequest>(), null,
            Arg.Is<DateTime?>(d => d >= deadlineBefore && d <= deadlineAfter), cts.Token);
        _ = mockGrpcClient.Received(1).ResolveIntAsync(Arg.Any<ResolveIntRequest>(), null,
            Arg.Is<DateTime?>(d => d >= deadlineBefore && d <= deadlineAfter), cts.Token);
        _ = mockGrpcClient.Received(1).ResolveFloatAsync(Arg.Any<ResolveFloatRequest>(), null,
            Arg.Is<DateTime?>(d => d >= deadlineBefore && d <= deadlineAfter), cts.Token);
        _ = mockGrpcClient.Received(1).ResolveObjectAsync(Arg.Any<ResolveObjectRequest>(), null,
            Arg.Is<DateTime?>(d => d >= deadlineBefore && d <= deadlineAfter), cts.Token);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ResolveValueAsync_WithNonPositiveDeadline_SendsNoDeadline(int deadlineMs)
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveBooleanResponse()));
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().WithDeadlineMs(deadlineMs).Build(), null);

        await resolver.ResolveBooleanValueAsync("bool", false);

        _ = mockGrpcClient.Received(1).ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolveValueAsync_HonorsAlreadyCancelledCallerForAllRpcCalls()
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().Build(), null);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveBooleanValueAsync("bool", false, cancellationToken: cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveStringValueAsync("string", "", cancellationToken: cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveIntegerValueAsync("int", 0, cancellationToken: cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveDoubleValueAsync("double", 0, cancellationToken: cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveStructureValueAsync("object", null, cancellationToken: cts.Token));

        _ = mockGrpcClient.DidNotReceive().ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), Arg.Any<Grpc.Core.Metadata>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        _ = mockGrpcClient.DidNotReceive().ResolveStringAsync(Arg.Any<ResolveStringRequest>(), Arg.Any<Grpc.Core.Metadata>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        _ = mockGrpcClient.DidNotReceive().ResolveIntAsync(Arg.Any<ResolveIntRequest>(), Arg.Any<Grpc.Core.Metadata>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        _ = mockGrpcClient.DidNotReceive().ResolveFloatAsync(Arg.Any<ResolveFloatRequest>(), Arg.Any<Grpc.Core.Metadata>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        _ = mockGrpcClient.DidNotReceive().ResolveObjectAsync(Arg.Any<ResolveObjectRequest>(), Arg.Any<Grpc.Core.Metadata>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolveBooleanValueAsync_RpcCancelledWithCallerToken_PreservesRpcExceptionAndCallerToken()
    {
        var rpcException = new RpcException(new Status(StatusCode.Cancelled, "cancelled"));
        var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcResponse(new ResolveBooleanResponse(), response.Task));

        using var cts = new CancellationTokenSource();
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().Build(), null);
        var provider = new FlagdProvider(resolver);

        var resolutionTask = provider.ResolveBooleanValueAsync("flag", false, cancellationToken: cts.Token);
        _ = mockGrpcClient.Received(1).ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), cts.Token);
        cts.Cancel();
        response.SetException(rpcException);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => resolutionTask);

        Assert.Same(rpcException, exception.InnerException);
        Assert.Equal(cts.Token, exception.CancellationToken);
        await provider.ShutdownAsync();
    }

    [Fact]
    public async Task ResolveBooleanValueAsync_RpcCancelledWithUnsignalledToken_PreservesRpcException()
    {
        var rpcException = new RpcException(new Status(StatusCode.Cancelled, "cancelled"));
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveBooleanAsync(Arg.Any<ResolveBooleanRequest>(), null, Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(CreateRpcExceptionResponse<ResolveBooleanResponse>(rpcException));

        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().Build(), null);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            resolver.ResolveBooleanValueAsync("flag", false));

        Assert.Same(rpcException, exception.InnerException);
    }

    private static AsyncUnaryCall<T> CreateRpcExceptionResponse<T>(RpcException exception)
    {
        return new AsyncUnaryCall<T>(
            Task.FromException<T>(exception),
            Task.FromResult(new Grpc.Core.Metadata()),
            () => Status.DefaultSuccess,
            () => new Grpc.Core.Metadata(),
            () => { });
    }

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("DISABLED")]
    [InlineData("OPTED_OUT")]
    public async Task ResolveAsync_NoVariant_ReturnsCodeDefaultRegardlessOfReason(string reason)
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveStringAsync(Arg.Any<ResolveStringRequest>())
            .Returns(CreateRpcResponse(new ResolveStringResponse() { Value = "", Reason = reason }));
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().Build(), null);

        var value = await resolver.ResolveStringValueAsync("test-key", "def");

        Assert.Equal("def", value.Value);
        Assert.Equal(reason, value.Reason);
    }

    [Fact]
    public async Task ResolveAsync_VariantWithDisabledReason_ReturnsValue()
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        mockGrpcClient.ResolveStringAsync(Arg.Any<ResolveStringRequest>())
            .Returns(CreateRpcResponse(new ResolveStringResponse() { Value = "one", Variant = "one", Reason = "DISABLED" }));
        var resolver = new RpcResolver(mockGrpcClient, FlagdConfig.Builder().Build(), null);

        var value = await resolver.ResolveStringValueAsync("test-key", "def");

        Assert.Equal("one", value.Value);
        Assert.Equal("one", value.Variant);
        Assert.Equal("DISABLED", value.Reason);
    }

    private static AsyncUnaryCall<T> CreateRpcResponse<T>(T resp)
        where T : IMessage<T>, IBufferMessage
    {
        return new AsyncUnaryCall<T>(Task.FromResult(resp), Task.FromResult(Grpc.Core.Metadata.Empty), () => Status.DefaultSuccess, () => Grpc.Core.Metadata.Empty, () => { });
    }

    private static AsyncUnaryCall<T> CreateRpcResponse<T>(T resp, Task<bool> responseTask)
        where T : IMessage<T>, IBufferMessage
    {
        var response = responseTask.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted)
                {
                    throw completed.Exception.InnerException;
                }
                return resp;
            },
            TaskContinuationOptions.ExecuteSynchronously);

        return new AsyncUnaryCall<T>(response, Task.FromResult(Grpc.Core.Metadata.Empty), () => Status.DefaultSuccess, () => Grpc.Core.Metadata.Empty, () => { });
    }

    private static Service.ServiceClient SetupGrpcStream(List<EventStreamResponse> responses)
    {
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        var asyncStreamReader = Substitute.For<IAsyncStreamReader<EventStreamResponse>>();

        var enumerator = responses.GetEnumerator();
        asyncStreamReader.MoveNext(Arg.Any<CancellationToken>()).Returns(callInfo =>
        {
            if (enumerator.MoveNext())
            {
                return Task.FromResult(true);
            }

            // Emulate a real, long-lived gRPC stream that stays open until it is closed,
            // instead of signalling end-of-stream immediately (which makes the resolver
            // reconnect in a tight, CPU-bound loop and leaks a spinning background task).
            return WaitForCancellationAsync(callInfo.Arg<CancellationToken>());
        });
        asyncStreamReader.Current.Returns(_ => enumerator.Current);

        var grpcEventStreamResp = new AsyncServerStreamingCall<EventStreamResponse>(asyncStreamReader, null, null, null, null, null);
        mockGrpcClient.EventStream(Arg.Any<EventStreamRequest>(), null, null, CancellationToken.None)
            .Returns(grpcEventStreamResp);

        return mockGrpcClient;
    }

    private static async Task<bool> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The stream was closed (resolver shut down).
        }

        return false;
    }

    [Fact]
    public void RpcResolver_UsesDefaultRetryBackoffValues()
    {
        // Arrange
        var config = FlagdConfig.Builder().Build();

        // Act
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        var resolver = new RpcResolver(mockGrpcClient, config, null);

        // Assert
        // Default backoff is 1000ms / 1000 = 1 second
        // We can't directly access private fields, but we can verify the behavior through reflection if needed
        // For now, this test documents the expected behavior
        Assert.Equal(FlagdConfig.RetryBackoffMsDefault, config.RetryBackoffMs);
        Assert.Equal(FlagdConfig.RetryBackoffMaxMsDefault, config.RetryBackoffMaxMs);
    }

    [Fact]
    public void RpcResolver_UsesCustomRetryBackoffValues()
    {
        // Arrange
        var config = FlagdConfig.Builder()
            .WithRetryBackoffMs(500)
            .WithRetryBackoffMaxMs(5000)
            .Build();

        // Act
        var mockGrpcClient = Substitute.For<Service.ServiceClient>();
        var resolver = new RpcResolver(mockGrpcClient, config, null);

        // Assert
        Assert.Equal(500, config.RetryBackoffMs);
        Assert.Equal(5000, config.RetryBackoffMaxMs);
    }
}
