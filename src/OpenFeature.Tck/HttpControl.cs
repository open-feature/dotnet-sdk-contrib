using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace OpenFeature.Tck;

/// <summary>
/// Changes a backend over the control API of the specification (<c>openapi/control-api.yaml</c>). Use it directly only
/// for a backend that already runs; <see cref="ComposeControl"/> starts one.
/// </summary>
public class HttpControl : IBackendControl, IConnectionControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly Func<Uri> _baseUrl;
    private readonly string _start;

    // /reset neither starts a backend that is down nor chooses the configuration, so the first scenario and each one
    // after an outage use /start.
    private bool _needsStart = true;
    private bool _hasNoReset;

    /// <summary>Creates the control.</summary>
    /// <param name="baseUrl">The address of the control API. Called when it is needed, as a port may not be known before.</param>
    /// <param name="configuration">The configuration of the backend that serves the canonical flag set.</param>
    public HttpControl(Func<Uri> baseUrl, string configuration = "default")
    {
        this._baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
        this._start = $"start?config={Uri.EscapeDataString(configuration)}";
    }

    /// <inheritdoc />
    public BackendType BackendType => BackendType.Http;

    /// <inheritdoc />
    public async Task PrepareScenarioAsync()
    {
        if (!this._needsStart && !this._hasNoReset)
        {
            var status = await this.PostAsync("reset").ConfigureAwait(false);
            if (status is not (HttpStatusCode.NotFound or HttpStatusCode.NotImplemented))
            {
                RequireOk("reset", status);
                return;
            }

            this._hasNoReset = true;
        }

        await this.ReconnectAsync().ConfigureAwait(false);
        this._needsStart = false;
    }

    /// <inheritdoc />
    public async Task ChangeFlagAsync() => RequireOk("change", await this.PostAsync("change").ConfigureAwait(false));

    /// <inheritdoc />
    public async Task DisconnectAsync()
    {
        this._needsStart = true;
        RequireOk("stop", await this.PostAsync("stop").ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task ReconnectAsync() => RequireOk(this._start, await this.PostAsync(this._start).ConfigureAwait(false));

    /// <summary>
    /// Waits until the control API answers. A 404 counts, because <c>/healthz</c> is optional. Nothing waits after any
    /// other call: the backend answers only once the change is in effect.
    /// </summary>
    internal async Task AwaitReadyAsync(TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            string last;
            try
            {
                using var response = await Http.GetAsync(this.Address("healthz")).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound)
                {
                    return;
                }

                last = $"it answered {(int)response.StatusCode}";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                last = e.Message;
            }

            if (watch.Elapsed > limit)
            {
                throw new TimeoutException($"The control API at {this._baseUrl()} is not ready: {last}. StartupTimeout gives it more time.");
            }

            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    private async Task<HttpStatusCode> PostAsync(string path)
    {
        using var response = await Http.PostAsync(this.Address(path), null).ConfigureAwait(false);
        return response.StatusCode;
    }

    private Uri Address(string path) => new($"{this._baseUrl().AbsoluteUri.TrimEnd('/')}/{path}");

    private static void RequireOk(string path, HttpStatusCode status)
    {
        if (status != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"POST /{path} of the control API answered {(int)status}");
        }
    }
}
