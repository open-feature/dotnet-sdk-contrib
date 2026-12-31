#if NET8_0_OR_GREATER
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.Ofrep.Client;
using OpenFeature.Providers.Ofrep.Configuration;
using OpenFeature.Providers.Ofrep.DependencyInjection;
using Xunit;

namespace OpenFeature.Providers.Ofrep.Test.Client;

public class OfrepSseTest
{
    private const string BaseUrl = "https://api.example.com";
    private const string RefetchEvent = "event: message\ndata: {\"type\":\"refetchEvaluation\"}\n\n";

    [Theory]
    [InlineData("\"url\":\"https://api.example.com/events\"")]
    [InlineData("\"endpoint\":{\"requestUri\":\"/events\"}")]
    [InlineData("\"endpoint\":{\"origin\":\"https://api.example.com\",\"requestUri\":\"/events\"}")]
    public async Task Initialize_ConnectsToStreamsAdvertisedByBulkEvaluation(string endpoint)
    {
        using var server = new Server();
        server.Bulk = _ => Json($"{{\"flags\":[],\"eventStreams\":[null,{{\"type\":\"unknown\",\"url\":\"{BaseUrl}/ignored\"}},{{\"type\":\"sse\",{endpoint}}}]}}");
        using var client = new OfrepClient(new OfrepOptions(BaseUrl), server);
        using var provider = new OfrepProvider(client);

        await provider.InitializeAsync(EvaluationContext.Builder().SetTargetingKey("user-1").Build());
        var stream = await server.NextStreamAsync();

        Assert.Equal($"{BaseUrl}/events", stream.Uri);
        var bulkRequest = Assert.Single(server.BulkRequests);
        Assert.Contains("\"targetingKey\":\"user-1\"", bulkRequest);

        stream.Send(RefetchEvent);
        var payload = await provider.GetEventChannel().Reader.ReadAsync().AsTask().WaitAsync(Server.Timeout);
        var change = Assert.IsType<ProviderEventPayload>(payload);
        Assert.Equal(ProviderEventTypes.ProviderConfigurationChanged, change.Type);

        await provider.ResolveBooleanValueAsync("flag", false);
        Assert.Single(server.BulkRequests);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task Initialize_DoesNotWaitForBulkEvaluation()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>();
        using var server = new Server { BulkAsync = _ => response.Task };
        using var client = new OfrepClient(new OfrepOptions(BaseUrl), server);
        using var provider = new OfrepProvider(client);

        await provider.InitializeAsync(EvaluationContext.Empty).WaitAsync(Server.Timeout);

        Assert.True((await provider.ResolveBooleanValueAsync("flag", false)).Value);
        response.SetResult(Streams("/events"));
        await server.NextStreamAsync();
    }

    [Fact]
    public async Task Evaluation_WithoutInitializationDoesNotSendBulkRequests()
    {
        using var harness = new Harness();

        await harness.EvaluateAsync();
        await harness.SettleAsync();

        Assert.Empty(harness.Server.BulkRequests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"flags\":[]}")]
    [InlineData(HttpStatusCode.OK, "{\"flags\":[],\"eventStreams\":[{\"type\":\"unknown\",\"url\":\"https://api.example.com/events\"}]}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.NotImplemented, "{}")]
    public async Task Discovery_StopsWhenServerDoesNotOfferStreams(HttpStatusCode status, string body)
    {
        using var harness = new Harness();
        harness.Server.Bulk = _ => Json(body, status);

        harness.Start();
        await harness.UntilAsync(() => harness.Server.BulkRequests.Count == 1);
        for (var i = 0; i < 5; i++)
        {
            await harness.SettleAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(31));
            await harness.EvaluateAsync();
        }

        await harness.SettleAsync();
        Assert.Single(harness.Server.BulkRequests);
        Assert.Equal(0, harness.Server.Connections);
    }

    [Fact]
    public async Task Discovery_RetriesTemporaryFailures()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => attempt switch
        {
            1 => throw new HttpRequestException("unreachable"),
            2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => Streams("/events")
        };

        harness.Start();

        await harness.AdvanceUntilStreamAsync();
        Assert.Equal(3, harness.Server.BulkRequests.Count);
    }

