using System.Collections.Generic;
using System.Linq;
using OpenFeature.Providers.Flagd.E2e.Common.Utils;
using Reqnroll;
using Xunit;

namespace OpenFeature.Providers.Flagd.E2e.ProcessTest;

[Binding]
public class BeforeHooks
{
    private State State { get; set; }

    public BeforeHooks(State state)
    {
        this.State = state;
    }

    [BeforeScenario(Order = 1)]
    public void BeforeScenario(ScenarioInfo scenarioInfo, FeatureInfo featureInfo)
    {
        this.State.ProviderResolverType = ResolverType.IN_PROCESS;

        var scenarioTags = scenarioInfo.Tags;
        var featureTags = featureInfo.Tags;
        var tags = new HashSet<string>(scenarioTags.Concat(featureTags));
        Skip.If(!tags.Contains("in-process"), "Skipping scenario because it does not have required tag.");
        Skip.If(tags.Contains("fractional-v1"), "Skipping legacy fractional bucketing test; v3 algorithm is implemented.");
        Skip.If(tags.Contains("fractional-v2"), "Skipping fractional v2 legacy fractional bucketing test; v3 algorithm is implemented.");
        Skip.If(tags.Contains("large-integers"), "Skipping integers beyond 32 bits; integer flags resolve to int.");
        Skip.If(tags.Contains("metadata-change"), "Skipping flag set metadata change events; change events don't compute each flag's effective metadata yet.");
    }
}
