using System;
using System.Collections.Generic;
using System.Linq;
using Io.Cucumber.Messages.Types;

namespace OpenFeature.Tck;

internal enum ScenarioStatus
{
    DidNotRun,
    Skipped,
    Passed,
    Failed,
}

/// <summary>A step of a scenario and its data table, the header row included.</summary>
internal sealed class Step
{
    internal Step(string text, IReadOnlyList<IReadOnlyList<string>>? table)
    {
        this.Text = text;
        this.Table = table;
    }

    internal string Text { get; }

    internal IReadOnlyList<IReadOnlyList<string>>? Table { get; }
}

/// <summary>One scenario, or one row of a scenario outline, and what became of it.</summary>
internal sealed class Scenario
{
    internal Scenario(string file, long line, string name, IReadOnlyList<string> tags, IReadOnlyList<Step> steps)
    {
        this.Id = $"{file}:{line} {name}";
        this.Name = name;
        this.Tags = tags;
        this.Steps = steps;
    }

    /// <summary>File, line and name.</summary>
    internal string Id { get; }

    internal string Name { get; }

    internal IReadOnlyList<string> Tags { get; }

    internal IReadOnlyList<Step> Steps { get; }

    /// <summary>A basic scenario has no capability tag. It always runs.</summary>
    internal bool IsBasic => !this.Tags.Any();

    internal ScenarioStatus Status { get; set; } = ScenarioStatus.DidNotRun;

    /// <summary>Why it was skipped, or how it failed.</summary>
    internal string? Reason { get; set; }

    /// <summary>The feature file and the compiled scenario, for the report.</summary>
    internal Source? Source { get; set; }

    internal GherkinDocument? Document { get; set; }

    internal Pickle? Pickle { get; set; }

    /// <summary>When it started, if it ran.</summary>
    internal DateTime? Started { get; set; }

    internal TimeSpan Took { get; set; }

    /// <summary>The name of the provider, if the scenario asked for it.</summary>
    internal string? ProviderName { get; set; }
}