    [Fact]
    public async Task Discovery_WaitsForRetryAfter()
    {
        using var harness = new Harness(new OfrepOptions(BaseUrl) { InactivityDelay = TimeSpan.FromHours(1) });
        harness.Server.Bulk = attempt =>
        {
            if (attempt > 1) return Streams("/events");
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
            return response;
        };

        harness.Start();
        await harness.UntilAsync(() => harness.Server.BulkRequests.Count == 1);
        await harness.SettleAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(299));
        await harness.SettleAsync();
        Assert.Single(harness.Server.BulkRequests);

        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await harness.Server.NextStreamAsync();
    }

    [Fact]
    public async Task Discovery_RejectedContextIsReplacedByLaterEvaluationContext()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => attempt == 1
            ? new HttpResponseMessage(HttpStatusCode.BadRequest)
            : Streams("/events");

        harness.Start();
        await harness.UntilAsync(() => harness.Server.BulkRequests.Count == 1);
        await harness.SettleAsync();
        await harness.EvaluateAsync("user-2");
        await harness.SettleAsync();
        Assert.Single(harness.Server.BulkRequests);

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        await harness.EvaluateAsync("user-2");
        await harness.Server.NextStreamAsync();
        Assert.Contains("\"targetingKey\":\"user-2\"", harness.Server.BulkRequests[1]);
    }

    [Fact]
    public async Task Reconnect_RequestsNewUrlAndReportsPossibleChange()
    {
        using var harness = new Harness();
        // Each URL works for a single connection, like one that carries a short-lived ticket.
        harness.Server.Bulk = attempt => Streams($"/events?ticket={attempt}");

        harness.Start();
        var first = await harness.Server.NextStreamAsync();
        first.Send("id: 41\ndata: {\"type\":\"refetchEvaluation\"}\n\n");
        await harness.UntilAsync(() => harness.Changes == 1);
        first.Close();

        var second = await harness.AdvanceUntilStreamAsync();
        Assert.Equal($"{BaseUrl}/events?ticket=2", second.Uri);
        Assert.Equal("41", second.LastEventId);
        await harness.UntilAsync(() => harness.Changes == 2);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Reconnect_RequestsNewUrlWhenStreamIsRejected(HttpStatusCode status)
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => Streams($"/events?ticket={attempt}");
        harness.Server.Stream = uri => uri.EndsWith("ticket=1", StringComparison.Ordinal) ? new HttpResponseMessage(status) : null;

        harness.Start();

        var stream = await harness.AdvanceUntilStreamAsync();
        Assert.Equal($"{BaseUrl}/events?ticket=2", stream.Uri);
    }

    [Fact]
    public async Task Reconnect_ContinuesWhenBulkEvaluationIsRejectedAfterStreamsWereAdvertised()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => attempt == 2
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : Streams($"/events?ticket={attempt}");

        harness.Start();
        (await harness.Server.NextStreamAsync()).Close();

        var stream = await harness.AdvanceUntilStreamAsync();
        Assert.Equal($"{BaseUrl}/events?ticket=3", stream.Uri);
    }

    [Fact]
    public async Task Reconnect_ResetsDelayAfterStableConnection()
    {
        using var harness = new Harness(new OfrepOptions(BaseUrl) { InactivityDelay = TimeSpan.FromHours(1) });
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();

        // Closing at once five times raises the next delay to the maximum, which is at least 15 seconds.
        for (var i = 0; i < 5; i++)
        {
            stream.Close();
            stream = await harness.AdvanceUntilStreamAsync(TimeSpan.FromSeconds(30));
        }

        stream.Close();
        await harness.SettleAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(14));
        await harness.SettleAsync();
        Assert.Equal(6, harness.Server.Connections);
        stream = await harness.AdvanceUntilStreamAsync(TimeSpan.FromSeconds(16));

        await harness.SettleAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        stream.Close();
        await harness.SettleAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await harness.Server.NextStreamAsync();
    }

    [Fact]
    public async Task Reconnect_KeepsOtherStreamsOpen()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => Streams($"/a?ticket={attempt}", $"/b?ticket={attempt}");
        harness.Start();
        var opened = new[] { await harness.Server.NextStreamAsync(), await harness.Server.NextStreamAsync() }
            .OrderBy(stream => stream.Uri, StringComparer.Ordinal).ToArray();

        opened[1].Close();
        var replacement = await harness.AdvanceUntilStreamAsync();
        Assert.Equal($"{BaseUrl}/b?ticket=2", replacement.Uri);
        await harness.UntilAsync(() => harness.Changes == 1);

        opened[0].Send(RefetchEvent);
        await harness.UntilAsync(() => harness.Changes == 2);
        Assert.Equal(3, harness.Server.Connections);
    }

    [Fact]
    public async Task Reconnect_FollowsNewSetOfStreams()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => attempt == 1 ? Streams("/a", "/b") : Streams("/c");
        harness.Start();
        var first = await harness.Server.NextStreamAsync();
        var second = await harness.Server.NextStreamAsync();

        first.Close();
        var replacement = await harness.AdvanceUntilStreamAsync();

        Assert.Equal($"{BaseUrl}/c", replacement.Uri);
        await second.Closed.WaitAsync(Server.Timeout);
    }

    [Fact]
    public async Task Reconnect_StopsWhenStreamsAreNoLongerAdvertised()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => attempt == 1 ? Streams("/events") : Json("{\"flags\":[]}");
        harness.Start();
        (await harness.Server.NextStreamAsync()).Close();

        for (var i = 0; i < 10; i++)
        {
            await harness.SettleAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(30));
        }

        await harness.SettleAsync();
        Assert.Equal(2, harness.Server.BulkRequests.Count);
        Assert.Equal(1, harness.Server.Connections);
    }

    [Fact]
    public async Task Connect_DoesNotReportChangeWhenNothingWasMissed()
    {
        using var harness = new Harness();
        harness.Start();
        await harness.Server.NextStreamAsync();
        await harness.SettleAsync();

        Assert.Equal(0, harness.Changes);
    }

    [Fact]
    public async Task Connect_ReportsPossibleChangeAfterEarlierEvaluation()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>();
        using var harness = new Harness();
        harness.Server.BulkAsync = _ => response.Task;
        harness.Start();
        await harness.EvaluateAsync();

        response.SetResult(Streams("/events"));

        await harness.UntilAsync(() => harness.Changes == 1);
    }

    [Fact]
    public async Task Stream_ThatIsNotAnEventStreamIsNotReportedAsReconnected()
    {
        using var harness = new Harness();
        harness.Server.Stream = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") };
        harness.Start();

        for (var i = 0; i < 4; i++)
        {
            await harness.SettleAsync();
            harness.Clock.Advance(TimeSpan.FromSeconds(20));
        }

        await harness.SettleAsync();
        Assert.True(harness.Server.Connections > 1);
        Assert.Equal(0, harness.Changes);
    }

    [Theory]
    [InlineData("data:{\"type\":\"refetchEvaluation\"}\r\n\r\n", 1)]
    [InlineData("data: {\ndata: \"type\":\"refetchEvaluation\"}\n\n", 1)]
    [InlineData(": comment\n\ndata: {\"type\":\"other\"}\n\n", 0)]
    [InlineData("event: other\ndata: {\"type\":\"refetchEvaluation\"}\n\n", 0)]
    [InlineData("data: 1\n\ndata: []\n\ndata: {\"type\":1}\n\ndata: not json\n\n", 0)]
    public async Task Stream_ReportsOnlyRefetchEvaluationMessages(string message, int changes)
    {
        using var harness = new Harness();
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();

        stream.Send(message);
        stream.Send(RefetchEvent);

        await harness.UntilAsync(() => harness.Changes == changes + 1);
        await harness.SettleAsync();
        Assert.Equal(changes + 1, harness.Changes);
        Assert.Equal(1, harness.Server.Connections);
    }

    [Fact]
    public async Task Stream_IgnoresIncompleteMessage()
    {
        using var harness = new Harness();
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();

        stream.Send("data: {\"type\":\"refetchEvaluation\"}\n");
        stream.Close();
        await harness.SettleAsync();

        Assert.Equal(0, harness.Changes);
    }

    [Fact]
    public async Task Inactivity_ClosesStreamUntilNextEvaluation()
    {
        using var harness = new Harness();
        harness.Server.Bulk = attempt => Streams(1, $"/events?ticket={attempt}");
        harness.Start();
        var first = await harness.Server.NextStreamAsync();
        await harness.SettleAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await first.Closed.WaitAsync(Server.Timeout);
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        await harness.SettleAsync();
        Assert.Single(harness.Server.BulkRequests);

        await harness.EvaluateAsync("user-2");
        var second = await harness.Server.NextStreamAsync();
        Assert.Equal($"{BaseUrl}/events?ticket=2", second.Uri);
        Assert.Contains("\"targetingKey\":\"user-2\"", harness.Server.BulkRequests[1]);
        await harness.UntilAsync(() => harness.Changes == 1);
    }

    [Fact]
    public async Task Inactivity_EvaluationsKeepStreamOpen()
    {
        using var harness = new Harness();
        harness.Server.Bulk = _ => Streams(2, "/events");
        harness.Start();
        await harness.Server.NextStreamAsync();
        await harness.SettleAsync();

        for (var i = 0; i < 5; i++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(1.5));
            await harness.EvaluateAsync();
        }

        await harness.SettleAsync();
        Assert.Equal(1, harness.Server.Connections);
        Assert.Single(harness.Server.BulkRequests);
    }

    [Fact]
    public async Task Inactivity_ReconnectionsDoNotCountAsActivity()
    {
        using var harness = new Harness();
        harness.Server.Bulk = _ => Streams(60, "/events");
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();
        await harness.SettleAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(50));
        stream.Close();
        stream = await harness.AdvanceUntilStreamAsync();
        await harness.SettleAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(10));

        await stream.Closed.WaitAsync(Server.Timeout);
    }

    [Theory]
    [InlineData(10, 1, 5, false)]
    [InlineData(1, 300, 5, true)]
    [InlineData(null, 300, 121, false)]
    public async Task Inactivity_DelayPrefersClientOverride(int? clientDelay, int serverDelay, int elapsed, bool closed)
    {
        using var harness = new Harness(new OfrepOptions(BaseUrl)
        {
            InactivityDelay = clientDelay.HasValue ? TimeSpan.FromSeconds(clientDelay.Value) : null
        });
        harness.Server.Bulk = _ => Streams(serverDelay, "/events");
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();
        await harness.SettleAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(elapsed));
        await harness.SettleAsync();

        Assert.Equal(closed, stream.Closed.IsCompleted);
    }

    [Fact]
    public void InactivityDelay_MustBePositive()
    {
        using var server = new Server();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OfrepClient(new OfrepOptions(BaseUrl) { InactivityDelay = TimeSpan.Zero }, server));
    }

    [Theory]
    [InlineData("https://api.example.com/events", "Bearer secret")]
    [InlineData("https://stream.example.com/events", null)]
    [InlineData("http://api.example.com/events", null)]
    public async Task Connect_SendsConfiguredHeadersOnlyToServerOrigin(string url, string? authorization)
    {
        using var harness = new Harness(new OfrepOptions(BaseUrl) { Headers = new() { ["Authorization"] = "Bearer secret" } });
        harness.Server.Bulk = _ => Json($"{{\"eventStreams\":[{{\"type\":\"sse\",\"url\":\"{url}\"}}]}}");
        harness.Start();

        var stream = await harness.Server.NextStreamAsync();

        Assert.Equal(url, stream.Uri);
        Assert.Equal(authorization, stream.Authorization);
    }

    [Fact]
    public async Task DependencyInjection_ConnectsWithRegisteredHttpClient()
    {
        using var server = new Server();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient("ofrep").ConfigurePrimaryHttpMessageHandler(() => server);
        services.AddOpenFeature(builder => builder.AddOfrepProvider(options =>
        {
            options.BaseUrl = BaseUrl;
            options.HttpClientName = "ofrep";
        }));
        await using var serviceProvider = services.BuildServiceProvider();
        var provider = serviceProvider.GetRequiredService<FeatureProvider>();

        await provider.InitializeAsync(EvaluationContext.Empty);

        await server.NextStreamAsync();
        await provider.ShutdownAsync();
    }

    [Fact]
    public async Task Dispose_ClosesStreamAndStopsReconnecting()
    {
        var harness = new Harness();
        harness.Start();
        var stream = await harness.Server.NextStreamAsync();

        harness.Dispose();

        await stream.Closed.WaitAsync(Server.Timeout);
        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        await harness.SettleAsync();
        Assert.Equal(1, harness.Server.Connections);
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Streams(params string[] paths) => Streams(120, paths);

    private static HttpResponseMessage Streams(int inactivityDelaySec, params string[] paths) =>
        Json($"{{\"flags\":[],\"eventStreams\":[{string.Join(",", paths.Select(path =>
            $"{{\"type\":\"sse\",\"url\":\"{BaseUrl}{path}\",\"inactivityDelaySec\":{inactivityDelaySec}}}"))}]}}");

    private sealed class Harness : IDisposable
    {
        private readonly OfrepClient _client;
        private int _changes;

        public Harness(OfrepOptions? options = null)
        {
            this._client = new OfrepClient(options ?? new OfrepOptions(BaseUrl), this.Server, timeProvider: this.Clock);
            this._client.ConfigurationChanged += () => Interlocked.Increment(ref this._changes);
        }

        public Server Server { get; } = new();

        public FakeTimeProvider Clock { get; } = new();

        public int Changes => Volatile.Read(ref this._changes);

        public void Start() => this._client.StartEventStreams(EvaluationContext.Empty);

        public async Task EvaluateAsync(string targetingKey = "user") =>
            Assert.True((await this._client.EvaluateFlag("flag", false,
                EvaluationContext.Builder().SetTargetingKey(targetingKey).Build())).Value);

        /// <summary>Lets background work that doesn't depend on the clock finish.</summary>
        public Task SettleAsync() => Task.Delay(50);

        public async Task UntilAsync(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(Server.Timeout);
            while (!condition()) await Task.Delay(5, timeout.Token);
        }

        /// <summary>Advances the clock in steps until the client opens a stream.</summary>
        public async Task<EventStream> AdvanceUntilStreamAsync(TimeSpan? step = null)
        {
            var next = this.Server.NextStreamAsync();
            while (await Task.WhenAny(next, this.SettleAsync()) != next)
            {
                this.Clock.Advance(step ?? TimeSpan.FromSeconds(1));
            }

            return await next;
        }

        public void Dispose() => this._client.Dispose();
    }

    private sealed class Server : HttpMessageHandler
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
        private readonly Channel<EventStream> _streams = Channel.CreateUnbounded<EventStream>();
        private readonly List<string> _bulkRequests = [];
        private int _connections;

        public Func<int, HttpResponseMessage> Bulk
        {
            set => this.BulkAsync = attempt => Task.FromResult(value(attempt));
        }

        public Func<int, Task<HttpResponseMessage>> BulkAsync { get; set; } = _ => Task.FromResult(Streams("/events"));

        /// <summary>Answers a stream request, or returns <c>null</c> to open the stream.</summary>
        public Func<string, HttpResponseMessage?> Stream { get; set; } = _ => null;

        public int Connections => Volatile.Read(ref this._connections);

        public IReadOnlyList<string> BulkRequests
        {
            get { lock (this._bulkRequests) return this._bulkRequests.ToList(); }
        }

        public Task<EventStream> NextStreamAsync() => this._streams.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/ofrep/v1/evaluate/flags")
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                int attempt;
                lock (this._bulkRequests)
                {
                    this._bulkRequests.Add(body);
                    attempt = this._bulkRequests.Count;
                }

                return await this.BulkAsync(attempt);
            }

            if (request.Method == HttpMethod.Post) return Json("{\"value\":true}");

            Assert.Equal("text/event-stream", request.Headers.Accept.ToString());
            Interlocked.Increment(ref this._connections);
            var uri = request.RequestUri!.AbsoluteUri;
            if (this.Stream(uri) is { } response) return response;

            var stream = new EventStream
            {
                Uri = uri,
                Authorization = request.Headers.Authorization?.ToString(),
                LastEventId = request.Headers.TryGetValues("Last-Event-ID", out var ids) ? ids.Single() : null
            };
            this._streams.Writer.TryWrite(stream);
            var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    private sealed class EventStream : Stream
    {
        private readonly Channel<string> _messages = Channel.CreateUnbounded<string>();
        private readonly TaskCompletionSource<bool> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[] _buffer = [];
        private int _offset;

        public required string Uri { get; init; }
        public string? Authorization { get; init; }
        public string? LastEventId { get; init; }

        /// <summary>Completes when the client closes the stream.</summary>
        public Task Closed => this._closed.Task;

        public void Send(string message) => this._messages.Writer.TryWrite(message);

        public override void Close()
        {
            this._messages.Writer.TryComplete();
            base.Close();
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (this._offset >= this._buffer.Length)
            {
                if (!await this._messages.Reader.WaitToReadAsync(cancellationToken)) return 0;
                this._messages.Reader.TryRead(out var message);
                this._buffer = Encoding.UTF8.GetBytes(message!);
                this._offset = 0;
            }

            var count = Math.Min(buffer.Length, this._buffer.Length - this._offset);
            this._buffer.AsMemory(this._offset, count).CopyTo(buffer);
            this._offset += count;
            return count;
        }

        protected override void Dispose(bool disposing)
        {
            this._closed.TrySetResult(true);
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
#endif
