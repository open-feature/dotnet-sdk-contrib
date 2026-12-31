using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using OpenFeature.Model;
using OpenFeature.Providers.Memory;

namespace OpenFeature.Tck;

/// <summary>
/// The control for the in-memory provider of the SDK, and the example for a provider without a backend: it changes the
/// provider itself. A provider that has a backend must not do that.
/// </summary>
public sealed class InMemoryControl : IBackendControl
{
    // The only targeting rule of the flag set: this key resolves "hit", any other "miss".
    private const string MatchingTargetingKey = "5c3d8535-f81a-4478-a6d3-afaa4d51199e";

    private InMemoryProvider? _provider;

    /// <inheritdoc />
    public BackendType BackendType => BackendType.InProcess;

    /// <summary>Creates a provider with the canonical flag set.</summary>
    /// <returns>The provider the next change applies to.</returns>
    public FeatureProvider CreateProvider() => this._provider = new InMemoryProvider(Flags());

    /// <summary>Does nothing: each scenario gets a new provider with the unchanged flag set.</summary>
    /// <returns>A completed task.</returns>
    public Task PrepareScenarioAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task ChangeFlagAsync() => this._provider!.UpdateFlagsAsync(Flags(changingFlag: "bar"));

    /// <summary>The canonical flag set, as the in-memory provider takes it.</summary>
    internal static Dictionary<string, Flag> Flags(string? changingFlag = null)
    {
        using var document = JsonDocument.Parse(ProviderTck.CanonicalFlags);
        return document.RootElement.GetProperty("flags").EnumerateObject().ToDictionary(
            flag => flag.Name,
            flag => ToFlag(flag.Name, flag.Value, flag.Name == "changing-flag" ? changingFlag : null));
    }

    private static Flag ToFlag(string name, JsonElement flag, string? variant)
    {
        var variants = flag.GetProperty("variants").EnumerateObject().ToDictionary(v => v.Name, v => v.Value);

        return variants.Values.First().ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => Create(v => v.GetBoolean()),
            JsonValueKind.String => Create(v => v.GetString()!),
            JsonValueKind.Object => Create(ToValue),
            // The one number an int cannot hold. No .NET provider is asked for it.
            JsonValueKind.Number when variants.Values.Any(v => v.GetDouble() > int.MaxValue) => Create(v => v.GetInt64()),
            // A float is written with a point, as in 10.0.
            JsonValueKind.Number when variants.Values.Any(v => v.GetRawText().Contains(".")) => Create(v => v.GetDouble()),
            _ => Create(v => v.GetInt32()),
        };

        Flag Create<T>(Func<JsonElement, T> convert) => new Flag<T>(
            variants.ToDictionary(v => v.Key, v => convert(v.Value)),
            variant ?? flag.GetProperty("defaultVariant").GetString()!,
            flag.TryGetProperty("targeting", out _) ? context => context.TargetingKey == MatchingTargetingKey ? "hit" : string.Empty : null,
            disabled: flag.GetProperty("state").GetString() == "DISABLED");
    }

    private static Value ToValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => new Value(new Structure(element.EnumerateObject().ToDictionary(m => m.Name, m => ToValue(m.Value)))),
        JsonValueKind.String => new Value(element.GetString()!),
        JsonValueKind.Number => new Value(element.GetDouble()),
        _ => new Value(element.GetBoolean()),
    };
}
