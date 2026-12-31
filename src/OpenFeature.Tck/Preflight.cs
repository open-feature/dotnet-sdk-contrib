using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenFeature.Tck;

/// <summary>
/// What has to hold before a run. If something does not, there is no result: the run would not ask the questions it
/// claims to ask.
/// </summary>
internal static class Preflight
{
    /// <summary>Checks that the scenarios are the ones this suite knows.</summary>
    internal static void CheckScenarios(IReadOnlyCollection<Scenario> scenarios)
    {
        foreach (var scenario in scenarios)
        {
            foreach (var tag in scenario.Tags)
            {
                Require(!CapabilityTags.Reserved.Contains(tag), $"{scenario.Id} carries {tag}, which is reserved.");
                Require(
                    CapabilityTags.NotExpressible.ContainsKey(tag) || CapabilityTags.Claimable.Values.Contains(tag),
                    $"{scenario.Id} carries {tag}, which this suite does not know.");
            }
        }

        foreach (var tag in CapabilityTags.Claimable.Values)
        {
            Require(scenarios.Any(s => s.Tags.Contains(tag)), $"No scenario carries {tag}.");
        }
    }

    /// <summary>Checks that the options fit together and that everything claimed can be tested.</summary>
    internal static void CheckOptions(ProviderTckOptions options, IReadOnlyCollection<Scenario> scenarios)
    {
        var claimed = options.Capabilities;
        foreach (var capability in claimed)
        {
            Require(CapabilityTags.Claimable.ContainsKey(capability), $"There is no capability {capability}.");
        }

        Require(
            !claimed.Contains(Capability.UnavailableInit) || options.CreateUnavailableProvider != null,
            "Capability.UnavailableInit is claimed, so CreateUnavailableProvider is needed.");
        Require(
            !claimed.Contains(Capability.Stale) || options.Control is IConnectionControl,
            "Capability.Stale is claimed, so the control has to implement IConnectionControl.");

        foreach (var capability in claimed)
        {
            CheckTestable(capability, new HashSet<string>(claimed.Select(c => CapabilityTags.Claimable[c])), scenarios);
        }

        foreach (var deviation in options.KnownDeviations)
        {
            Require(
                deviation.Capability is not { } named || CapabilityTags.Claimable.ContainsKey(named),
                $"The known deviation \"{deviation.Summary}\" names Capability.{deviation.Capability}, which does not exist.");
            Require(
                deviation.Capability is not { } capability || !claimed.Contains(capability),
                $"The known deviation \"{deviation.Summary}\" names Capability.{deviation.Capability}, which is claimed. A claimed capability has to pass.");
            Require(
                deviation.Scenario == null || scenarios.Any(s => s.IsBasic && s.Name == deviation.Scenario),
                $"The known deviation \"{deviation.Summary}\" names \"{deviation.Scenario}\", which is not a basic scenario.");
        }

        Require(
            options.OnlyScenario == null || scenarios.Any(s => s.Id.Contains(options.OnlyScenario)),
            $"No scenario contains \"{options.OnlyScenario}\".");
    }

    /// <summary>
    /// Refuses a claim no scenario would test. Claiming only <see cref="Capability.Events"/> is one: both its
    /// scenarios need another capability as well.
    /// </summary>
    private static void CheckTestable(Capability capability, ICollection<string> claimedTags, IEnumerable<Scenario> scenarios)
    {
        var missing = scenarios
            .Where(s => s.Tags.Contains(CapabilityTags.Claimable[capability]))
            .Select(s => s.Tags.Where(tag => !claimedTags.Contains(tag)).ToList())
            .OrderBy(tags => tags.Count)
            .ToList();
        var alternatives = missing
            .Where(tags => tags.Count == missing[0].Count)
            .Select(tags => string.Join(" and ", tags.Select(CapabilityTags.Describe)))
            .Distinct();
        Require(missing[0].Count == 0, $"Capability.{capability} is claimed, but no scenario can test it without {string.Join(", or ", alternatives)}.");
    }

    private static void Require(bool holds, string otherwise)
    {
        if (!holds)
        {
            throw new InvalidOperationException(otherwise);
        }
    }
}
