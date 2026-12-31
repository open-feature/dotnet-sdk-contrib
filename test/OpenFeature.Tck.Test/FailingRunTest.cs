using System;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.Memory;
using Xunit;

namespace OpenFeature.Tck.Test;

/// <summary>Every way in which a run fails.</summary>
public class FailingRunTest
{
    private const string UnknownFlag = "An unknown flag key returns the code default";

    [Fact]
    public void FailingBasicScenario()
    {
        var text = Fails(Suite.Options(change: ReportGeneralErrorForUnknownFlag));

        Suite.AssertContains("  20 passed, 1 failed, 44 skipped, 0 did not run", text);
        Assert.Matches(
            @"  failed: gherkin/errors\.feature:\d+ An unknown flag key returns the code default: step ""the error-code should be ""FLAG_NOT_FOUND"""": " +
            @"the error code should be ""FLAG_NOT_FOUND"" \(String\), but is ""GENERAL"" \(String\)",
            text);
    }

    [Fact]
    public void ScenariosThatDidNotRunAfterThreeFailuresToGetReady()
    {
        var control = new ControllableControl();

        var text = Fails(Suite.Options(control, p => p.OnInitialize = () => throw new InvalidOperationException("no backend")));

        Assert.Equal(3, control.Prepared);
        Suite.AssertContains("  0 passed, 3 failed, 44 skipped, 18 did not run", text);
        Assert.Contains("the provider is not ready but Error: Provider initialization error: no backend", text);
        Assert.Contains("  did not run: gherkin/metadata.feature", text);
    }

    [Fact]
    public void BackendThatCannotBePrepared()
    {
        var control = new ControllableControl { OnPrepare = () => throw new InvalidOperationException("the control API is gone") };

        Suite.AssertContains("0 passed, 3 failed, 44 skipped, 18 did not run", Fails(Suite.Options(control)));
    }

    [Fact]
    public void FailureToGetReadyNowAndThenDoesNotStopTheRun()
    {
        var created = 0;

        var text = Fails(Suite.Options(change: p => p.OnInitialize = () => ++created % 3 == 0 ? Task.CompletedTask : throw new InvalidOperationException("flaky")));

        Suite.AssertContains("  7 passed, 14 failed, 44 skipped, 0 did not run", text);
    }

    [Theory]
    [InlineData("initialize", "initializing the provider did not finish within 0.5 s")]
    [InlineData("evaluate", "the evaluation did not finish within 0.5 s")]
    [InlineData("shutdown", "shutting the provider down after the scenario did not finish within 0.5 s")]
    public void ProviderThatHangs(string where, string expected)
    {
        Func<Task> hang = () => new TaskCompletionSource<bool>().Task;

        var options = Suite.Options(change: provider =>
        {
            switch (where)
            {
                case "initialize":
                    provider.OnInitialize = hang;
                    break;
                case "evaluate":
                    provider.OnEvaluate = hang;
                    break;
                default:
                    provider.OnShutdown = hang;
                    break;
            }
        });
        options.ReadyTimeout = Suite.Short;

        var text = Fails(options);

        Assert.Contains(expected, text);
    }

    [Fact]
    public void ProviderThatBlocksItsThread()
    {
        // Set at the end: a blocked thread is missing from the thread pool of the tests that follow.
        var end = new ManualResetEventSlim();
        var options = Suite.Options(change: provider => provider.OnInitialize = () =>
        {
            end.Wait();
            return Task.CompletedTask;
        });
        options.ReadyTimeout = Suite.Short;

        try
        {
            Assert.Contains("initializing the provider did not finish within 0.5 s", Fails(options));
        }
        finally
        {
            end.Set();
        }
    }

    [Fact]
    public void FactoryThatReturnsNothing()
    {
        var options = new ProviderTckOptions("test", new ControllableControl(), () => null!);

        Assert.Contains("the factory returned no provider", Fails(options));
    }

    [Fact]
    public void ProviderWithoutAName() => Assert.Contains("the name is empty", Fails(Suite.Options(change: p => p.Name = " ")));

    [Theory]
    [InlineData("value", "the value should be \"hi\" (String), but is \"wrong\" (String)")]
    [InlineData("variant", "the variant should be \"greeting\" (String), but is \"wrong\" (String)", Capability.Variants)]
    [InlineData("reason", "the reason should be \"STATIC\" (String), but is \"wrong\" (String)", Capability.StandardReasons)]
    [InlineData("change", "the value is still \"foo\" (String)", Capability.Events, Capability.ConfigurationChange)]
    public void WrongPartOfAnEvaluation(string part, string expected, params Capability[] capabilities)
    {
        var text = Fails(Suite.Options(
            null,
            provider => provider.OnString = details => new ResolutionDetails<string>(
                details.FlagKey,
                part == "value" && details.FlagKey == "string-flag" ? "wrong" : part == "change" && details.FlagKey == "changing-flag" ? "foo" : details.Value,
                details.ErrorType,
                part == "reason" ? "wrong" : details.Reason,
                part == "variant" ? "wrong" : details.Variant),
            capabilities));

        Assert.Contains(expected, text);
    }

    [Fact]
    public void WrongMemberOfAStructure()
    {
        var control = new ControllableControl();
        control.OnPrepare = () =>
        {
            var structure = Structure.Builder().Set("showImages", true).Set("title", "wrong").Set("imagesPerPage", 100).Build();
            control.Flags["object-flag"] = new Flag<Value>(new() { ["template"] = new Value(structure) }, "template");
            return Task.CompletedTask;
        };

        Assert.Contains("\"title\" should be \"Check out these pics!\" (String), but is \"wrong\" (String)", Fails(Suite.Options(control, null, Capability.Object)));
    }

    [Fact]
    public void MessageNamesTheErrorOfTheEvaluation()
    {
        var text = Fails(Suite.Options(change: provider => provider.OnEvaluate = () => throw new InvalidOperationException("cannot parse")));

        Assert.Contains("but is \"False\" (Boolean) (error: GENERAL: cannot parse)", text);
    }

    [Fact]
    public void ErrorMessageNextToAValue()
    {
        var text = Fails(Suite.Options(change: provider => provider.OnString = details =>
            new ResolutionDetails<string>(details.FlagKey, details.Value, details.ErrorType, details.Reason, details.Variant, "odd")));

        Assert.Contains("the error message should be \"\" (String), but is \"odd\" (String)", text);
    }

    [Fact]
    public void ClaimedCapabilityThatFails()
    {
        // Goes straight to an error, which the specification allows. Then @stale must not be claimed.
        var control = new ControllableControl { OnDisconnect = ProviderEventTypes.ProviderError };

        var options = Suite.Options(control, null, Capability.Events, Capability.Stale);
        options.EventTimeout = Suite.Short;

        var text = Fails(options);

        Suite.AssertContains("  21 passed, 1 failed", text);
        Assert.Contains("no stale event within 0.5 s", text);
    }

    [Fact]
    public void ChangeEventThatDoesNotNameTheFlag()
    {
        var control = new ControllableControl { ReportedChange = new() { "another-flag" } };

        Assert.Contains(
            "the event names [another-flag], not \"changing-flag\"",
            Fails(Suite.Options(control, null, Capability.Events, Capability.ConfigurationChange)));
    }

    [Fact]
    public void ShutdownThatThrows()
    {
        var text = Fails(Suite.Options(null, p => p.OnShutdown = () => throw new InvalidOperationException("already closed"), Capability.Lifecycle));

        Assert.Contains("step \"no exception should have been thrown\": the shutdown threw InvalidOperationException: already closed", text);
    }

    [Fact]
    public void KnownDeviationDoesNotChangeTheResult()
    {
        var options = Suite.Options(change: ReportGeneralErrorForUnknownFlag);
        options.KnownDeviations = new[]
        {
            KnownDeviation.ForBasicScenario(UnknownFlag, "reports a general error", new Uri("https://example.com/1")),
            KnownDeviation.ForCapability(Capability.Stale, "never recovers"),
        };

        var text = Fails(options);

        Assert.Contains($"  known deviation, \"{UnknownFlag}\": reports a general error (https://example.com/1)", text);
        Assert.Contains("  known deviation, @stale: never recovers (not tracked)", text);
        Assert.DoesNotContain("WARNING", text);
    }

    private static void ReportGeneralErrorForUnknownFlag(ControllableProvider provider) => provider.OnString = details =>
        details.ErrorType == ErrorType.FlagNotFound ? new ResolutionDetails<string>(details.FlagKey, details.Value, ErrorType.General) : details;

    private static string Fails(ProviderTckOptions options)
    {
        var (passed, text) = Suite.Run(options);
        Assert.False(passed);
        Assert.StartsWith("tck [test]: conformance FAILED, own tests none", text);
        return text;
    }
}
