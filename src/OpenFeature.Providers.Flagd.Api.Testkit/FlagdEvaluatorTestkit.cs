using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace OpenFeature.Providers.Flagd.Api.Testkit;

/// <summary>
/// A conformance suite for <see cref="IFlagdEvaluator"/> implementations: the flagd-testbed evaluator Gherkin features,
/// run against an evaluator created by the caller.
/// </summary>
/// <remarks>
/// <para>
/// The features (<c>evaluator/gherkin</c>) and the flag configurations they are written against
/// (<c>evaluator/flags</c>) are taken from the flagd-testbed release in <see cref="TestbedVersion"/> and embedded in
/// this assembly, so a consumer needs no submodule. Every scenario is exposed as a <see cref="TestkitScenario"/>, which
/// runs the scenario's steps against a fresh evaluator. The testkit does not depend on a test framework; with xUnit:
/// </para>
/// <code>
/// public class MyEvaluatorConformanceTest
/// {
///     public static IEnumerable&lt;object[]&gt; Scenarios() =&gt; FlagdEvaluatorTestkit.ScenarioData();
///
///     [Theory]
///     [MemberData(nameof(Scenarios))]
///     public void Conforms(string scenario) =&gt;
///         FlagdEvaluatorTestkit.GetScenario(scenario).Run(flags =&gt;
///         {
///             var evaluator = new MyEvaluator();
///             evaluator.SetConfigurations(flags);
///             return evaluator;
///         });
/// }
/// </code>
/// <para>
/// This is the .NET counterpart of the Java <c>flagd-api-testkit</c> and the Go
/// <c>github.com/open-feature/flagd/api-testkit</c>.
/// </para>
/// <para>
/// Experimental: this API may change in future versions.
/// </para>
/// </remarks>
public static class FlagdEvaluatorTestkit
{
    /// <summary>
    /// The flag configuration of the features that have no flag configuration of their own.
    /// </summary>
    public const string DefaultFlagsFile = "testkit-flags.json";

    private const string FeaturePrefix = "features/";
    private const string FlagsPrefix = "flags/";
    private const string VersionResource = "testbed-version.txt";

    private static readonly Assembly ResourceAssembly = typeof(FlagdEvaluatorTestkit).Assembly;

    private static readonly Lazy<IReadOnlyList<TestkitScenario>> LazyScenarios =
        new Lazy<IReadOnlyList<TestkitScenario>>(LoadScenarios);

    /// <summary>
    /// Tags of scenarios that no <see cref="IFlagdEvaluator"/> can pass, because the interface cannot express them.
    /// <see cref="Scenarios"/> and <see cref="ScenarioData"/> always leave them out.
    /// </summary>
    /// <remarks>
    /// <c>@large-integers</c> resolves an integer beyond 32 bits, but
    /// <see cref="IFlagdEvaluator.ResolveInteger"/> returns an <see cref="int"/>.
    /// </remarks>
    public static IReadOnlyList<string> UnsupportedTags { get; } = new[] { "large-integers" };

    /// <summary>
    /// The flagd-testbed release the embedded features and flags are taken from.
    /// </summary>
    public static string TestbedVersion => ReadResource(VersionResource).Trim();

