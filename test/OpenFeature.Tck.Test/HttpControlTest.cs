using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Xunit;

namespace OpenFeature.Tck.Test;

public sealed class HttpControlTest : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<string> _requests = new();
    private readonly Dictionary<string, Queue<int>> _answers = new();
    private readonly HttpControl _control;

    public HttpControlTest()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        this._listener.Prefixes.Add($"http://localhost:{port}/");
        this._listener.Start();
        _ = this.ServeAsync();
        this._control = new HttpControl(() => new Uri($"http://localhost:{port}/api"), "a b");
    }

    public void Dispose() => this._listener.Close();

    [Fact]
    public async Task StartsFirstAndResetsAfterwards()
    {
        await this._control.PrepareScenarioAsync();
        await this._control.PrepareScenarioAsync();
        await this._control.ChangeFlagAsync();

        Assert.Equal(new[] { "POST /api/start?config=a%20b", "POST /api/reset", "POST /api/change" }, this._requests);
    }

    [Fact]
    public async Task StartsAgainAfterAnOutage()
    {
        await this._control.PrepareScenarioAsync();
        await this._control.DisconnectAsync();
        await this._control.ReconnectAsync();
        await this._control.PrepareScenarioAsync();

        Assert.Equal(new[] { "POST /api/start?config=a%20b", "POST /api/stop", "POST /api/start?config=a%20b", "POST /api/start?config=a%20b" }, this._requests);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(501)]
    public async Task StartsWhereThereIsNoReset(int status)
    {
        this.Answer("/api/reset", status);

        await this._control.PrepareScenarioAsync();
        await this._control.PrepareScenarioAsync();
        await this._control.PrepareScenarioAsync();

        Assert.Equal(new[] { "POST /api/start?config=a%20b", "POST /api/reset", "POST /api/start?config=a%20b", "POST /api/start?config=a%20b" }, this._requests);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(202)]
    public async Task OnlyA200Counts(int status)
    {
        this.Answer("/api/start", status, 200);
        this.Answer("/api/reset", status);
        this.Answer("/api/change", status);
        this.Answer("/api/stop", status);

        await Assert.ThrowsAsync<InvalidOperationException>(this._control.PrepareScenarioAsync);
        await this._control.PrepareScenarioAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(this._control.PrepareScenarioAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(this._control.ChangeFlagAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(this._control.DisconnectAsync);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(404)]
    public async Task WaitsUntilTheControlApiAnswers(int ready)
    {
        this.Answer("/api/healthz", 503, ready);

        await this._control.AwaitReadyAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new[] { "GET /api/healthz", "GET /api/healthz" }, this._requests);
    }

    private void Answer(string path, params int[] statuses) => this._answers[path] = new Queue<int>(statuses);

    private async Task ServeAsync()
    {
        while (this._listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await this._listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            this._requests.Add($"{context.Request.HttpMethod} {context.Request.RawUrl}");
            context.Response.StatusCode = this._answers.TryGetValue(context.Request.Url!.AbsolutePath, out var answers) && answers.Count > 0 ? answers.Dequeue() : 200;
            context.Response.Close();
        }
    }
}
