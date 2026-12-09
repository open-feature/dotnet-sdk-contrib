using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenFeature.Providers.Flagd.Api.Testkit;

/// <summary>
/// One scenario of the testkit: a Gherkin scenario, or one example row of a scenario outline.
/// </summary>
public sealed class TestkitScenario
{
    internal TestkitScenario(string featureFile, long line, string name, IReadOnlyList<string> tags,
        IReadOnlyList<TestkitStep> steps, string flags)
    {
        FeatureFile = featureFile;
        Line = line;
        Name = name;
        Tags = tags;
        Steps = steps;
        Flags = flags;
        Id = string.Format(CultureInfo.InvariantCulture, "{0}:{1} {2}", featureFile, line, name);
    }

    /// <summary>
    /// A unique, stable id: the feature file, the line of the scenario (or of its example row) and the name, for
    /// example <c>evaluation.feature:13 Resolve basic values</c>.
    /// </summary>
    public string Id { get; }

    /// <summary>The file name of the feature, for example <c>evaluation.feature</c>.</summary>
    public string FeatureFile { get; }

    /// <summary>The line of the scenario, or of its example row for a scenario outline.</summary>
    public long Line { get; }

    /// <summary>The name of the scenario.</summary>
    public string Name { get; }

    /// <summary>The tags of the scenario, inherited from its feature and examples, without the leading <c>@</c>.</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>
    /// The flag configuration JSON the scenario is written against, see <see cref="FlagdEvaluatorTestkit.FlagsFor"/>.
    /// It is passed to the evaluator factory.
    /// </summary>
    public string Flags { get; }

    internal IReadOnlyList<TestkitStep> Steps { get; }

    /// <summary>
    /// Runs the scenario.
    /// </summary>
    /// <param name="evaluatorFactory">
    /// Creates the evaluator under test, loaded with the given flag configuration JSON (<see cref="Flags"/>), for
    /// example by calling <see cref="IFlagdEvaluator.SetConfigurations"/>. It is called once per scenario.
    /// </param>
    /// <exception cref="TestkitAssertionException">If a step fails.</exception>
    public void Run(Func<string, IFlagdEvaluator> evaluatorFactory)
    {
        if (evaluatorFactory == null)
        {
            throw new ArgumentNullException(nameof(evaluatorFactory));
        }

        new ScenarioRunner(this, evaluatorFactory).Run();
    }

    /// <inheritdoc />
    public override string ToString() => Id;
}

/// <summary>
/// A step of a scenario, with its data table, if any.
/// </summary>
internal sealed class TestkitStep
{
    internal TestkitStep(string text, IReadOnlyList<IReadOnlyList<string>> table)
    {
        Text = text;
        Table = table;
    }

    internal string Text { get; }

    internal IReadOnlyList<IReadOnlyList<string>> Table { get; }
}

/// <summary>
/// Thrown when a step of a <see cref="TestkitScenario"/> fails.
/// </summary>
public sealed class TestkitAssertionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    public TestkitAssertionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public TestkitAssertionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
