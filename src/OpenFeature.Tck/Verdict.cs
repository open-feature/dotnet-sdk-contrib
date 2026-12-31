using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenFeature.Tck;

/// <summary>
/// What a run came to, by "When a run passes" in Appendix F: every scenario that the capabilities do not skip has to
/// run and pass.
/// </summary>
internal sealed class Verdict
{
    internal Verdict(ProviderTckOptions options, IReadOnlyList<Scenario> scenarios, string? teardownFailure)
    {
        var problems = scenarios
            .Where(s => s.Status is ScenarioStatus.Failed or ScenarioStatus.DidNotRun)
            .Select(s => $"{(s.Status == ScenarioStatus.Failed ? "failed" : "did not run")}: {s.Id}{(s.Reason == null ? string.Empty : $": {s.Reason}")}")
            .Concat(teardownFailure == null ? Array.Empty<string>() : new[] { teardownFailure })
            .ToList();
        this.Passed = problems.Count == 0 && options.OnlyScenario == null;

        var result = this.Passed ? "PASSED" : "FAILED";
        if (options.OnlyScenario != null)
        {
            result = "NO RESULT";
            problems = problems.Where(p => !p.StartsWith("did not run", StringComparison.Ordinal))
                .Concat(new[] { "OnlyScenario is set, so this is not a complete run" })
                .ToList();
        }

        var outdated = options.KnownDeviations
            .Where(d => d.Scenario != null && scenarios.Where(s => s.Name == d.Scenario).All(s => s.Status == ScenarioStatus.Passed))
            .ToList();
        var skipped = scenarios.Where(s => s.Status == ScenarioStatus.Skipped).ToList();

        var lines = new List<string>
        {
            $"tck [{options.Name}]: conformance {result}, own tests none",
            $"  {Count(ScenarioStatus.Passed)} passed, {Count(ScenarioStatus.Failed)} failed, {skipped.Count} skipped, {Count(ScenarioStatus.DidNotRun)} did not run",
            $"  backend control: {options.Control.BackendType}",
            $"  claimed: {List(CapabilityTags.Claimable.Where(c => options.Capabilities.Contains(c.Key)).Select(c => c.Value))}",
            $"  not claimed: {List(CapabilityTags.Claimable.Where(c => !options.Capabilities.Contains(c.Key)).Select(c => MarkMust(c.Key, c.Value)))}",
            $"  not expressible in .NET: {List(CapabilityTags.NotExpressible.Select(t => $"{t.Key} ({t.Value})"))}",
        };
        lines.AddRange(options.KnownDeviations.Except(outdated).Select(d => $"  known deviation, {Subject(d)}: {d.Summary} ({d.Issue?.ToString() ?? "not tracked"})"));
        lines.AddRange(outdated.Select(d => $"  WARNING: remove the known deviation for {Subject(d)} ({d.Summary}): the scenario passed"));
        lines.AddRange(skipped.Select(s => $"  skipped: {s.Id}: {s.Reason}"));
        lines.AddRange(problems.Select(p => $"  {p}"));
        this.Text = string.Join(Environment.NewLine, lines);

        int Count(ScenarioStatus status) => scenarios.Count(s => s.Status == status);
    }

    internal bool Passed { get; }

    internal string Text { get; }

    private static string List(IEnumerable<string> entries) => string.Join(", ", entries.DefaultIfEmpty("nothing"));

    private static string Subject(KnownDeviation deviation) =>
        deviation.Capability is { } capability ? CapabilityTags.Claimable[capability] : $"\"{deviation.Scenario}\"";

    /// <summary>Marks a capability behind which the specification has a MUST that this run therefore did not test.</summary>
    private static string MarkMust(Capability capability, string tag) =>
        CapabilityTags.MustBehind.TryGetValue(capability, out var must) ? $"{tag} (a MUST behind it: {must})" : tag;
}
