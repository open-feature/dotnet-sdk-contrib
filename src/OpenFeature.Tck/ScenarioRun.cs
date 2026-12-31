using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OpenFeature.Constant;
using OpenFeature.Isolated;
using OpenFeature.Model;

namespace OpenFeature.Tck;

/// <summary>
/// Runs the steps of one scenario and holds what they share. Each scenario has its own instance of the SDK, so nothing
/// a provider still does after its scenario can reach the next one.
/// </summary>
internal sealed class ScenarioRun
{
    /// <summary>Every step of the canonical scenarios. Each text has exactly one match.</summary>
    internal static readonly IReadOnlyList<KeyValuePair<Regex, Func<ScenarioRun, Match, Step, Task>>> Definitions = new[]
    {
        // The provider
        Define("an? stable provider", (run, _, _) => run.StartStableProviderAsync()),
        Define("an? unavailable provider", (run, _, _) => run.StartUnavailableProviderAsync()),
        Define("the provider is shut down", (run, _, _) => run.ShutDownProviderAsync()),
        Define("the provider is initialized again", (run, _, _) => run.InitializeProviderAsync()),
        Define(@"the shutdown should have completed within (\d+)ms", (run, m, _) => run.ShutdownTook(Milliseconds(m.Groups[1]))),
        Define("the provider metadata name should not be empty", (run, _, _) => run.ProviderHasName()),

        // The flag
        Define(@"an? (Boolean|String|Integer|Float|Object)-flag with key ""([^""]*)"" and a default value ""([^""]*)""", (run, m, _) => run.UseFlag(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)),
        Define(@"a context containing a targeting key with value ""([^""]*)""", (run, m, _) => run.UseTargetingKey(m.Groups[1].Value)),
        Define("the flag was evaluated with details", (run, _, _) => run.EvaluateAsync()),
        Define(@"the resolved details value should be ""([^""]*)""", (run, m, _) => run.Expect("the value", FlagValues.Parse(run.FlagType, m.Groups[1].Value), run.Details.Value)),
        Define("the resolved object value should contain", (run, _, step) => run.ObjectContains(step)),
        Define("the resolved value is remembered", (run, _, _) => run.RememberValue()),
        Define("the resolved details value should have changed", (run, _, _) => run.ValueChanged()),
        Define(@"the variant should be ""([^""]*)""", (run, m, _) => run.Expect("the variant", m.Groups[1].Value, run.Details.Variant)),
        Define(@"the reason should be ""([^""]*)""", (run, m, _) => run.Expect("the reason", m.Groups[1].Value, run.Details.Reason)),
        Define(@"the error-code should be ""([^""]*)""", (run, m, _) => run.Expect("the error code", m.Groups[1].Value, run.Details.ErrorCode)),
        Define("the error message should be empty", (run, _, _) => run.Expect("the error message", string.Empty, run.Details.ErrorMessage ?? string.Empty)),
        Define("no exception should have been thrown", (run, _, _) => run.NothingThrown()),

        // Events and the backend
        Define("an? (ready|stale|error|change) event handler", (run, m, _) => run.AddHandler(m.Groups[1].Value)),
        Define("an? (ready|stale|error|change) event was fired", (run, m, _) => run.EventArrivesAsync(m.Groups[1].Value, run._options.EventTimeout)),
        Define("the (ready|stale|error|change) event handler should have been executed", (run, m, _) => run.EventArrivesAsync(m.Groups[1].Value, run._options.EventTimeout)),
        Define(@"the (ready|stale|error|change) event handler should have been executed within (\d+)ms", (run, m, _) => run.EventArrivesAsync(m.Groups[1].Value, Milliseconds(m.Groups[2]))),
        Define("the flag should be part of the event payload", (run, _, _) => run.EventNamesFlag()),
        Define("the client should be in (ready|stale|error) state", (run, m, _) => run.ClientReachesStateAsync(m.Groups[1].Value)),
        Define("the flag was modified", (run, _, _) => run.ControlAsync("changing the flag", run._options.Control.ChangeFlagAsync)),
        Define("the connection is lost", (run, _, _) => run.ControlAsync("cutting the connection", run.Connection.DisconnectAsync)),
        Define("the connection is restored", (run, _, _) => run.ControlAsync("restoring the connection", run.Connection.ReconnectAsync)),
    };

