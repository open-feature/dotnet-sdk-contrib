using System;

namespace OpenFeature.Tck;

/// <summary>
/// A defect the provider is known to have. It explains in the output why a capability is not claimed, or why a basic
/// scenario fails. It never changes a result: a run with a failing basic scenario still fails.
/// </summary>
/// <remarks>
/// Only for something the provider has to do and does not. Where the specification leaves the choice, leaving the
/// capability unclaimed says it all.
/// </remarks>
public sealed class KnownDeviation
{
    private KnownDeviation(Capability? capability, string? scenario, string summary, Uri? issue)
    {
        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new ArgumentException("A known deviation has to say what is wrong.", nameof(summary));
        }

        if (issue != null && (!issue.IsAbsoluteUri || issue.IsFile))
        {
            throw new ArgumentException("The issue has to be a complete address, and not the one of a file.", nameof(issue));
        }

        this.Capability = capability;
        this.Scenario = scenario;
        this.Summary = summary;
        this.Issue = issue;
    }

    /// <summary>The capability the defect keeps the provider from claiming.</summary>
    public Capability? Capability { get; }

    /// <summary>The name of the basic scenario that fails.</summary>
    public string? Scenario { get; }

    /// <summary>What is wrong.</summary>
    public string Summary { get; }

    /// <summary>Where it is tracked, if it is.</summary>
    public Uri? Issue { get; }

    /// <summary>Explains why a capability is not claimed.</summary>
    /// <param name="capability">The capability. It must not be claimed.</param>
    /// <param name="summary">What is wrong.</param>
    /// <param name="issue">Where it is tracked.</param>
    /// <returns>The deviation, for <see cref="ProviderTckOptions.KnownDeviations"/>.</returns>
    public static KnownDeviation ForCapability(Capability capability, string summary, Uri? issue = null) =>
        new(capability, null, summary, issue);

    /// <summary>Explains why a basic scenario fails. The run fails all the same.</summary>
    /// <param name="scenario">The name of the scenario, as in the feature file. For an outline it covers all rows.</param>
    /// <param name="summary">What is wrong.</param>
    /// <param name="issue">Where it is tracked.</param>
    /// <returns>The deviation, for <see cref="ProviderTckOptions.KnownDeviations"/>.</returns>
    public static KnownDeviation ForBasicScenario(string scenario, string summary, Uri? issue = null) =>
        new(null, scenario ?? throw new ArgumentNullException(nameof(scenario)), summary, issue);
}
