using System.Collections.Generic;
using System.Linq;
using OpenFeature.Providers.Flagd.Api;
using OpenFeature.Providers.Flagd.Api.Testkit;
using Xunit;

namespace OpenFeature.Providers.Flagd.Core.Test;

/// <summary>
/// Runs the flagd evaluator testkit, the flagd-testbed's evaluator features, against <see cref="FlagdCore"/>.
/// </summary>
public class FlagdCoreConformanceTest
{
    /// <summary>
    /// FlagdCore implements fractional v3 bucketing; the evaluator features only have v1 and v2 examples.
    /// </summary>
    private static readonly string[] ExcludedTags = { "fractional-v1", "fractional-v2" };

    /// <summary>
    /// Scenarios where FlagdCore differs from the flagd-testbed, by scenario id. They are left out of
    /// <see cref="Conforms"/>, and <see cref="StillDiverges"/> checks that they still fail, so that a fix in FlagdCore
    /// shows up as a failing test that asks for the entry to be removed.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> KnownDivergences = new Dictionary<string, string>
    {
        ["fractional.feature:171 Fractional operator with nested var that is not a valid variant name returns a general error"] =
            "a fractional bucket whose variant evaluates to \"\" resolves to the default variant instead of a GENERAL error",
        ["fractional.feature:245 Fractional operator with weights computed by arithmetic at the edges of a rollout window"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
        ["fractional.feature:246 Fractional operator with weights computed by arithmetic at the edges of a rollout window"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
        ["fractional.feature:247 Fractional operator with weights computed by arithmetic at the edges of a rollout window"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
        ["fractional.feature:248 Fractional operator with weights computed by arithmetic at the edges of a rollout window"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
        ["fractional.feature:279 Fractional operator clamps a computed negative weight to zero"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
        ["fractional.feature:290 Fractional operator with every computed weight negative falls back to default variant"] =
            "fractional weights computed by a JsonLogic expression are rejected with PARSE_ERROR",
    };

    public static IEnumerable<object[]> Scenarios() =>
        FlagdEvaluatorTestkit.ScenarioData(ExcludedTags).Where(row => !KnownDivergences.ContainsKey((string)row[0]));

    public static IEnumerable<object[]> Divergences() => KnownDivergences.Keys.Select(id => new object[] { id });

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Conforms(string scenario) => FlagdEvaluatorTestkit.GetScenario(scenario).Run(CreateCore);

    [Theory]
    [MemberData(nameof(Divergences))]
    public void StillDiverges(string scenario)
    {
        var testkitScenario = FlagdEvaluatorTestkit.GetScenario(scenario);

        Assert.Throws<TestkitAssertionException>(() => testkitScenario.Run(CreateCore));
    }

    private static IFlagdEvaluator CreateCore(string flags)
    {
        var core = new FlagdCore();
        core.SetConfigurations(flags);
        return core;
    }
}