    private readonly ProviderTckOptions _options;
    private readonly Api _api = OpenFeatureFactory.CreateIsolated();
    private readonly Dictionary<string, EventRecorder> _recorders = new();

    // What the scenario asked of the provider directly or through the client, and what that threw.
    private readonly List<string> _calls = new();
    private readonly List<string> _thrown = new();

    private FeatureProvider? _provider;
    private FeatureClient? _client;
    private (string Type, string Key, object Default)? _flag;
    private EvaluationContext? _context;
    private EvaluationResult? _details;
    private EvaluationResult? _remembered;
    private TimeSpan? _shutdownTook;

    internal ScenarioRun(ProviderTckOptions options)
    {
        this._options = options;
    }

    /// <summary>Whether backend and provider got ready. Null as long as the scenario did not ask for it.</summary>
    internal bool? BecameReady { get; private set; }

    /// <summary>Prepares the backend and runs the steps. The first one that fails ends the scenario.</summary>
    internal async Task RunAsync(Scenario scenario)
    {
        this.BecameReady = false;
        await this.ControlAsync("preparing the backend", this._options.Control.PrepareScenarioAsync).ConfigureAwait(false);
        this.BecameReady = null;

        foreach (var step in scenario.Steps)
        {
            try
            {
                var matches = Definitions.Select(d => (Match: d.Key.Match(step.Text), Run: d.Value)).Where(d => d.Match.Success).ToList();
                if (matches.Count != 1)
                {
                    throw new InvalidOperationException($"{matches.Count} step definitions match");
                }

                await matches[0].Run(this, matches[0].Match, step).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"step \"{step.Text}\": {e.Message}", e);
            }
        }
    }

    /// <summary>
    /// Shuts the provider down through the SDK. Shutting the whole instance down also waits for it, which replacing
    /// the provider does not.
    /// </summary>
    internal Task EndAsync() => this._options.ReadyTimeout.Within("shutting the provider down after the scenario", this._api.ShutdownAsync);

    private string FlagType => this.Flag.Type;

    private (string Type, string Key, object Default) Flag => this._flag ?? throw new InvalidOperationException("the scenario named no flag");

    private FeatureProvider Provider => this._provider ?? throw new InvalidOperationException("the scenario started no provider");

    private FeatureClient Client => this._client ?? throw new InvalidOperationException("the scenario started no provider");

    private EvaluationResult Details => this._details ??
        throw new InvalidOperationException(this._thrown.Count == 0 ? "the flag was not evaluated" : $"there is no result: {this._thrown.Last()}");

    private IConnectionControl Connection => (IConnectionControl)this._options.Control;

    private async Task StartStableProviderAsync()
    {
        this.BecameReady = false;
        var limit = this._options.ReadyTimeout;
        await this.CreateProviderAsync(this._options.CreateProvider).ConfigureAwait(false);

        var ready = new EventRecorder();
        var error = new EventRecorder();
        this.Client.AddHandler(ProviderEventTypes.ProviderReady, ready.Record);
        this.Client.AddHandler(ProviderEventTypes.ProviderError, error.Record);
        await limit.Within("initializing the provider", () => this._api.SetProviderAsync(this._options.Name, this.Provider)).ConfigureAwait(false);

        // The SDK does not throw when the initialization failed.
        if (this.Client.ProviderStatus != ProviderStatus.Ready)
        {
            await error.NextAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            throw new InvalidOperationException($"the provider is not ready but {this.Client.ProviderStatus}: {error.Last?.Message ?? "no error event"}");
        }

        // The SDK calls a new handler at once if the provider is ready, and again if it has yet to deliver that ready
        // event. So the scenario adds its handlers only after the event has been delivered.
        if (!await ready.NextAsync(limit).ConfigureAwait(false))
        {
            throw new TimeoutException($"no ready event within {limit.Seconds()}");
        }

        this.BecameReady = true;
    }

    private async Task StartUnavailableProviderAsync()
    {
        await this.CreateProviderAsync(this._options.CreateUnavailableProvider!).ConfigureAwait(false);

        // Not awaited: the scenario limits how long the provider may take to report the error.
        _ = Task.Run(() => this._api.SetProviderAsync(this._options.Name, this.Provider));
    }

    private async Task CreateProviderAsync(Func<FeatureProvider> create)
    {
        this._provider = await this._options.ReadyTimeout.Within("creating the provider", () => Task.FromResult(create())).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the factory returned no provider");
        this._client = this._api.GetClient(this._options.Name);
    }

    // The next two call the provider itself. The SDK would shut it down only once, and never initialize it again.
    private async Task ShutDownProviderAsync()
    {
        var watch = Stopwatch.StartNew();
        var returned = await this.CallAsync("the shutdown", () => this.Provider.ShutdownAsync()).ConfigureAwait(false);
        this._shutdownTook = returned ? watch.Elapsed : null;
    }

    private Task InitializeProviderAsync() => this.CallAsync("the initialization", () => this.Provider.InitializeAsync(EvaluationContext.Empty));

    /// <returns>Whether the call returned without throwing.</returns>
    private async Task<bool> CallAsync(string what, Func<Task> call)
    {
        this._calls.Add(what);
        try
        {
            await this._options.ReadyTimeout.Within(what, call).ConfigureAwait(false);
            return true;
        }
        catch (Exception e)
        {
            this._thrown.Add($"{what} threw {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    private Task ShutdownTook(TimeSpan limit)
    {
        var took = this._shutdownTook ?? throw new InvalidOperationException(this._thrown.LastOrDefault() ?? "the provider was not shut down");
        return Check(took <= limit, $"the shutdown took {took.TotalMilliseconds:0} ms");
    }

    private Task ProviderHasName() => Check(!string.IsNullOrWhiteSpace(this.Provider.GetMetadata()?.Name), "the name is empty");

    private Task UseFlag(string type, string key, string defaultValue)
    {
        this._flag = (type, key, FlagValues.Parse(type, defaultValue));
        return Task.CompletedTask;
    }

    private Task UseTargetingKey(string key)
    {
        this._context = EvaluationContext.Builder().SetTargetingKey(key).Build();
        return Task.CompletedTask;
    }

    private Task EvaluateAsync()
    {
        this._details = null;
        var client = this.Client;
        var (_, key, defaultValue) = this.Flag;
        return this.CallAsync("the evaluation", async () => this._details = defaultValue switch
        {
            bool value => EvaluationResult.Of(await client.GetBooleanDetailsAsync(key, value, this._context).ConfigureAwait(false)),
            string value => EvaluationResult.Of(await client.GetStringDetailsAsync(key, value, this._context).ConfigureAwait(false)),
            int value => EvaluationResult.Of(await client.GetIntegerDetailsAsync(key, value, this._context).ConfigureAwait(false)),
            double value => EvaluationResult.Of(await client.GetDoubleDetailsAsync(key, value, this._context).ConfigureAwait(false)),
            _ => EvaluationResult.Of(await client.GetObjectDetailsAsync(key, (Value)defaultValue, this._context).ConfigureAwait(false)),
        });
    }

    private Task ObjectContains(Step step)
    {
        var structure = (this.Details.Value as Value)?.AsStructure
            ?? throw new InvalidOperationException($"the value is no structure but {FlagValues.Format(this.Details.Value)}");
        foreach (var row in step.Table!.Skip(1))
        {
            var expected = FlagValues.Parse(row[1], row[2]);
            structure.TryGetValue(row[0], out var actual);
            if (!FlagValues.MemberEquals(expected, actual))
            {
                throw new InvalidOperationException($"\"{row[0]}\" should be {FlagValues.Format(expected)}, but is {FlagValues.Format(actual)}");
            }
        }

        return Task.CompletedTask;
    }

    private Task RememberValue()
    {
        this._remembered = this.Details;
        return Task.CompletedTask;
    }

    private Task ValueChanged()
    {
        var before = this._remembered ?? throw new InvalidOperationException("no value was remembered");
        return Check(!Equals(before.Value, this.Details.Value), $"the value is still {FlagValues.Format(before.Value)}");
    }

    /// <summary>Fails when nothing was called: then nothing could have thrown.</summary>
    private Task NothingThrown() => Check(
        this._calls.Count > 0 && this._thrown.Count == 0,
        this._calls.Count == 0 ? "the scenario did not call the provider" : string.Join("; ", this._thrown));

    private Task AddHandler(string kind)
    {
        if (!this._recorders.ContainsKey(kind))
        {
            var recorder = this._recorders[kind] = new EventRecorder();
            this.Client.AddHandler(EventType(kind), recorder.Record);
        }

        return Task.CompletedTask;
    }

    private async Task EventArrivesAsync(string kind, TimeSpan limit)
    {
        if (!await this.Recorder(kind).NextAsync(limit).ConfigureAwait(false))
        {
            throw new TimeoutException($"no {kind} event within {limit.Seconds()}");
        }
    }

    private EventRecorder Recorder(string kind) =>
        this._recorders.TryGetValue(kind, out var recorder) ? recorder : throw new InvalidOperationException($"the scenario added no {kind} event handler");

    private Task EventNamesFlag()
    {
        var changed = this.Recorder("change").Last?.FlagsChanged ?? new List<string>();
        return Check(changed.Contains(this.Flag.Key), $"the event names [{string.Join(", ", changed)}], not \"{this.Flag.Key}\"");
    }

    /// <summary>Waits for the state, because the SDK sets it on a thread of its own.</summary>
    private async Task ClientReachesStateAsync(string state)
    {
        var expected = state == "ready" ? ProviderStatus.Ready : state == "stale" ? ProviderStatus.Stale : ProviderStatus.Error;
        var watch = Stopwatch.StartNew();
        while (this.Client.ProviderStatus != expected)
        {
            if (watch.Elapsed > this._options.ReadyTimeout)
            {
                throw new TimeoutException($"the client is still {this.Client.ProviderStatus}");
            }

            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private Task ControlAsync(string what, Func<Task> call) => this._options.ReadyTimeout.Within(what, call);

    private static KeyValuePair<Regex, Func<ScenarioRun, Match, Step, Task>> Define(string pattern, Func<ScenarioRun, Match, Step, Task> run) =>
        new(new Regex($"^(?:{pattern})$", RegexOptions.CultureInvariant), run);

    private static TimeSpan Milliseconds(Group group) => TimeSpan.FromMilliseconds(int.Parse(group.Value, CultureInfo.InvariantCulture));

    private static ProviderEventTypes EventType(string kind) => kind switch
    {
        "ready" => ProviderEventTypes.ProviderReady,
        "stale" => ProviderEventTypes.ProviderStale,
        "error" => ProviderEventTypes.ProviderError,
        _ => ProviderEventTypes.ProviderConfigurationChanged,
    };

    /// <summary>Compares a part of the evaluation. The message adds the error of the evaluation, which often explains it.</summary>
    private Task Expect(string what, object expected, object? actual)
    {
        var error = string.Join(": ", new[] { this.Details.ErrorCode, this.Details.ErrorMessage }.Where(e => !string.IsNullOrEmpty(e)));
        return Check(
            Equals(expected, actual),
            $"{what} should be {FlagValues.Format(expected)}, but is {FlagValues.Format(actual)}{(error.Length == 0 ? string.Empty : $" (error: {error})")}");
    }

    private static Task Check(bool holds, string otherwise) => holds ? Task.CompletedTask : throw new InvalidOperationException(otherwise);

    /// <summary>The details of an evaluation, whatever the type of the flag.</summary>
    private sealed class EvaluationResult
    {
        internal object? Value { get; private set; }

        internal string? Variant { get; private set; }

        internal string? Reason { get; private set; }

        internal string ErrorCode { get; private set; } = string.Empty;

        internal string? ErrorMessage { get; private set; }

        internal static EvaluationResult Of<T>(FlagEvaluationDetails<T> details) => new()
        {
            Value = details.Value,
            Variant = details.Variant,
            Reason = details.Reason,
            ErrorCode = CodeOf(details.ErrorType),
            ErrorMessage = details.ErrorMessage,
        };

        // The SDK keeps the code of the specification in the description of the enum member.
        private static string CodeOf(ErrorType error) => error == ErrorType.None
            ? string.Empty
            : typeof(ErrorType).GetField(error.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? error.ToString();
    }
}
