using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace OpenFeature.Tck.Test;

public class StepTest
{
    [Fact]
    public void EveryCanonicalStepHasExactlyOneDefinitionAndEveryDefinitionIsUsed()
    {
        var steps = FeatureCompiler.Compile(Assets.Read()).SelectMany(s => s.Steps).Select(s => s.Text).Distinct().ToList();

        Assert.All(steps, step => Assert.Single(ScenarioRun.Definitions, d => d.Key.IsMatch(step)));
        Assert.All(ScenarioRun.Definitions, d => Assert.Contains(steps, step => d.Key.IsMatch(step)));
    }

    [Theory]
    [InlineData("no exception should have been thrown", "the scenario did not call the provider")]
    [InlineData("the ready event handler should have been executed", "the scenario added no ready event handler")]
    [InlineData("the flag should be part of the event payload", "the scenario added no change event handler")]
    [InlineData("the resolved details value should have changed", "no value was remembered")]
    [InlineData("the error message should be empty", "the flag was not evaluated")]
    [InlineData("the shutdown should have completed within 100ms", "the provider was not shut down")]
    [InlineData("the flag was evaluated", "0 step definitions match")]
    public async Task StepWithNothingToCheckFails(string step, string expected) =>
        Assert.EndsWith(expected, await FailureOf("a stable provider", step));

    [Theory]
    [InlineData(0, "the client should be in stale state", "the client is still Ready")]
    [InlineData(200, "the shutdown should have completed within 100ms", " ms")]
    [InlineData(5000, "the shutdown should have completed within 100ms", "the shutdown did not finish within 0.5 s")]
    public async Task StepThatDoesNotHoldFails(int shutdownTakes, string step, string expected)
    {
        var options = Suite.Options(change: provider => provider.OnShutdown = () => Task.Delay(shutdownTakes));
        options.ReadyTimeout = Suite.Short;

        Assert.EndsWith(expected, await FailureOf(options, "a stable provider", step.Contains("shutdown") ? "the provider is shut down" : "a ready event handler", step));
    }

    [Fact]
    public async Task SecondEventIsNotTheFirstOneAgain()
    {
        var options = Suite.Options();
        options.EventTimeout = Suite.Short;

        Assert.EndsWith("no ready event within 0.5 s", await FailureOf(options, "a stable provider", "a ready event handler", "a ready event was fired", "a ready event was fired"));
    }

    [Fact]
    public async Task LimitInTheStepWinsOverTheOption() =>
        Assert.EndsWith("no error event within 0.1 s", await FailureOf("a stable provider", "a error event handler", "the error event handler should have been executed within 100ms"));

    [Fact]
    public void ScenariosAreNamedByFileAndLine()
    {
        var scenarios = FeatureCompiler.Compile(Assets.Read());

        Assert.Equal(65, scenarios.Count);
        Assert.Equal(21, scenarios.Count(s => s.IsBasic));
        Assert.Equal(65, scenarios.Select(s => s.Id).Distinct().Count());
    }

    private static Task<string> FailureOf(params string[] steps) => FailureOf(Suite.Options(), steps);

    private static async Task<string> FailureOf(ProviderTckOptions options, params string[] steps)
    {
        var run = new ScenarioRun(options);
        var scenario = new Scenario("test.feature", 1, "test", Array.Empty<string>(), steps.Select(s => new Step(s, null)).ToList());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run.RunAsync(scenario));
        return error.Message;
    }
}
