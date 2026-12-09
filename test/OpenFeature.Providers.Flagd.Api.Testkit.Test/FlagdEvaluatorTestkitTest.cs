using System;
using System.Linq;
using NSubstitute;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Model;
using Xunit;

namespace OpenFeature.Providers.Flagd.Api.Testkit.Test;

public class FlagdEvaluatorTestkitTest
{
    [Fact]
    public void EmbedsTheEvaluatorFeaturesOfThePinnedTestbed()
    {
        Assert.Equal("4.0.0-beta.3", FlagdEvaluatorTestkit.TestbedVersion);
        Assert.Contains("evaluation.feature", FlagdEvaluatorTestkit.FeatureFiles);
        Assert.Contains("fractional.feature", FlagdEvaluatorTestkit.FeatureFiles);
        Assert.StartsWith("Feature:", FlagdEvaluatorTestkit.ReadFeature("evaluation.feature"));
    }

    [Fact]
    public void FlagsFor_UsesTheFeatureSpecificFlags_WhenTheTestbedHasThem()
    {
        Assert.Equal(FlagdEvaluatorTestkit.Flags, FlagdEvaluatorTestkit.FlagsFor("evaluation.feature"));
        Assert.NotEqual(FlagdEvaluatorTestkit.Flags, FlagdEvaluatorTestkit.FlagsFor("jsonlogic-operators.feature"));
        Assert.Contains("\"flags\"", FlagdEvaluatorTestkit.FlagsFor("jsonlogic-operators.feature"));
    }

    [Fact]
    public void ScenarioIds_AreUnique()
    {
        var ids = FlagdEvaluatorTestkit.AllScenarios.Select(s => s.Id).ToList();

        Assert.NotEmpty(ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void ScenarioOutlines_AreExpandedWithTheBackground()
    {
        var scenarios = FlagdEvaluatorTestkit.AllScenarios.Where(s => s.FeatureFile == "zero-values.feature").ToList();

        Assert.True(scenarios.Count > 1);
        Assert.All(scenarios, s => Assert.Equal("an evaluator", s.Steps[0].Text));
        Assert.DoesNotContain(scenarios.SelectMany(s => s.Steps), step => step.Text.Contains("<"));
    }

    [Fact]
    public void Scenarios_LeaveOutExcludedAndUnsupportedTags()
    {
        Assert.Contains(FlagdEvaluatorTestkit.AllScenarios, s => s.Tags.Contains("large-integers"));
        Assert.Contains(FlagdEvaluatorTestkit.AllScenarios, s => s.Tags.Contains("fractional-v1"));

        var scenarios = FlagdEvaluatorTestkit.Scenarios("@fractional-v1", "fractional-v2");

        Assert.DoesNotContain(scenarios, s => s.Tags.Contains("large-integers"));
        Assert.DoesNotContain(scenarios, s => s.Tags.Contains("fractional-v1"));
        Assert.DoesNotContain(scenarios, s => s.Tags.Contains("fractional-v2"));
        Assert.Equal(scenarios.Count, FlagdEvaluatorTestkit.ScenarioData("fractional-v1", "fractional-v2").Count());
    }

    [Fact]
    public void EveryStepHasADefinition()
    {
        var evaluator = Substitute.For<IFlagdEvaluator>();
        foreach (var scenario in FlagdEvaluatorTestkit.AllScenarios)
        {
            var exception = Record.Exception(() => scenario.Run(_ => evaluator));

            Assert.False(exception?.Message.Contains("undefined step") ?? false, exception?.Message);
        }
    }

    [Fact]
    public void Run_PassesTheScenarioFlagsToTheFactory()
    {
        var scenario = Scenario("errors.feature", "Flag not found");
        string received = null;

        scenario.Run(flags =>
        {
            received = flags;
            return NotFoundEvaluator();
        });

        Assert.Equal(scenario.Flags, received);
    }

    [Fact]
    public void Run_TreatsAThrownFeatureProviderExceptionAsAnError()
    {
        Scenario("errors.feature", "Flag not found").Run(_ => NotFoundEvaluator());
    }

    [Fact]
    public void Run_TreatsAReturnedErrorAsAnError()
    {
        var evaluator = Substitute.For<IFlagdEvaluator>();
        evaluator.ResolveString(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<EvaluationContext>())
            .Returns(c => new ResolutionDetails<string>(c.ArgAt<string>(0), c.ArgAt<string>(1), ErrorType.FlagNotFound,
                Reason.Error, errorMessage: "not found"));

        Scenario("errors.feature", "Flag not found").Run(_ => evaluator);
    }

    [Fact]
    public void Run_FailsWhenTheEvaluatorIsWrong()
    {
        var scenario = FlagdEvaluatorTestkit.AllScenarios.First(s => s.FeatureFile == "evaluation.feature");

        var exception = Assert.Throws<TestkitAssertionException>(() => scenario.Run(_ => NotFoundEvaluator()));
        Assert.Contains(scenario.Id, exception.Message);
    }

    [Fact]
    public void Run_FailsWhenTheFactoryReturnsNull()
    {
        var scenario = FlagdEvaluatorTestkit.AllScenarios.First();

        Assert.Throws<TestkitAssertionException>(() => scenario.Run(_ => null));
        Assert.Throws<ArgumentNullException>(() => scenario.Run(null));
    }

    [Fact]
    public void GetScenario_ThrowsForAnUnknownId()
    {
        Assert.Throws<ArgumentException>(() => FlagdEvaluatorTestkit.GetScenario("missing.feature:1 Missing"));
    }

    private static TestkitScenario Scenario(string featureFile, string name) =>
        FlagdEvaluatorTestkit.AllScenarios.Single(s => s.FeatureFile == featureFile && s.Name == name);

    private static IFlagdEvaluator NotFoundEvaluator()
    {
        var evaluator = Substitute.For<IFlagdEvaluator>();
        var notFound = new FlagNotFoundException("not found");
        evaluator.ResolveBoolean(default, default, default).ReturnsForAnyArgs(_ => throw notFound);
        evaluator.ResolveString(default, default, default).ReturnsForAnyArgs(_ => throw notFound);
        evaluator.ResolveInteger(default, default, default).ReturnsForAnyArgs(_ => throw notFound);
        evaluator.ResolveDouble(default, default, default).ReturnsForAnyArgs(_ => throw notFound);
        evaluator.ResolveStructure(default, default, default).ReturnsForAnyArgs(_ => throw notFound);
        return evaluator;
    }
}