    /// <summary>
    /// The file names of the embedded features, for example <c>evaluation.feature</c>.
    /// </summary>
    public static IReadOnlyList<string> FeatureFiles => ResourceAssembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(FeaturePrefix, StringComparison.Ordinal))
        .Select(name => name.Substring(FeaturePrefix.Length))
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList();

    /// <summary>
    /// Every scenario of the embedded features, including those with <see cref="UnsupportedTags"/>.
    /// </summary>
    public static IReadOnlyList<TestkitScenario> AllScenarios => LazyScenarios.Value;

    /// <summary>
    /// Reads an embedded feature.
    /// </summary>
    /// <param name="featureFile">The file name of the feature, one of <see cref="FeatureFiles"/>.</param>
    /// <returns>The Gherkin source of the feature.</returns>
    public static string ReadFeature(string featureFile) => ReadResource(FeaturePrefix + featureFile);

    /// <summary>
    /// The default flag configuration, the flagd-testbed's <c>evaluator/flags/testkit-flags.json</c>.
    /// </summary>
    public static string Flags => ReadResource(FlagsPrefix + DefaultFlagsFile);

    /// <summary>
    /// Gets the flag configuration the scenarios of a feature are written against:
    /// <c>evaluator/flags/&lt;name&gt;-flags.json</c> for <c>&lt;name&gt;.feature</c> if the flagd-testbed has that
    /// file (as <c>jsonlogic-operators-flags.json</c> for <c>jsonlogic-operators.feature</c>), otherwise
    /// <see cref="DefaultFlagsFile"/>.
    /// </summary>
    /// <remarks>
    /// The flag configurations are not merged: a flag may exist in one and be expected to be missing in another.
    /// </remarks>
    /// <param name="featureFile">The file name of the feature, for example <c>evaluation.feature</c>.</param>
    /// <returns>The flag configuration JSON.</returns>
    public static string FlagsFor(string featureFile)
    {
        if (featureFile == null)
        {
            throw new ArgumentNullException(nameof(featureFile));
        }

        var name = Path.GetFileNameWithoutExtension(featureFile);
        var specific = FlagsPrefix + name + "-flags.json";
        return ResourceAssembly.GetManifestResourceNames().Contains(specific)
            ? ReadResource(specific)
            : Flags;
    }

    /// <summary>
    /// Gets the scenarios to run: all scenarios except those with any of the <paramref name="excludedTags"/> or of the
    /// <see cref="UnsupportedTags"/>.
    /// </summary>
    /// <param name="excludedTags">Tags of scenarios to leave out, with or without the leading <c>@</c>.</param>
    /// <returns>The scenarios.</returns>
    public static IReadOnlyList<TestkitScenario> Scenarios(params string[] excludedTags)
    {
        var excluded = new HashSet<string>(
            (excludedTags ?? Array.Empty<string>()).Concat(UnsupportedTags).Select(NormalizeTag),
            StringComparer.Ordinal);
        return AllScenarios.Where(s => !s.Tags.Any(excluded.Contains)).ToList();
    }

    /// <summary>
    /// Gets the <see cref="TestkitScenario.Id"/> of each of the <see cref="Scenarios"/>, one per row, as test data for
    /// data-driven tests (xUnit <c>MemberData</c>, NUnit <c>TestCaseSource</c>, MSTest <c>DynamicData</c>).
    /// </summary>
    /// <param name="excludedTags">Tags of scenarios to leave out, with or without the leading <c>@</c>.</param>
    /// <returns>One row with the scenario id per scenario.</returns>
    public static IEnumerable<object[]> ScenarioData(params string[] excludedTags) =>
        Scenarios(excludedTags).Select(s => new object[] { s.Id });

    /// <summary>
    /// Gets a scenario by its <see cref="TestkitScenario.Id"/>.
    /// </summary>
    /// <param name="id">The scenario id.</param>
    /// <returns>The scenario.</returns>
    /// <exception cref="ArgumentException">If there is no scenario with that id.</exception>
    public static TestkitScenario GetScenario(string id) =>
        AllScenarios.FirstOrDefault(s => s.Id == id)
        ?? throw new ArgumentException($"No testkit scenario with id '{id}'.", nameof(id));

    internal static string NormalizeTag(string tag) => tag.StartsWith("@", StringComparison.Ordinal) ? tag.Substring(1) : tag;

    private static IReadOnlyList<TestkitScenario> LoadScenarios() =>
        FeatureFiles.SelectMany(file => FeatureCompiler.Compile(file, ReadFeature(file), FlagsFor(file))).ToList();

    private static string ReadResource(string name)
    {
        using var stream = ResourceAssembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The testkit resource '{name}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
