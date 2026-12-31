using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.Memory;

namespace OpenFeature.Tck.Test;

/// <summary>
/// A provider with a real initialization and a backend that can go away, all in this process. A test replaces one
/// behaviour with a wrong one and checks that the run fails.
/// </summary>
internal sealed class ControllableProvider : FeatureProvider
{
    private readonly ControllableControl _backend;
    private InMemoryProvider? _flags;

    internal ControllableProvider(ControllableControl backend)
    {
        this._backend = backend;
    }

    internal string Name { get; set; } = "controllable";

    internal Func<Task> OnInitialize { get; set; } = () => Task.CompletedTask;

    internal Func<Task> OnShutdown { get; set; } = () => Task.CompletedTask;

    internal Func<Task> OnEvaluate { get; set; } = () => Task.CompletedTask;

    /// <summary>Changes what a string flag resolves to.</summary>
    internal Func<ResolutionDetails<string>, ResolutionDetails<string>> OnString { get; set; } = details => details;

    public override Metadata GetMetadata() => new(this.Name);

    public override async Task InitializeAsync(EvaluationContext context, CancellationToken cancellationToken = default)
    {
        await this.OnInitialize();
        this._flags = this._backend.IsUp ? new InMemoryProvider(this._backend.Flags) : throw new InvalidOperationException("the backend is down");
    }

    public override Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        this._flags = null;
        return this.OnShutdown();
    }

    internal async Task EmitAsync(ProviderEventTypes type, List<string>? changed = null)
    {
        this._flags = new InMemoryProvider(this._backend.Flags);
        await this.EventChannel.Writer.WriteAsync(new ProviderEventPayload { Type = type, ProviderName = this.Name, FlagsChanged = changed });
    }

    public override async Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext? context = null, CancellationToken cancellationToken = default)
    {
        await this.OnEvaluate();
        return await this.Flags.ResolveBooleanValueAsync(flagKey, defaultValue, context, cancellationToken);
    }

    public override async Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext? context = null, CancellationToken cancellationToken = default) =>
        this.OnString(await this.Flags.ResolveStringValueAsync(flagKey, defaultValue, context, cancellationToken));

    public override Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext? context = null, CancellationToken cancellationToken = default) =>
        this.Flags.ResolveIntegerValueAsync(flagKey, defaultValue, context, cancellationToken);

    public override Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext? context = null, CancellationToken cancellationToken = default) =>
        this.Flags.ResolveDoubleValueAsync(flagKey, defaultValue, context, cancellationToken);

    public override Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext? context = null, CancellationToken cancellationToken = default) =>
        this.Flags.ResolveStructureValueAsync(flagKey, defaultValue, context, cancellationToken);

    private InMemoryProvider Flags => this._flags ?? throw new InvalidOperationException("the provider is not initialized");
}

/// <summary>The backend of <see cref="ControllableProvider"/>.</summary>
internal sealed class ControllableControl : IBackendControl, IConnectionControl
{
    private ControllableProvider? _provider;

    public BackendType BackendType => BackendType.Custom;

    internal bool IsUp { get; private set; }

    internal Dictionary<string, Flag> Flags { get; set; } = InMemoryControl.Flags();

    /// <summary>What the provider reports when its backend is gone.</summary>
    internal ProviderEventTypes OnDisconnect { get; set; } = ProviderEventTypes.ProviderStale;

    internal List<string> ReportedChange { get; set; } = new() { "changing-flag" };

    internal Func<Task> OnPrepare { get; set; } = () => Task.CompletedTask;

    internal int Prepared { get; private set; }

    internal ControllableProvider Create(Action<ControllableProvider>? change = null)
    {
        this._provider = new ControllableProvider(this);
        change?.Invoke(this._provider);
        return this._provider;
    }

    internal ControllableProvider CreateUnavailable() => new(new ControllableControl());

    public Task PrepareScenarioAsync()
    {
        this.Prepared++;
        this.IsUp = true;
        this.Flags = InMemoryControl.Flags();
        return this.OnPrepare();
    }

    public Task ChangeFlagAsync()
    {
        this.Flags = InMemoryControl.Flags("bar");
        return this._provider!.EmitAsync(ProviderEventTypes.ProviderConfigurationChanged, this.ReportedChange);
    }

    public Task DisconnectAsync()
    {
        this.IsUp = false;
        return this._provider!.EmitAsync(this.OnDisconnect);
    }

    public Task ReconnectAsync()
    {
        this.IsUp = true;
        return this._provider!.EmitAsync(ProviderEventTypes.ProviderReady);
    }
}
