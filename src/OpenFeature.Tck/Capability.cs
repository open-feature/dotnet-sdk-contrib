using System.Collections.Generic;
using System.Linq;

namespace OpenFeature.Tck;

/// <summary>
/// An optional part of the provider contract. Each one is a tag in the scenarios, and a scenario runs only if all its
/// capabilities are claimed. Appendix F of the specification, "Capabilities", explains them.
/// </summary>
/// <remarks>
/// Two tags of the specification are missing on purpose, because nobody can claim them: <c>@caching</c> has no
/// scenarios yet, and <c>@large-integers</c> cannot be asked of a .NET provider, whose integers have 32 bits.
/// </remarks>
public enum Capability
{
    /// <summary>Emits events. Claim it together with <see cref="ConfigurationChange"/> or <see cref="Stale"/>.</summary>
    Events,

    /// <summary>Has an initialization that reaches the backend, with an outcome that can be seen.</summary>
    Lifecycle,

    /// <summary>Can be initialized again after a shutdown. Needs <see cref="Lifecycle"/>.</summary>
    Reinitialization,

    /// <summary>Becomes stale and says so when it loses its backend. Needs <see cref="Events"/>.</summary>
    Stale,

    /// <summary>Reports an error instead of hanging when the backend cannot be reached. Needs <see cref="Lifecycle"/>.</summary>
    UnavailableInit,

    /// <summary>Notices a changed flag and says so. Needs <see cref="Events"/>.</summary>
    ConfigurationChange,

    /// <summary>Resolves structured values.</summary>
    Object,

    /// <summary>Names the variant it resolved.</summary>
    Variants,

    /// <summary>Resolves a disabled flag to the caller's default, without an error.</summary>
    DisabledFlags,

    /// <summary>Resolves a flag differently when the evaluation context matches.</summary>
    Targeting,

    /// <summary>Reports the standard reasons, with their standard meanings.</summary>
    StandardReasons,

    /// <summary>Reports a type mismatch for a boolean or integer flag requested as a string.</summary>
    StringTyping,

    /// <summary>The same for float and structured flags. Needs <see cref="StringTyping"/>.</summary>
    FullyTypedValues,

    /// <summary>Converts between integer and float only where nothing is lost, and else reports a type mismatch.</summary>
    NumericCoercion,
}

/// <summary>The tags behind the capabilities, and the ones nobody can claim.</summary>
internal static class CapabilityTags
{
    internal static readonly IReadOnlyDictionary<Capability, string> Claimable = new Dictionary<Capability, string>
    {
        [Capability.Events] = "@events",
        [Capability.Lifecycle] = "@lifecycle",
        [Capability.Reinitialization] = "@reinitialization",
        [Capability.Stale] = "@stale",
        [Capability.UnavailableInit] = "@unavailable",
        [Capability.ConfigurationChange] = "@configuration-change",
        [Capability.Object] = "@object",
        [Capability.Variants] = "@variants",
        [Capability.DisabledFlags] = "@disabled-flags",
        [Capability.Targeting] = "@targeting",
        [Capability.StandardReasons] = "@standard-reasons",
        [Capability.StringTyping] = "@string-typing",
        [Capability.FullyTypedValues] = "@fully-typed-values",
        [Capability.NumericCoercion] = "@numeric-coercion",
    };

    /// <summary>Tags of scenarios that cannot be put to a .NET provider, and why.</summary>
    internal static readonly IReadOnlyDictionary<string, string> NotExpressible = new Dictionary<string, string>
    {
        ["@large-integers"] = "an integer has 32 bits in the .NET SDK",
    };

    /// <summary>Tags the specification reserves. No scenario may carry one.</summary>
    internal static readonly IReadOnlyCollection<string> Reserved = new[] { "@caching" };

    /// <summary>The MUST requirements that are tested only behind a capability.</summary>
    internal static readonly IReadOnlyDictionary<Capability, string> MustBehind = new Dictionary<Capability, string>
    {
        [Capability.Lifecycle] = "requirements 2.8.2 and 2.8.3, for a provider that defines initialize",
        [Capability.UnavailableInit] = "requirement 2.8.3, for a provider that defines initialize",
        [Capability.Object] = "conditional requirement 2.2.2.1",
    };

    /// <summary>The tag with the enum member to claim, for messages.</summary>
    internal static string Describe(string tag) =>
        Claimable.Where(c => c.Value == tag).Select(c => $"{tag} (Capability.{c.Key})").FirstOrDefault() ?? tag;
}
