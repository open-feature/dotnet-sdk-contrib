using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
#if NET462_OR_GREATER
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
#endif
using Grpc.Net.Client;
#if NET8_0_OR_GREATER
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets; // needed for unix sockets
#endif
using Grpc.Core;
using OpenFeature.Constant;
using OpenFeature.Providers.Flagd.Core;
using OpenFeature.Providers.Flagd.Utils;
using OpenFeature.Flagd.Grpc.Sync;
using OpenFeature.Model;
using Value = OpenFeature.Model.Value;

namespace OpenFeature.Providers.Flagd.Resolver.InProcess;

internal class InProcessResolver : Resolver
{
    readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
    private readonly FlagSyncService.FlagSyncServiceClient _client;
    private readonly FlagdCore _core;
    private int _eventStreamRetryBackoff;
    private readonly int _maxEventStreamRetryBackoff;
    private readonly FlagdConfig _config;
    private GrpcChannel _channel;
    private Task _latestStreamTask;

    public event EventHandler<FlagdProviderEvent> ProviderEvent;

    internal InProcessResolver(FlagdConfig config, FlagdCore core)
    {
        this._core = core;
        this._config = config;
        this._client = this.BuildClient(config, channel => new FlagSyncService.FlagSyncServiceClient(channel));

        // Initialize backoff values from config (in milliseconds)
        this._eventStreamRetryBackoff = config.RetryBackoffMs ?? FlagdConfig.RetryBackoffMsDefault;
        this._maxEventStreamRetryBackoff = config.RetryBackoffMaxMs ?? FlagdConfig.RetryBackoffMaxMsDefault;
    }

    internal InProcessResolver(
        FlagSyncService.FlagSyncServiceClient client,
        FlagdConfig config,
        FlagdCore core)
            : this(config, core)
    {
        this._client = client;
    }

    // just for testing, internal but visible in tests
    // The loop of the sync stream that the most recent Init call started, or null if none has started one yet.
    // It completes when that stream has stopped for good, which lets a test wait for the stream of a cancelled
    // Init to finish before asserting that it published nothing.
    internal Task GetLatestStreamTask() => Volatile.Read(ref _latestStreamTask);

    public async Task Init(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var initCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cancellationTokenSource.Token);
        var streamCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
        Task streamTask = null;

