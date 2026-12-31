using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using OpenFeature.Constant;
using OpenFeature.Model;
using Xunit;

namespace OpenFeature.Tck.Test;

public sealed class ConformanceReportTest : IDisposable
{
    private const string UnknownFlag = "An unknown flag key returns the code default";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"tck-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(this._directory))
        {
            Directory.Delete(this._directory, true);
        }
    }

    private string Report => Path.Combine(this._directory, "test.json");

    private string Results => Path.Combine(this._directory, "test.ndjson");

    [Fact]
    public void PassedRun()
    {
        var options = Suite.Options(null, null, Capability.Object, Capability.Events, Capability.Stale, Capability.Object);
        options.KnownDeviations = new[]
        {
            KnownDeviation.ForCapability(Capability.Variants, "names none", new Uri("https://example.com/1")),
            KnownDeviation.ForBasicScenario(UnknownFlag, "outdated"),
        };

        Assert.True(this.Run(options));

        var report = this.ReadReport();
        Assert.Equal("passed", (string?)report["conformance"]);
        Assert.Equal("""{"name":"controllable","language":"dotnet","configuration":"test"}""", report["provider"]!.ToJsonString());
        Assert.Equal("""{"backendType":"custom"}""", report["backend"]!.ToJsonString());
        Assert.Equal("""{"declared":["@events","@object","@stale"]}""", report["declaration"]!.ToJsonString());
        Assert.Equal("""[{"capability":"@variants","issue":"https://example.com/1","summary":"names none"}]""", report["knownDeviations"]!.ToJsonString());
        Assert.Equal("0.0.0-unreleased", (string?)report["tck"]!["version"]);
        Assert.Matches(@"^2\.\d+\.\d+$", (string?)report["sdk"]!["version"]);
        Assert.Equal("test.ndjson", (string?)report["results"]!["location"]);
        Assert.Equal($"sha256:{Assets.Sha256(File.ReadAllBytes(this.Results))}", (string?)report["results"]!["digest"]);
    }

    /// <summary>The result of each scenario in the stream, found the way a consumer finds it, is the one of the run.</summary>
    [Fact]
    public void FailedRunWithAResultForEveryScenario()
    {
        var options = Suite.Options(change: provider => provider.OnString = details =>
            details.ErrorType == ErrorType.FlagNotFound ? new ResolutionDetails<string>(details.FlagKey, details.Value, ErrorType.General) : details);
        options.KnownDeviations = new[] { KnownDeviation.ForBasicScenario(UnknownFlag, "reports a general error") };

        Assert.False(this.Run(options));

        var report = this.ReadReport();
        Assert.Equal("failed", (string?)report["conformance"]);
        Assert.Equal($$"""[{"scenario":"{{UnknownFlag}}","summary":"reports a general error"}]""", report["knownDeviations"]!.ToJsonString());

        var stream = File.ReadAllLines(this.Results).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        JsonNode[] All(string kind) => stream.Where(m => m.ContainsKey(kind)).Select(m => m[kind]!).ToArray();
        var pickles = All("pickle").ToDictionary(p => (string)p["id"]!);
        var cases = All("testCase").ToDictionary(c => (string)c["id"]!, c => pickles[(string)c["pickleId"]!]);
        var attempts = All("testCaseStarted").ToDictionary(s => (string)s["id"]!, s => cases[(string)s["testCaseId"]!]);
        var results = All("testStepFinished").Select(f => (Pickle: attempts[(string)f["testCaseStartedId"]!], Result: f["testStepResult"]!)).ToList();

        Assert.Equal(65, results.Select(r => (string)r.Pickle["id"]!).Distinct().Count());
        Assert.Equal(20, results.Count(r => (string?)r.Result["status"] == "PASSED"));
        var failed = Assert.Single(results, r => (string?)r.Result["status"] == "FAILED");
        Assert.Equal(UnknownFlag, (string?)failed.Pickle["name"]);
        Assert.Contains("the error code should be \"FLAG_NOT_FOUND\"", (string?)failed.Result["message"]);
        var skipped = results.Where(r => (string?)r.Result["status"] == "SKIPPED").ToList();
        Assert.Equal(44, skipped.Count);
        Assert.All(skipped, r => Assert.NotEmpty(r.Pickle["tags"]!.AsArray()));
        Assert.Contains(skipped, r => (string?)r.Result["message"] == "not claimed: @events @stale");
        Assert.Contains(skipped, r => ((string)r.Result["message"]!).StartsWith("not expressible in .NET: @large-integers", StringComparison.Ordinal));
        Assert.False((bool)Assert.Single(All("testRunFinished"))["success"]!);
        Assert.Equal(6, All("gherkinDocument").Length);
        Assert.All(All("source"), s => Assert.Equal(Assets.Read()[(string)s["uri"]!], (string?)s["data"]));
        Assert.Equal("text/x.cucumber.gherkin+plain", (string?)All("source")[0]["mediaType"]);
    }

    [Theory]
    [InlineData("one scenario")]
    [InlineData("backend never ready")]
    [InlineData("wrong claim")]
    [InlineData("not asked for")]
    public void NoReport(string why)
    {
        Directory.CreateDirectory(this._directory);
        File.WriteAllText(this.Report, "from an earlier run");
        File.WriteAllText(this.Results, "from an earlier run");
        var options = why switch
        {
            "backend never ready" => Suite.Options(change: p => p.OnInitialize = () => throw new InvalidOperationException("no backend")),
            "wrong claim" => Suite.Options(null, null, Capability.Events),
            _ => Suite.Options(),
        };
        options.OnlyScenario = why == "one scenario" ? "gherkin/" : null;

        if (why == "not asked for")
        {
            Assert.True(Suite.Run(options, null, " ").Passed);
            Assert.Equal(2, Directory.GetFiles(this._directory).Length);
            return;
        }

        Assert.False(this.Run(options));
        Assert.Empty(Directory.GetFiles(this._directory));
    }

    [Theory]
    [InlineData("report written")]
    [InlineData("conformance")]
    public void NoReportWhenTheOutputOfTheCallerThrows(string line)
    {
        Action<string> output = text =>
        {
            if (text.StartsWith($"tck [test]: {line}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("no active test");
            }
        };

        Assert.Throws<InvalidOperationException>(() => ProviderTck.RunWith(Assets.Read(), Suite.Options(), output, this._directory));
        Assert.Empty(Directory.GetFiles(this._directory));
    }

    [Fact]
    public void ReportThatCannotBeWrittenFailsTheRun()
    {
        // The directory is a file. The results of the earlier run cannot exist, so removing them does not fail first.
        File.WriteAllText(this._directory, string.Empty);
        try
        {
            var (passed, text) = Suite.Run(Suite.Options(), null, this._directory);

            Assert.False(passed);
            Assert.StartsWith("tck [test]: conformance FAILED", text);
            Assert.Contains("  writing the report failed: ", text);
        }
        finally
        {
            File.Delete(this._directory);
        }
    }

    [Theory]
    [InlineData("flagd/rpc", "flagd-rpc.json")]
    [InlineData("../../flagd", "flagd.json")]
    public void NameIsNotAPath(string name, string file)
    {
        var control = new InMemoryControl();

        ProviderTck.RunWith(Assets.Read(), new ProviderTckOptions(name, control, control.CreateProvider), _ => { }, this._directory);

        Assert.Contains(Path.Combine(this._directory, file), Directory.GetFiles(this._directory));
        Assert.Equal(2, Directory.GetFiles(this._directory).Length);
    }

    /// <summary>The commit in the report is the one of the submodule the files were built from.</summary>
    [Fact]
    public void RevisionIsTheOneOfTheSubmodule()
    {
        using var git = Process.Start(new ProcessStartInfo("git", "ls-files -s :/spec") { WorkingDirectory = AppContext.BaseDirectory, RedirectStandardOutput = true, UseShellExecute = false })!;

        Assert.StartsWith($"160000 {Assets.Revision} ", git.StandardOutput.ReadToEnd());
    }

    private bool Run(ProviderTckOptions options) => Suite.Run(options, null, this._directory).Passed;

    /// <summary>Reads the report and checks it against the schema of the specification.</summary>
    private JsonNode ReadReport()
    {
        using var reader = new StreamReader(typeof(ConformanceReportTest).Assembly.GetManifestResourceStream("conformance-report.schema.json")!);
        var schema = JsonSchema.FromText(reader.ReadToEnd());
        var report = JsonNode.Parse(File.ReadAllText(this.Report))!;
        Assert.True(schema.Evaluate(report).IsValid);
        Assert.False(schema.Evaluate(new JsonObject()).IsValid);
        return report;
    }
}
