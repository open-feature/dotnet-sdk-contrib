using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Providers.MultiProvider;
using OpenFeature.Providers.MultiProvider.Models;
using Xunit;

namespace OpenFeature.Tck.Test;

public class PassingRunTest
{
    /// <summary>
    /// What the in-memory provider supports. It has no initialization and no connection, so it cannot claim anything
    /// about them, and it does not convert numbers.
    /// </summary>
    private static readonly Capability[] InMemoryClaims =
    {
        Capability.Events, Capability.ConfigurationChange, Capability.Object, Capability.Variants, Capability.DisabledFlags,
        Capability.Targeting, Capability.StandardReasons, Capability.StringTyping, Capability.FullyTypedValues,
    };

    /// <summary>The in-memory provider of the SDK, tested as an adopter would.</summary>
    [Fact]
    public void InMemoryProviderConforms()
    {
        var control = new InMemoryControl();
        var lines = new List<string>();

        ProviderTck.Run(
            new ProviderTckOptions("in-memory", control, control.CreateProvider)
            {
                Capabilities = InMemoryClaims,
            },
            lines.Add);

        Assert.Equal(55, lines.Count);
        Assert.All(lines.Take(54), line => Assert.StartsWith("tck [in-memory]: passed gherkin/", line));
        Assert.StartsWith(
            string.Join(
                Environment.NewLine,
                "tck [in-memory]: conformance PASSED, own tests none",
                "  54 passed, 0 failed, 11 skipped, 0 did not run",
                "  backend control: InProcess",
                "  claimed: @events, @configuration-change, @object, @variants, @disabled-flags, @targeting, @standard-reasons, @string-typing, @fully-typed-values",
                "  not claimed: @lifecycle (a MUST behind it: requirements 2.8.2 and 2.8.3, for a provider that defines initialize), @reinitialization, @stale, " +
                "@unavailable (a MUST behind it: requirement 2.8.3, for a provider that defines initialize), @numeric-coercion",
                "  not expressible in .NET: @large-integers (an integer has 32 bits in the .NET SDK)",
                "  skipped: "),
            lines.Last());
        Assert.Contains("gherkin/events.feature", lines.Last());
        Assert.Contains("Losing the backend makes the provider stale, regaining it makes it ready again: not claimed: @stale", lines.Last());
        Assert.Contains("not expressible in .NET: @large-integers: an integer has 32 bits in the .NET SDK", lines.Last());
    }

    /// <summary>
    /// The multi-provider of the SDK around one in-memory provider. The child passes with the same claims on its own, so
    /// the wrapper has to lose nothing: no event, variant, reason or error code, and not the evaluation context.
    /// </summary>
    [Fact]
    public void MultiProviderWithOneChildConforms()
    {
        var control = new InMemoryControl();
        var options = new ProviderTckOptions("multi-provider", control, () => new MultiProvider(new[] { new ProviderEntry(control.CreateProvider()) }))
        {
            Capabilities = InMemoryClaims,
        };

        var (passed, text) = Suite.Run(options);

        Assert.True(passed, text);
        Suite.AssertContains("  54 passed, 0 failed, 11 skipped, 0 did not run", text);
    }

    [Fact]
    public void CanonicalFlagsArePublic() => Assert.Contains("\"targeting-key-flag\"", ProviderTck.CanonicalFlags);

    [Fact]
    public void NothingIsClaimedByDefaultAndTheBasicsRun()
    {
        var (passed, text) = Suite.Run(Suite.Options());

        Assert.True(passed, text);
        Suite.AssertContains("  21 passed, 0 failed, 44 skipped, 0 did not run", text);
        Assert.Contains("  claimed: nothing", text);
        Assert.Contains("@object (a MUST behind it: conditional requirement 2.2.2.1)", text);
        Assert.Contains("  backend control: Custom", text);
    }

    /// <summary>Covers the scenarios about lifecycle and connection, which the in-memory provider cannot.</summary>
    [Fact]
    public void ProviderWithALifecycleConforms()
    {
        var (passed, text) = Suite.Run(Suite.Options(capabilities: Suite.Supported));

        Assert.True(passed, text);
        Suite.AssertContains("  61 passed, 0 failed, 4 skipped, 0 did not run", text);
    }

    [Fact]
    public async Task FinishesUnderASynchronizationContextThatNeverRunsAnything()
    {
        var passed = false;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DeadContext());
            passed = Suite.Run(Suite.Options()).Passed;
        })
        { IsBackground = true };
        thread.Start();

        Assert.True(await Task.Run(() => thread.Join(TimeSpan.FromSeconds(30))), "the run hangs");
        Assert.True(passed);
    }

    private sealed class DeadContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }
}
