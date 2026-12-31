using System;
using System.Linq;
using Xunit;

namespace OpenFeature.Tck.Test;

/// <summary>Every way in which a run gives no result, and the warning that changes none.</summary>
public class NoResultTest
{
    [Fact]
    public void AssetsOtherThanThePinnedOnes()
    {
        var assets = Assets.Read().ToDictionary(f => f.Key, f => f.Value);
        assets["gherkin/metadata.feature"] += "\n";

        Assert.Contains("The files of the specification are not the ones this suite was written for", GivesNoResult(Suite.Options(), assets));
    }

    [Fact]
    public void NoAssetsAtAll() => GivesNoResult(Suite.Options(), new System.Collections.Generic.Dictionary<string, string>());

    [Theory]
    [InlineData("@brand-new", "carries @brand-new, which this suite does not know.")]
    [InlineData("@caching", "carries @caching, which is reserved.")]
    public void TagNobodyCanClaim(string tag, string expected)
    {
        var assets = Assets.Read().ToDictionary(f => f.Key, f => f.Value);
        assets["gherkin/metadata.feature"] = $"{tag}\n{assets["gherkin/metadata.feature"].Substring(assets["gherkin/metadata.feature"].IndexOf("Feature:", StringComparison.Ordinal))}";

        var error = Assert.Throws<InvalidOperationException>(() => Preflight.CheckScenarios(FeatureCompiler.Compile(assets)));

        Assert.EndsWith(expected, error.Message);
    }

    [Fact]
    public void CapabilityWithoutAScenario()
    {
        var scenarios = FeatureCompiler.Compile(Assets.Read()).Where(s => !s.Tags.Contains("@stale")).ToList();

        var error = Assert.Throws<InvalidOperationException>(() => Preflight.CheckScenarios(scenarios));

        Assert.Equal("No scenario carries @stale.", error.Message);
    }

    [Theory]
    [InlineData(Capability.Events, "@stale (Capability.Stale), or @configuration-change (Capability.ConfigurationChange)")]
    [InlineData(Capability.Stale, "@events (Capability.Events)")]
    [InlineData(Capability.Reinitialization, "@lifecycle (Capability.Lifecycle)")]
    [InlineData(Capability.FullyTypedValues, "@string-typing (Capability.StringTyping)")]
    public void ClaimNothingCanTest(Capability capability, string add)
    {
        var text = GivesNoResult(Suite.Options(null, null, capability));

        Assert.Contains($"Capability.{capability} is claimed, but no scenario can test it without ", text);
        Assert.All(add.Split(new[] { ", or " }, StringSplitOptions.None), a => Assert.Contains(a, text));
    }

    [Fact]
    public void UnknownCapability() => Assert.Contains("There is no capability 99.", GivesNoResult(Suite.Options(null, null, (Capability)99)));

    [Fact]
    public void UnavailableWithoutAFactory()
    {
        var options = Suite.Options(null, null, Capability.Lifecycle, Capability.UnavailableInit);
        options.CreateUnavailableProvider = null;

        Assert.Contains("CreateUnavailableProvider is needed", GivesNoResult(options));
    }

    [Fact]
    public void StaleWithoutAConnectionToCut()
    {
        var control = new InMemoryControl();
        var options = new ProviderTckOptions("test", control, control.CreateProvider) { Capabilities = new[] { Capability.Events, Capability.Stale } };

        Assert.Contains("the control has to implement IConnectionControl", GivesNoResult(options));
    }

    [Fact]
    public void OneScenarioForDebugging()
    {
        var control = new ControllableControl();
        var options = Suite.Options(control);
        options.OnlyScenario = "A provider identifies itself by name";

        var text = GivesNoResult(options);

        Assert.Equal(1, control.Prepared);
        Suite.AssertContains("  1 passed, 0 failed, 44 skipped, 20 did not run", text);
        Assert.Contains("OnlyScenario is set", text);
    }

    [Fact]
    public void OnlyScenarioNeverPassesEvenIfItSelectsAll()
    {
        var options = Suite.Options();
        options.OnlyScenario = "gherkin/";

        Suite.AssertContains("  21 passed, 0 failed, 44 skipped, 0 did not run", GivesNoResult(options));
    }

    [Fact]
    public void OnlyScenarioThatDoesNotExist()
    {
        var options = Suite.Options();
        options.OnlyScenario = "nonsense";

        Assert.Contains("No scenario contains \"nonsense\".", GivesNoResult(options));
    }

    [Fact]
    public void BackendThatDoesNotStart()
    {
        var options = new ProviderTckOptions("test", new HttpControl(() => new Uri("http://localhost:1")), () => throw new InvalidOperationException())
        {
            StartupTimeout = TimeSpan.FromMilliseconds(300),
        };

        Assert.Contains("The control API at http://localhost:1/ is not ready", GivesNoResult(options));
    }

    [Fact]
    public void ComposeFileThatDoesNotExist()
    {
        var control = new ComposeControl("no/docker-compose.yaml");

        Assert.Contains("docker-compose.yaml does not exist", GivesNoResult(new ProviderTckOptions("test", control, () => throw new InvalidOperationException())));
    }

    [Theory]
    [InlineData("Resolve a structured value")]
    [InlineData("nonsense")]
    public void DeviationForAScenarioThatIsNotBasic(string scenario)
    {
        var options = Suite.Options();
        options.KnownDeviations = new[] { KnownDeviation.ForBasicScenario(scenario, "broken") };

        Assert.Contains($"names \"{scenario}\", which is not a basic scenario", GivesNoResult(options));
    }

    [Fact]
    public void DeviationForAClaimedCapability()
    {
        var options = Suite.Options(null, null, Capability.Object);
        options.KnownDeviations = new[] { KnownDeviation.ForCapability(Capability.Object, "broken") };

        Assert.Contains("names Capability.Object, which is claimed", GivesNoResult(options));
    }

    [Fact]
    public void DeviationForAnUnknownCapability()
    {
        var options = Suite.Options();
        options.KnownDeviations = new[] { KnownDeviation.ForCapability((Capability)99, "broken") };

        Assert.Contains("names Capability.99, which does not exist", GivesNoResult(options));
    }

    [Fact]
    public void DeviationHasToSayWhatIsWrong() =>
        Assert.Throws<ArgumentException>(() => KnownDeviation.ForCapability(Capability.Object, " "));

    [Theory]
    [InlineData("issues/1")]
    [InlineData("file:///home/me/issue.md")]
    public void DeviationNeedsACompleteAddress(string issue) =>
        Assert.Throws<ArgumentException>(() => KnownDeviation.ForCapability(Capability.Object, "broken", new Uri(issue, UriKind.RelativeOrAbsolute)));

    [Fact]
    public void OutdatedDeviationIsAWarning()
    {
        var options = Suite.Options();
        options.KnownDeviations = new[] { KnownDeviation.ForBasicScenario("Resolve values", "was broken") };

        var (passed, text) = Suite.Run(options);

        Assert.True(passed);
        Assert.Contains("  WARNING: remove the known deviation for \"Resolve values\" (was broken): the scenario passed", text);
        Assert.DoesNotContain("known deviation, ", text);
    }

    private static string GivesNoResult(ProviderTckOptions options, System.Collections.Generic.IReadOnlyDictionary<string, string>? assets = null)
    {
        var (passed, text) = Suite.Run(options, assets);
        Assert.False(passed);
        Assert.StartsWith("tck [test]: conformance NO RESULT", text);
        return text;
    }
}
