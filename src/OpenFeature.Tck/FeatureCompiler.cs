using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gherkin;
using Gherkin.CucumberMessages;
using Gherkin.CucumberMessages.Pickles;
using Io.Cucumber.Messages.Types;

namespace OpenFeature.Tck;

/// <summary>
/// Compiles the feature files into scenarios: one per scenario, and one per example row of a scenario outline, with
/// the background steps prepended and the tags of the feature, scenario and examples inherited.
/// </summary>
internal static class FeatureCompiler
{
    internal static IReadOnlyList<Scenario> Compile(IReadOnlyDictionary<string, string> files) =>
        files.Where(file => file.Key.StartsWith("gherkin/", StringComparison.Ordinal))
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .SelectMany(file => Compile(file.Key, file.Value))
            .ToList();

    private static IEnumerable<Scenario> Compile(string path, string source)
    {
        var ids = new IncrementingIdGenerator();
        using var reader = new StringReader(source);
        var document = new AstMessagesConverter(ids).ConvertGherkinDocumentToEventArgs(new Parser().Parse(reader), path);
        var lines = LinesById(document);

        foreach (var pickle in new PickleCompiler(ids).Compile(document))
        {
            var steps = pickle.Steps.Select(step => new Step(step.Text, Table(step.Argument))).ToList();
            var tags = pickle.Tags.Select(tag => tag.Name).Distinct().ToList();
            yield return new Scenario(path, lines[pickle.AstNodeIds.Last()], pickle.Name, tags, steps);
        }
    }

    private static IReadOnlyList<IReadOnlyList<string>>? Table(PickleStepArgument? argument) =>
        argument?.DataTable?.Rows.Select(row => (IReadOnlyList<string>)row.Cells.Select(cell => cell.Value).ToList()).ToList();

    private static Dictionary<string, long> LinesById(GherkinDocument document)
    {
        var scenarios = document.Feature.Children
            .SelectMany(child => child.Rule == null ? new[] { child.Scenario } : child.Rule.Children.Select(c => c.Scenario))
            .Where(scenario => scenario != null)
            .ToList();
        var rows = scenarios.SelectMany(scenario => scenario.Examples).SelectMany(examples => examples.TableBody);

        return scenarios.Select(scenario => (scenario.Id, scenario.Location.Line))
            .Concat(rows.Select(row => (row.Id, row.Location.Line)))
            .ToDictionary(node => node.Id, node => node.Line);
    }
}
