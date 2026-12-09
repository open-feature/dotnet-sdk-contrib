using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gherkin;
using Gherkin.CucumberMessages;
using Gherkin.CucumberMessages.Pickles;
using Io.Cucumber.Messages.Types;

namespace OpenFeature.Providers.Flagd.Api.Testkit;

/// <summary>
/// Compiles a Gherkin feature into scenarios: one per scenario, and one per example row of a scenario outline, with
/// the background steps prepended and the tags of the feature, scenario and examples inherited.
/// </summary>
internal static class FeatureCompiler
{
    internal static IEnumerable<TestkitScenario> Compile(string featureFile, string source, string flags)
    {
        var ids = new IncrementingIdGenerator();
        var ast = new Parser().Parse(new StringReader(source));
        var document = new AstMessagesConverter(ids).ConvertGherkinDocumentToEventArgs(ast, featureFile);
        var lines = LinesById(document);

        foreach (var pickle in new PickleCompiler(ids).Compile(document))
        {
            var line = lines[pickle.AstNodeIds.Last()];
            var steps = pickle.Steps.Select(step => new TestkitStep(step.Text, Table(step.Argument))).ToList();
            var tags = pickle.Tags.Select(tag => FlagdEvaluatorTestkit.NormalizeTag(tag.Name)).Distinct().ToList();
            yield return new TestkitScenario(featureFile, line, pickle.Name, tags, steps, flags);
        }
    }

    private static IReadOnlyList<IReadOnlyList<string>> Table(PickleStepArgument argument) =>
        argument?.DataTable?.Rows.Select(row => (IReadOnlyList<string>)row.Cells.Select(c => c.Value).ToList()).ToList();

    private static Dictionary<string, long> LinesById(GherkinDocument document)
    {
        var lines = new Dictionary<string, long>();
        foreach (var child in document.Feature.Children)
        {
            if (child.Scenario != null)
            {
                AddScenario(lines, child.Scenario);
            }

            if (child.Rule != null)
            {
                foreach (var scenario in child.Rule.Children.Where(c => c.Scenario != null).Select(c => c.Scenario))
                {
                    AddScenario(lines, scenario);
                }
            }
        }

        return lines;
    }

    private static void AddScenario(Dictionary<string, long> lines, Scenario scenario)
    {
        lines[scenario.Id] = scenario.Location.Line;
        foreach (var row in scenario.Examples.SelectMany(examples => examples.TableBody))
        {
            lines[row.Id] = row.Location.Line;
        }
    }
}
