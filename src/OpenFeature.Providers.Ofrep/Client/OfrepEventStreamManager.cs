using System.Net;
using System.Text;
#if NETFRAMEWORK
using System.Net.Http;
#endif
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenFeature.Model;
using OpenFeature.Providers.Ofrep.Models;

namespace OpenFeature.Providers.Ofrep.Client;

/// <summary>
/// Follows the event streams that an OFREP server advertises and reports when flags may have changed.
/// </summary>
/// <remarks>
/// Stream URLs can carry short-lived credentials, so a URL is used for one connection only. Every reconnection
/// asks the server for the current URLs first.
/// </remarks>
internal sealed partial class OfrepEventStreamManager : IDisposable
{
    private static readonly TimeSpan DefaultInactivityDelay = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StableConnectionTime = TimeSpan.FromSeconds(10);

    // Timers reject due times above about 49 days.
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromDays(1);

    private readonly HttpClient _httpClient;
    private readonly HttpClient _crossOriginHttpClient;
    private readonly Func<EvaluationContext?, CancellationToken, Task<OfrepEventStreamDiscovery>> _discover;
    private readonly Action _onChange;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly TimeSpan? _inactivityOverride;
    private readonly Random _random = new();
    private readonly object _gate = new();

    private Session? _session;
    private ITimer? _inactivityTimer;
    private TimeSpan _inactivityDelay;
    private long _lastActivity;
    private bool _resumeOnEvaluation;
    private DateTimeOffset _resumeNotBefore;
    private bool _advertised;
    private bool _changesMissed;
    private bool _disposed;

    /// <summary>
    /// Creates a new instance of <see cref="OfrepEventStreamManager"/>.
    /// </summary>
    /// <param name="httpClient">The client for streams on the origin of the OFREP server.</param>
    /// <param name="crossOriginHttpClient">
    /// The client for streams on any other origin. It must not carry the headers configured for the OFREP server.
    /// </param>
    /// <param name="discover">Requests the event streams for an evaluation context. Must not throw, except on cancellation.</param>
    /// <param name="onChange">Called when flags may have changed.</param>
    /// <param name="timeProvider">The time provider.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="inactivityOverride">Overrides the inactivity delay that the server advertises.</param>
    public OfrepEventStreamManager(HttpClient httpClient, HttpClient crossOriginHttpClient,
        Func<EvaluationContext?, CancellationToken, Task<OfrepEventStreamDiscovery>> discover, Action onChange,
        TimeProvider timeProvider, ILogger logger, TimeSpan? inactivityOverride)
    {
        if (inactivityOverride <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(inactivityOverride), "The inactivity delay must be positive.");
        }

