using System.Threading.Tasks;

namespace OpenFeature.Tck;

/// <summary>How a run changed its backend. The output names it, because it decides what a result is worth.</summary>
public enum BackendType
{
    /// <summary>Over the control API of the specification, as every provider with a backend has to.</summary>
    Http,

    /// <summary>By changing the provider in this process. Only for a provider without a backend.</summary>
    InProcess,

    /// <summary>In some other way this suite does not know.</summary>
    Custom,
}

/// <summary>
/// Changes the backend for the scenarios. <see cref="ComposeControl"/> and <see cref="HttpControl"/> are for providers
/// with a backend. A provider without one writes its own; <see cref="InMemoryControl"/> is the example.
/// </summary>
public interface IBackendControl
{
    /// <summary>How this control changes the backend.</summary>
    BackendType BackendType { get; }

    /// <summary>
    /// Called before every scenario, before the provider is created. Afterwards the backend can be reached and serves
    /// the canonical flag set.
    /// </summary>
    /// <returns>A task that completes once that is the case.</returns>
    Task PrepareScenarioAsync();

    /// <summary>Changes the value of <c>changing-flag</c>. To which value does not matter.</summary>
    /// <returns>A task that completes once the backend serves the new value.</returns>
    Task ChangeFlagAsync();
}

/// <summary>A control that can also cut the provider off from its backend. <see cref="Capability.Stale"/> needs it.</summary>
public interface IConnectionControl
{
    /// <summary>Makes the backend unreachable, without stopping a container.</summary>
    /// <returns>A task that completes once it is unreachable.</returns>
    Task DisconnectAsync();

    /// <summary>Makes the backend reachable again, with the same flags as before.</summary>
    /// <returns>A task that completes once it is reachable.</returns>
    Task ReconnectAsync();
}