        try
        {
            await _core.InitializeAsync(initCancellation.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // RunContinuationsAsynchronously is required: this TCS is completed from inside
            // the HandleEvents stream-reading loop (on the first received message). Without
            // it, completing the TCS runs the Init() continuation synchronously on the loop
            // thread, so the caller's post-initialization work (e.g. running the host) takes
            // over that thread and the loop never returns to read subsequent SyncFlags
            // messages. The result is that in-process flag configuration updates are never
            // observed after the initial sync (until the process/stream restarts).
            var initComplete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempt = new InitAttempt(initComplete);
            using var initCancelRegistration = initCancellation.Token.Register(attempt.Abandon);
            var streamToken = streamCancellation.Token;
            streamTask = Task.Run(() => HandleEvents(attempt, streamToken));
            Volatile.Write(ref _latestStreamTask, streamTask);
            await initComplete.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            // Abandoning the attempt and the linked token both cancel without the caller's token; report the
            // cancellation against it so callers can recognise their own cancellation.
            streamCancellation.Cancel();
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch
        {
            streamCancellation.Cancel();
            throw;
        }
        finally
        {
            DisposeWhenStreamEnds(streamCancellation, streamTask);
        }
    }

    // The stream outlives a successful Init, so a using statement cannot scope its cancellation source. The
    // source is released once the stream has ended, which is always after Init had its chance to cancel it.
    private static void DisposeWhenStreamEnds(CancellationTokenSource streamCancellation, Task streamTask)
    {
        if (streamTask == null)
        {
            streamCancellation.Dispose();
            return;
        }

        _ = streamTask.ContinueWith(_ => streamCancellation.Dispose(), TaskScheduler.Default);
    }

    public async Task Shutdown(CancellationToken cancellationToken = default)
    {
        _cancellationTokenSource.Cancel();
        try
        {
            if (_channel != null)
            {
                await _channel.ShutdownAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _channel?.Dispose();
        }
    }

    public Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveBoolean(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveString(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveInteger(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveDouble(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveStructure(flagKey, defaultValue, context));
    }

    private async Task HandleEvents(InitAttempt attempt, CancellationToken streamCancellationToken)
    {
        CancellationToken token = streamCancellationToken;
        while (!token.IsCancellationRequested && !attempt.IsAbandoned)
        {
            try
            {
                var headers = new Grpc.Core.Metadata();
                if (!string.IsNullOrEmpty(this._config.SourceSelector))
                {
                    headers.Add(FlagdConfig.FlagdSelectorHeaderName, this._config.SourceSelector);
                }
                // Support the old format as well for backwards compatibility
#pragma warning disable CS0612 // Type or member is obsolete
                var request = new SyncFlagsRequest()
                {
                    Selector = this._config.SourceSelector
                };
#pragma warning restore CS0612 // Type or member is obsolete
                var call = _client.SyncFlags(request, headers, null, cancellationToken: token);

                while (!token.IsCancellationRequested && await call.ResponseStream.MoveNext(token).ConfigureAwait(false))
                {
                    // The read may have completed just as Init was cancelled. Init has then already reported
                    // the cancellation and a retry may have loaded newer flags, so this stream must neither
                    // apply the response nor raise events. The claim comes before the response is touched:
                    // once it succeeds, Init can no longer be cancelled and completes with this outcome.
                    if (!attempt.TryClaim())
                    {
                        return;
                    }

                    var response = call.ResponseStream.Current;
                    var changedFlags = this._core.SetConfigurations(response.FlagConfiguration);

                    attempt.Complete();

                    // Reset delay backoff on successful response
                    this._eventStreamRetryBackoff = _config.RetryBackoffMs ?? FlagdConfig.RetryBackoffMsDefault;

                    var metadata = Structure.Builder();
                    if (response.SyncContext != null)
                    {
                        foreach (var item in response.SyncContext.Fields)
                        {
                            metadata.Set(item.Key, ExtractValue(item.Value));
                        }
                    }

                    var flagdEvent = new FlagdProviderEvent(ProviderEventTypes.ProviderConfigurationChanged, new List<string>(changedFlags), metadata.Build());
                    ProviderEvent?.Invoke(this, flagdEvent);
                }
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled)
            {
                // The operation was cancelled, which is expected during shutdown.
                break;
            }
            catch (RpcException)
            {
                // An abandoned attempt must not report an error state or keep retrying.
                if (!attempt.TryClaim())
                {
                    return;
                }

                // This is a transient error, so we signal that Init() can complete,
                // but the provider is in an error state. We will then retry.
                // Emit the error event first, so that the error state is propagated
                // before Init() completes. This avoids a race condition where the
                // provider appears ready but hasn't signaled the error yet.
                try
                {
                    var flagdEvent = new FlagdProviderEvent(ProviderEventTypes.ProviderError, new List<string>(), Structure.Empty);
                    ProviderEvent?.Invoke(this, flagdEvent);
                }
                catch (Exception ex)
                {
                    // Init can no longer be cancelled once the attempt is claimed, so a throwing handler
                    // must not leave it waiting.
                    attempt.Fail(ex);
                    throw;
                }

                attempt.Complete();

                this._eventStreamRetryBackoff = Math.Min(this._eventStreamRetryBackoff * 2, this._maxEventStreamRetryBackoff);
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(this._eventStreamRetryBackoff), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
            }
            catch (Exception ex)
            {
                // This is an unexpected and likely non-transient error.
                // We should fail Init() and stop the event loop.
                if (attempt.TryClaim())
                {
                    attempt.Fail(ex);
                }
                // It would be good to log the exception here.
                return;
            }
        }

        // If Init abandoned this attempt, it has already reported the cancellation itself.
        if (!attempt.TryClaim())
        {
            return;
        }

        // If the loop exits cleanly (e.g., via cancellation), ensure Init is completed.
        if (token.IsCancellationRequested)
        {
            attempt.Cancel();
        }
        else
        {
            attempt.Complete();
        }
    }

    // Decides, for a single Init call, between Init giving up (its token or the resolver was cancelled) and
    // the sync stream started by that call publishing its first outcome. Exactly one of the two wins:
    //  - If Init abandons the attempt first, the stream never applies a flag configuration, raises an event
    //    or completes Init, not even for a response it had already been handed.
    //  - If the stream claims the attempt first, Init can no longer be cancelled and completes with the
    //    stream's outcome, so the stream must complete it right after claiming it.
    private sealed class InitAttempt
    {
        private const int Pending = 0;
        private const int OwnedByStream = 1;
        private const int Abandoned = 2;

        private readonly TaskCompletionSource<bool> _completion;
        private int _state;

        internal InitAttempt(TaskCompletionSource<bool> completion)
        {
            _completion = completion;
        }

        internal bool IsAbandoned => Volatile.Read(ref _state) == Abandoned;

        // Called when Init is cancelled. Does nothing once the stream owns the outcome.
        internal void Abandon()
        {
            if (Interlocked.CompareExchange(ref _state, Abandoned, Pending) == Pending)
            {
                _completion.TrySetCanceled();
            }
        }

        // Called by the stream before it publishes anything or completes Init. Returns false if Init
        // abandoned the attempt, in which case the stream must stop without any further effect.
        internal bool TryClaim()
        {
            return Interlocked.CompareExchange(ref _state, OwnedByStream, Pending) != Abandoned;
        }

        // The members below are for the stream only, after TryClaim() returned true.
        internal void Complete()
        {
            _completion.TrySetResult(true);
        }

        internal void Fail(Exception exception)
        {
            _completion.TrySetException(exception);
        }

        internal void Cancel()
        {
            _completion.TrySetCanceled();
        }
    }

    private static Value ExtractValue(Google.Protobuf.WellKnownTypes.Value value)
    {
        switch (value.KindCase)
        {
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.BoolValue:
                return new Value(value.BoolValue);
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.NumberValue:
                return new Value(value.NumberValue);
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.StringValue:
                return new Value(value.StringValue);
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.StructValue:
                {
                    var val = Structure.Builder();
                    foreach (var item in value.StructValue.Fields)
                    {
                        val.Set(item.Key, ExtractValue(item.Value));
                    }
                    return new Value(val.Build());
                }
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.ListValue:
                return new Value(value.ListValue.Values.Select(ExtractValue));
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.NullValue:
            case Google.Protobuf.WellKnownTypes.Value.KindOneofCase.None:
                break;
        }

        return new Value();
    }

    private T BuildClient<T>(FlagdConfig config, Func<GrpcChannel, T> constructorFunc)
    {
        var useUnixSocket = config.GetUri().ToString().StartsWith("unix://");

        if (!useUnixSocket)
        {
#if NET462_OR_GREATER
            var handler = new WinHttpHandler();
#else
            var handler = new HttpClientHandler();
#endif
            if (config.UseCertificate)
            {
                if (System.IO.File.Exists(config.CertificatePath))
                {
                    var certificate = CertificateLoader.LoadCertificate(config.CertificatePath);

#if NET8_0_OR_GREATER
                    handler.ServerCertificateCustomValidationCallback = (message, cert, chain, _) =>
                    {
                        // the the custom cert to the chain, Build returns a bool if valid.
                        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        chain.ChainPolicy.CustomTrustStore.Add(certificate);
                        return chain.Build(cert);
                    };
#elif NET462_OR_GREATER
                    handler.ServerCertificateValidationCallback = (message, cert, chain, errors) =>
                    {
                        if (errors == SslPolicyErrors.None) { return true; }

                        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;

                        chain.ChainPolicy.ExtraStore.Add(certificate);

                        var isChainValid = chain.Build(cert);

                        if (!isChainValid) { return false; }

                        var isValid = chain.ChainElements
                            .Cast<X509ChainElement>()
                            .Any(x => x.Certificate.RawData.SequenceEqual(certificate.GetRawCertData()));

                        return isValid;
                    };
#else
                    throw new ArgumentException("Custom Certificates are not supported on your platform");
#endif
                }
                else
                {
                    throw new ArgumentException("Specified certificate cannot be found.");
                }
            }
            _channel = GrpcChannel.ForAddress(config.GetUri(), new GrpcChannelOptions
            {
                HttpHandler = handler
            });
            return constructorFunc(_channel);

        }

#if NET5_0_OR_GREATER
        var udsEndPoint = new UnixDomainSocketEndPoint(config.GetUri().ToString().Substring("unix://".Length));
        var connectionFactory = new UnixDomainSocketConnectionFactory(udsEndPoint);
        var socketsHttpHandler = new SocketsHttpHandler
        {
            ConnectCallback = connectionFactory.ConnectAsync
        };

        // point to localhost and let the custom ConnectCallback handle the communication over the unix socket
        // see https://learn.microsoft.com/en-us/aspnet/core/grpc/interprocess-uds?view=aspnetcore-7.0 for more details
        _channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = socketsHttpHandler,
        });
        return constructorFunc(_channel);
#else
        // unix socket support is not available in this dotnet version
        throw new Exception("unix sockets are not supported in this version.");
#endif
    }

    private FlagSyncService.FlagSyncServiceClient BuildClientForPlatform(FlagdConfig config)
    {
        var useUnixSocket = config.GetUri().ToString().StartsWith("unix://");

        if (!useUnixSocket)
        {
#if NET462_OR_GREATER
            var handler = new WinHttpHandler();
#else
            var handler = new HttpClientHandler();
#endif
            if (config.UseCertificate)
            {
                if (System.IO.File.Exists(config.CertificatePath))
                {
                    var certificate = CertificateLoader.LoadCertificate(config.CertificatePath);
#if NET5_0_OR_GREATER
                    handler.ServerCertificateCustomValidationCallback = (message, cert, chain, _) =>
                    {
                        // the the custom cert to the chain, Build returns a bool if valid.
                        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        chain.ChainPolicy.CustomTrustStore.Add(certificate);
                        return chain.Build(cert);
                    };
#elif NET462_OR_GREATER
                    handler.ServerCertificateValidationCallback = (message, cert, chain, errors) =>
                    {
                        if (errors == SslPolicyErrors.None) { return true; }

                        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;

                        chain.ChainPolicy.ExtraStore.Add(certificate);

                        var isChainValid = chain.Build(cert);

                        if (!isChainValid) { return false; }

                        var isValid = chain.ChainElements
                            .Cast<X509ChainElement>()
                            .Any(x => x.Certificate.RawData.SequenceEqual(certificate.GetRawCertData()));

                        return isValid;
                    };
#else
                    throw new ArgumentException("Custom Certificates are not supported on your platform");
#endif
                }
                else
                {
                    throw new ArgumentException("Specified certificate cannot be found.");
                }
            }
            return new FlagSyncService.FlagSyncServiceClient(GrpcChannel.ForAddress(config.GetUri(), new GrpcChannelOptions
            {
                HttpHandler = handler
            }));
        }

#if NET5_0_OR_GREATER
        var udsEndPoint = new UnixDomainSocketEndPoint(config.GetUri().ToString().Substring("unix://".Length));
        var connectionFactory = new UnixDomainSocketConnectionFactory(udsEndPoint);
        var socketsHttpHandler = new SocketsHttpHandler
        {
            ConnectCallback = connectionFactory.ConnectAsync
        };

        // point to localhost and let the custom ConnectCallback handle the communication over the unix socket
        // see https://learn.microsoft.com/en-us/aspnet/core/grpc/interprocess-uds?view=aspnetcore-7.0 for more details
        return new FlagSyncService.FlagSyncServiceClient(GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = socketsHttpHandler,
        }));
#else
        // unix socket support is not available in this dotnet version
        throw new Exception("unix sockets are not supported in this version.");
#endif
    }

}