        this._httpClient = httpClient;
        this._crossOriginHttpClient = crossOriginHttpClient;
        this._discover = discover;
        this._onChange = onChange;
        this._timeProvider = timeProvider;
        this._logger = logger;
        this._inactivityOverride = inactivityOverride;
    }

    /// <summary>
    /// Starts to look for event streams in the background.
    /// </summary>
    public void Start(EvaluationContext? context)
    {
        lock (this._gate)
        {
            if (!this._disposed && this._session == null) this.StartSession(context);
        }
    }

    /// <summary>
    /// Records a flag evaluation, which keeps the streams open or reopens them after a period of inactivity.
    /// </summary>
    public void RecordEvaluation(EvaluationContext? context)
    {
        lock (this._gate)
        {
            if (this._disposed) return;

            this._lastActivity = this._timeProvider.GetTimestamp();
            if (this._session != null)
            {
                // Nothing would report a change to this value until every stream is open.
                if (!this._session.IsFullyOpen) this._changesMissed = true;
                return;
            }

            if (this._resumeOnEvaluation && this._timeProvider.GetUtcNow() >= this._resumeNotBefore)
            {
                this._changesMissed = true;
                this.StartSession(context);
            }
        }
    }

    public void Dispose()
    {
        Session? session;
        lock (this._gate)
        {
            if (this._disposed) return;
            this._disposed = true;
            session = this.DetachSession();
        }

        session?.Cancellation.Cancel();
    }

    private void StartSession(EvaluationContext? context)
    {
        var session = new Session();
        this._session = session;
        this._resumeOnEvaluation = false;
        this._lastActivity = this._timeProvider.GetTimestamp();
        this._inactivityDelay = this._inactivityOverride ?? DefaultInactivityDelay;
        this._inactivityTimer = this._timeProvider.CreateTimer(_ => this.CheckInactivity(session), null,
            Min(this._inactivityDelay, MaxTimerDelay), Timeout.InfiniteTimeSpan);

        // The session outlives the call that starts it, so it must not hold on to that call's ambient state,
        // such as the current trace.
        if (ExecutionContext.IsFlowSuppressed())
        {
            _ = Task.Run(() => this.RunSessionAsync(session, context));
        }
        else
        {
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => this.RunSessionAsync(session, context));
            }
        }
    }

    private Session? DetachSession()
    {
        var session = this._session;
        this._session = null;
        this._inactivityTimer?.Dispose();
        this._inactivityTimer = null;
        return session;
    }

    private void CheckInactivity(Session session)
    {
        lock (this._gate)
        {
            if (this._session != session) return;

            var remaining = this._inactivityDelay - this._timeProvider.GetElapsedTime(this._lastActivity);
            if (remaining > TimeSpan.Zero)
            {
                this._inactivityTimer?.Change(Min(remaining, MaxTimerDelay), Timeout.InfiniteTimeSpan);
                return;
            }

            this.DetachSession();
            this._resumeOnEvaluation = true;
            this._resumeNotBefore = DateTimeOffset.MinValue;
        }

        session.Cancellation.Cancel();
    }

    private async Task RunSessionAsync(Session session, EvaluationContext? context)
    {
        var token = session.Cancellation.Token;
        try
        {
            var uris = await this.DiscoverAsync(session, context, new Backoff(this), token).ConfigureAwait(false);
            while (uris != null)
            {
                lock (this._gate) session.Expect(uris.Count);

                using var streams = CancellationTokenSource.CreateLinkedTokenSource(token);
                var followers = uris
                    .Select((_, index) => this.FollowStreamAsync(session, context, uris, index, streams.Token))
                    .ToList();

                // A follower only finishes when the set of streams changed or the server stopped offering them.
                var finished = await Task.WhenAny(followers).ConfigureAwait(false);
                streams.Cancel();
                try { await Task.WhenAll(followers).ConfigureAwait(false); }
                catch (OperationCanceledException) { }

                uris = await finished.ConfigureAwait(false);
                lock (this._gate) this._changesMissed = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            this.LogEventStreamsStopped(ex.GetType().Name);
        }

        lock (this._gate)
        {
            if (this._session == session) this.DetachSession();
        }
    }

    /// <summary>
    /// Requests the current stream URLs until the server answers. Returns <c>null</c> when there is nothing to
    /// connect to.
    /// </summary>
    private async Task<List<Uri>?> DiscoverAsync(Session session, EvaluationContext? context, Backoff backoff,
        CancellationToken token)
    {
        while (true)
        {
            var discovery = await this._discover(context, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (discovery.Status == OfrepEventStreamDiscoveryStatus.Succeeded)
            {
                return this.ApplyStreams(session, discovery.Streams);
            }

            lock (this._gate)
            {
                // A server that has advertised streams before supports them, so any failure is temporary.
                if (discovery.Status != OfrepEventStreamDiscoveryStatus.Unavailable && !this._advertised)
                {
                    if (this._session == session && discovery.Status == OfrepEventStreamDiscoveryStatus.ContextRejected)
                    {
                        this._resumeOnEvaluation = true;
                        this._resumeNotBefore = this._timeProvider.GetUtcNow() + MaxRetryDelay;
                    }

                    return null;
                }
            }

            await this.DelayAsync(backoff.Next(discovery.RetryAfter), token).ConfigureAwait(false);
        }
    }

    private List<Uri>? ApplyStreams(Session session, IReadOnlyList<OfrepEventStream> streams)
    {
        var uris = new List<Uri>();
        TimeSpan? inactivityDelay = null;
        foreach (var stream in streams)
        {
            if (stream?.Type != "sse" || !TryResolve(stream, this._httpClient.BaseAddress, out var uri)) continue;
            if (!uris.Contains(uri)) uris.Add(uri);

            var delay = stream.InactivityDelaySec >= 1
                ? TimeSpan.FromSeconds(stream.InactivityDelaySec.Value)
                : DefaultInactivityDelay;
            inactivityDelay = Min(inactivityDelay ?? delay, delay);
        }

        if (uris.Count == 0) return null;

        lock (this._gate)
        {
            this._advertised = true;
            if (this._session == session && this._inactivityOverride == null)
            {
                this._inactivityDelay = inactivityDelay!.Value;
                var remaining = this._inactivityDelay - this._timeProvider.GetElapsedTime(this._lastActivity);
                this._inactivityTimer?.Change(Max(Min(remaining, MaxTimerDelay), TimeSpan.Zero), Timeout.InfiniteTimeSpan);
            }
        }

        return uris;
    }

    /// <summary>
    /// Keeps one of the advertised streams connected. Returns the new set of streams when the server advertises a
    /// different number of them, or <c>null</c> when it no longer advertises any.
    /// </summary>
    private async Task<List<Uri>?> FollowStreamAsync(Session session, EvaluationContext? context, List<Uri> uris,
        int index, CancellationToken token)
    {
        var backoff = new Backoff(this);
        var cursor = new Cursor();
        var uri = uris[index];
        while (true)
        {
            long? openedAt = null;
            try
            {
                await this.ReadStreamAsync(uri, cursor, () =>
                {
                    openedAt = this._timeProvider.GetTimestamp();
                    this.OnOpened(session);
                }, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested) this.LogEventStreamClosed();
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // The message can contain the URL, which can contain credentials.
                this.LogEventStreamFailed(ex is EventStreamRejectedException ? ex.Message : ex.GetType().Name);
            }
            catch (Exception)
            {
                // The stream was closed on purpose.
            }

            token.ThrowIfCancellationRequested();
            if (openedAt.HasValue)
            {
                this.OnClosed(session);

                // A stream that closes right after it opens must not reset the delay.
                if (this._timeProvider.GetElapsedTime(openedAt.Value) >= StableConnectionTime) backoff.Reset();
            }

            await this.DelayAsync(backoff.Next(), token).ConfigureAwait(false);
            var current = await this.DiscoverAsync(session, context, backoff, token).ConfigureAwait(false);

            // The other streams stay connected: their URLs can differ only in the credentials.
            if (current == null || current.Count != uris.Count) return current;
            uri = current[index];
        }
    }

    private void OnOpened(Session session)
    {
        bool notify;
        lock (this._gate)
        {
            if (this._session != session) return;
            session.Open++;
            notify = this._changesMissed;
            if (session.IsFullyOpen) this._changesMissed = false;
        }

        if (notify) this._onChange();
    }

    private void OnClosed(Session session)
    {
        lock (this._gate)
        {
            session.Open--;
            if (this._session == session) this._changesMissed = true;
        }
    }

    private async Task ReadStreamAsync(Uri uri, Cursor cursor, Action onOpened, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (!string.IsNullOrEmpty(cursor.LastEventId))
        {
            request.Headers.TryAddWithoutValidation("Last-Event-ID", cursor.LastEventId);
        }

        var client = IsSameOrigin(uri, this._httpClient.BaseAddress) ? this._httpClient : this._crossOriginHttpClient;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new EventStreamRejectedException($"status {(int)response.StatusCode}");
        }

        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            throw new EventStreamRejectedException("the response is not an event stream");
        }

#if NET5_0_OR_GREATER
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
#else
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
        using var registration = token.Register(() => stream.Dispose());
        using var reader = new StreamReader(stream, Encoding.UTF8);
        onOpened();

        var data = new StringBuilder();
        var isMessage = true;
        while (true)
        {
#if NET8_0_OR_GREATER
            var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
#else
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
#endif
            // An event that isn't terminated by an empty line is incomplete and must be ignored.
            if (line == null || token.IsCancellationRequested) return;

            if (line.Length == 0)
            {
                if (isMessage && data.Length > 0 && IsRefetchEvaluation(data.ToString())) this._onChange();
                data.Clear();
                isMessage = true;
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon == 0) continue;

            var field = colon < 0 ? line : line.Substring(0, colon);
            var value = colon < 0 ? string.Empty : line.Substring(colon + 1);
            if (value.Length > 0 && value[0] == ' ') value = value.Substring(1);
            switch (field)
            {
                case "data":
                    if (data.Length > 0) data.Append('\n');
                    data.Append(value);
                    break;
                case "event":
                    isMessage = value.Length == 0 || value == "message";
                    break;
                case "id" when value.IndexOf('\0') < 0:
                    cursor.LastEventId = value;
                    break;
            }
        }
    }

    private static bool IsRefetchEvaluation(string data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("type", out var type) &&
                   type.ValueKind == JsonValueKind.String && type.GetString() == "refetchEvaluation";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryResolve(OfrepEventStream entry, Uri? baseUri, out Uri uri)
    {
        uri = null!;
        var url = entry.Url;
        if (url == null && entry.Endpoint?.RequestUri is { } path && path.StartsWith("/", StringComparison.Ordinal))
        {
            var origin = entry.Endpoint.Origin ?? baseUri?.GetLeftPart(UriPartial.Authority);
            if (entry.Endpoint.Origin != null &&
                (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
                 originUri.GetLeftPart(UriPartial.Authority).TrimEnd('/') != origin!.TrimEnd('/')))
            {
                return false;
            }

            if (origin != null) url = origin.TrimEnd('/') + path;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var resolved) ||
            (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(resolved.UserInfo))
        {
            return false;
        }

        uri = resolved;
        return true;
    }

    private static bool IsSameOrigin(Uri uri, Uri? other) =>
        other != null && uri.GetLeftPart(UriPartial.Authority) == other.GetLeftPart(UriPartial.Authority);

    private Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
#if NET8_0_OR_GREATER
        return Task.Delay(delay, this._timeProvider, token);
#else
        return this._timeProvider.Delay(delay, token);
#endif
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;

    private static TimeSpan Max(TimeSpan first, TimeSpan second) => first > second ? first : second;

    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "OFREP event stream failed and will be reconnected: {Reason}")]
    partial void LogEventStreamFailed(string reason);

    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Debug,
        Message = "OFREP event stream was closed by the server and will be reconnected")]
    partial void LogEventStreamClosed();

    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Error,
        Message = "OFREP change notifications stopped: {Reason}")]
    partial void LogEventStreamsStopped(string reason);

    /// <summary>
    /// The period between the first request for event streams and inactivity.
    /// </summary>
    private sealed class Session
    {
        private int _expected;

        // Not disposed: it has no timer or wait handle, and it can be cancelled after the session has ended.
        public CancellationTokenSource Cancellation { get; } = new();

        public int Open { get; set; }

        public bool IsFullyOpen => this._expected > 0 && this.Open >= this._expected;

        public void Expect(int streams)
        {
            this._expected = streams;
            this.Open = 0;
        }
    }

    private sealed class Cursor
    {
        public string? LastEventId { get; set; }
    }

    private sealed class Backoff(OfrepEventStreamManager manager)
    {
        private TimeSpan _delay = InitialRetryDelay;

        public void Reset() => this._delay = InitialRetryDelay;

        /// <summary>
        /// Returns the next delay, reduced by up to a half so that clients don't reconnect at the same moment.
        /// </summary>
        public TimeSpan Next(TimeSpan? minimum = null)
        {
            double jitter;
            lock (manager._random) jitter = manager._random.NextDouble();

            var delay = TimeSpan.FromTicks((long)(this._delay.Ticks * (1 - (jitter / 2))));
            this._delay = Min(this._delay + this._delay, MaxRetryDelay);
            return minimum > delay ? Min(minimum.Value, MaxTimerDelay) : delay;
        }
    }

    private sealed class EventStreamRejectedException(string message) : Exception(message);
}
