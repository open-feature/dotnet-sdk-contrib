using System;
using System.Collections.Generic;

namespace OpenFeature.Tck;

/// <summary>What <see cref="ProviderTck.Run"/> tests: one configuration of one provider.</summary>
public sealed class ProviderTckOptions
{
    /// <summary>Creates the options.</summary>
    /// <param name="name">The name of the suite, for example <c>flagd-rpc</c>. The output starts with it.</param>
    /// <param name="control">Changes the backend. Use one for each run.</param>
    /// <param name="createProvider">Creates a new provider. Called once per scenario, when the backend is up.</param>
    public ProviderTckOptions(string name, IBackendControl control, Func<FeatureProvider> createProvider)
    {
        this.Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("The suite needs a name.", nameof(name)) : name;
        this.Control = control ?? throw new ArgumentNullException(nameof(control));
        this.CreateProvider = createProvider ?? throw new ArgumentNullException(nameof(createProvider));
    }

    /// <summary>The name of the suite.</summary>
    public string Name { get; }

    /// <summary>Changes the backend.</summary>
    public IBackendControl Control { get; }

    /// <summary>Creates the provider under test.</summary>
    public Func<FeatureProvider> CreateProvider { get; }

    /// <summary>Creates a provider that cannot reach its backend. <see cref="Capability.UnavailableInit"/> needs it.</summary>
    public Func<FeatureProvider>? CreateUnavailableProvider { get; set; }

    /// <summary>What the provider claims. Nothing by default. A claim that fails, fails the run.</summary>
    public IReadOnlyCollection<Capability> Capabilities { get; set; } = Array.Empty<Capability>();

    /// <summary>Defects that explain an unclaimed capability or a failing basic scenario.</summary>
    public IReadOnlyCollection<KnownDeviation> KnownDeviations { get; set; } = Array.Empty<KnownDeviation>();

    /// <summary>How long the suite waits for an event, unless the scenario says how long.</summary>
    public TimeSpan EventTimeout { get; set; } = TimeSpan.FromSeconds(12);

    /// <summary>How long the provider may take to get ready. Also the limit for any other single call.</summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the backend may take to start, pulling its images included.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// For debugging: runs only the scenarios whose line in the output contains this text, for example
    /// <c>errors.feature:29</c>. Such a run never passes.
    /// </summary>
    public string? OnlyScenario { get; set; }
}
