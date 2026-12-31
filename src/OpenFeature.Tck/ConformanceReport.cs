using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cucumber.Messages;
using Io.Cucumber.Messages.Types;

namespace OpenFeature.Tck;

/// <summary>
/// The conformance report of Appendix F: <c>name.json</c>, which says what was tested and whether it passed, and
/// <c>name.ndjson</c>, the results as Cucumber Messages. It holds no path, address or environment value of its own.
/// </summary>
internal sealed class ConformanceReport
{
    internal const string DirectoryVariable = "TCK_REPORT_DIR";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new Description<SourceMediaType>(), new Description<StepKeywordType>(), new Description<PickleStepType>(), new Description<TestStepResultStatus>() },
    };

    private static readonly JsonSerializerOptions Indented = new(Json) { WriteIndented = true };

    private readonly string _report;
    private readonly string _results;

    /// <summary>Creates the report of a suite. Two suites that share a directory need different names.</summary>
    internal ConformanceReport(string directory, string suite)
    {
        // A suite name is not a path: "flagd/rpc" stays in the directory.
        var name = Regex.Replace(suite, "[^A-Za-z0-9._-]", "-").Trim('-', '.');
        this._report = Path.Combine(Path.GetFullPath(directory), $"{name}.json");
        this._results = Path.ChangeExtension(this._report, ".ndjson");
    }

    /// <summary>Removes the files of an earlier run, so that a run that writes no report leaves none.</summary>
    internal void Remove()
    {
        foreach (var file in new[] { this._report, this._results }.Where(File.Exists))
        {
            File.Delete(file);
        }
    }

    /// <summary>Writes both files, or neither.</summary>
    /// <returns>The path of the report.</returns>
    internal string Write(ProviderTckOptions options, IReadOnlyList<Scenario> scenarios, Verdict verdict)
    {
        try
        {
            var results = Results(scenarios, verdict.Passed);
            var report = JsonSerializer.Serialize(this.Envelope(options, scenarios, verdict, results), Indented);
            Directory.CreateDirectory(Path.GetDirectoryName(this._report)!);
            File.WriteAllBytes(this._results, results);
            File.WriteAllText(this._report, report);
            return this._report;
        }
        catch
        {
            this.Remove();
            throw;
        }
    }

    private object Envelope(ProviderTckOptions options, IReadOnlyList<Scenario> scenarios, Verdict verdict, byte[] results) => new
    {
        schemaVersion = "1",
        provider = new
        {
            name = scenarios.Select(s => s.ProviderName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? options.Name,
            language = "dotnet",
            configuration = options.Name,
        },
        sdk = new { name = "OpenFeature", version = VersionOf(typeof(Api)) },
        tck = new { implementation = "dotnet-sdk-contrib/src/OpenFeature.Tck", version = VersionOf(typeof(ProviderTck)), specRevision = Assets.Revision },
        backend = new
        {
            backendType = options.Control.BackendType switch { BackendType.Http => "http", BackendType.InProcess => "in-process", _ => "custom" },
        },
        declaration = new { declared = options.Capabilities.Distinct().Select(c => CapabilityTags.Claimable[c]).OrderBy(tag => tag, StringComparer.Ordinal) },
        conformance = verdict.Passed ? "passed" : "failed",
        results = new
        {
            format = "cucumber-messages",
            formatVersion = WithoutBuild(ProtocolVersion.Version),
            location = Path.GetFileName(this._results),
            digest = $"sha256:{Assets.Sha256(results)}",
        },
        // Left out when there are none: an empty list would claim that there are no defects.
        knownDeviations = verdict.StandingDeviations.Count == 0 ? null : verdict.StandingDeviations.Select(d => new
        {
            capability = d.Capability is { } capability ? CapabilityTags.Claimable[capability] : null,
            scenario = d.Scenario,
            issue = d.Issue?.AbsoluteUri,
            summary = d.Summary,
        }),
    };

    /// <summary>
    /// The feature files, and for each scenario a test case with one step that holds its result: the reason of a skip,
    /// or the step that failed.
    /// </summary>
    private static byte[] Results(IReadOnlyList<Scenario> scenarios, bool passed)
    {
        const string run = "run";
        var started = scenarios.Where(s => s.Started != null).Min(s => s.Started)!.Value;
        var stream = new MemoryStream();
        using (var writer = new MessageToNdjsonWriter(stream, (line, message) => line.Write(JsonSerializer.Serialize(message, Json))))
        {
            writer.Write(Message(new Meta(
                WithoutBuild(ProtocolVersion.Version),
                new Product("OpenFeature.Tck", VersionOf(typeof(ProviderTck))),
                new Product(".NET", Environment.Version.ToString()),
                new Product(RuntimeInformation.OSDescription, null),
                new Product(RuntimeInformation.ProcessArchitecture.ToString(), null),
                null)));
            foreach (var feature in scenarios.GroupBy(s => s.Document!))
            {
                writer.Write(Message(feature.First().Source!));
                writer.Write(Message(feature.Key));
                foreach (var scenario in feature)
                {
                    writer.Write(Message(scenario.Pickle!));
                }
            }

            writer.Write(Message(new TestRunStarted(Converters.ToTimestamp(started), run)));
            foreach (var scenario in scenarios)
            {
                var id = scenario.Pickle!.Id;
                writer.Write(Message(new TestCase($"case-{id}", id, new List<TestStep> { new(null, $"step-{id}", null, null, null) }, run)));
            }

            foreach (var scenario in scenarios)
            {
                var id = scenario.Pickle!.Id;
                var start = scenario.Started ?? started;
                var end = Converters.ToTimestamp(start + scenario.Took);
                var status = scenario.Status switch
                {
                    ScenarioStatus.Passed => TestStepResultStatus.PASSED,
                    ScenarioStatus.Skipped => TestStepResultStatus.SKIPPED,
                    _ => TestStepResultStatus.FAILED,
                };
                writer.Write(Message(new TestCaseStarted(0, $"attempt-{id}", $"case-{id}", null, Converters.ToTimestamp(start))));
                writer.Write(Message(new TestStepFinished($"attempt-{id}", $"step-{id}", new TestStepResult(Converters.ToDuration(scenario.Took), scenario.Reason, status, null), end)));
                writer.Write(Message(new TestCaseFinished($"attempt-{id}", end, false)));
            }

            writer.Write(Message(new TestRunFinished(null, passed, Converters.ToTimestamp(DateTime.UtcNow), null, run)));
        }

        return stream.ToArray();
    }

    /// <summary>Puts a message into its envelope. The constructor of the library takes all 21 kinds by position.</summary>
    private static Envelope Message(object message)
    {
        var constructor = typeof(Envelope).GetConstructors().Single();
        return (Envelope)constructor.Invoke(constructor.GetParameters().Select(p => p.ParameterType == message.GetType() ? message : null).ToArray());
    }

    private static string VersionOf(Type type) =>
        WithoutBuild(type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);

    private static string WithoutBuild(string version) => version.Split('+')[0];

    /// <summary>Writes an enum as Cucumber Messages spells it, which the library keeps in a description.</summary>
    private sealed class Description<T> : JsonConverter<T>
        where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(EnumText.Of(value));
    }
}
