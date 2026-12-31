using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace OpenFeature.Tck.Test;

/// <summary>Runs a suite for a test and keeps what it wrote.</summary>
internal static class Suite
{
    /// <summary>What <see cref="ControllableProvider"/> supports: all but numeric coercion.</summary>
    internal static readonly Capability[] Supported =
    {
        Capability.Events, Capability.Lifecycle, Capability.Reinitialization, Capability.Stale, Capability.UnavailableInit,
        Capability.ConfigurationChange, Capability.Object, Capability.Variants, Capability.DisabledFlags, Capability.Targeting,
        Capability.StandardReasons, Capability.StringTyping, Capability.FullyTypedValues,
    };

    internal static readonly TimeSpan Short = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// A suite that passes. Its time limits are generous, so that a busy machine does not decide a test. A test that
    /// waits for something that never comes shortens the one it runs into with <see cref="Short"/>.
    /// </summary>
    internal static ProviderTckOptions Options(ControllableControl? control = null, Action<ControllableProvider>? change = null, params Capability[] capabilities)
    {
        control ??= new ControllableControl();
        return new ProviderTckOptions("test", control, () => control.Create(change))
        {
            CreateUnavailableProvider = control.CreateUnavailable,
            Capabilities = capabilities,
            EventTimeout = TimeSpan.FromSeconds(10),
            ReadyTimeout = TimeSpan.FromSeconds(10),
        };
    }

    /// <summary>Checks the text of a result, and shows all of it when it is not the expected one.</summary>
    internal static void AssertContains(string expected, string text) => Assert.True(text.Contains(expected), $"\"{expected}\" is not in: {text}");

    /// <summary>Runs the suite.</summary>
    /// <returns>Whether it passed, and the text of the result.</returns>
    internal static (bool Passed, string Text) Run(ProviderTckOptions options, IReadOnlyDictionary<string, string>? assets = null, string? reportDirectory = null)
    {
        var lines = new List<string>();
        try
        {
            ProviderTck.RunWith(assets ?? Assets.Read(), options, lines.Add, reportDirectory);
            return (true, lines.Last());
        }
        catch (ProviderTckException e)
        {
            // The exception says the same as the output.
            return (false, e.Message == lines.Last() ? e.Message : throw new InvalidOperationException("output and exception differ", e));
        }
    }
}
