using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace OpenFeature.Tck;

/// <summary>
/// Checks whether a provider conforms to the provider contract of the OpenFeature specification, as defined in its
/// Appendix F.
/// </summary>
public static class ProviderTck
{
    /// <summary>After this many scenarios in a row in which backend or provider did not get ready, the run stops.</summary>
    private const int MaxFailuresToGetReady = 3;

    /// <summary>
    /// The canonical flag set, as JSON in the format of flagd. A backend under test has to serve the same keys, types,
    /// variants and values, in whatever format it uses.
    /// </summary>
    public static string CanonicalFlags => Assets.Read()[Assets.FlagSet];

    /// <summary>
    /// Runs all scenarios and writes the result. Call it from one test method, and call it once per configuration of
    /// the provider. It returns only if the provider passed.
    /// </summary>
    /// <remarks>
    /// It is synchronous on purpose. A task that a test forgets to await would leave the test green whatever the run
    /// came to.
    /// </remarks>
    /// <param name="options">The provider, its backend and what it claims.</param>
    /// <param name="output">Where to write the lines of the output. The console by default.</param>
    /// <exception cref="ProviderTckException">The run failed or gave no result.</exception>
    public static void Run(ProviderTckOptions options, Action<string>? output = null) =>
        RunWith(Assets.Read(), options, output, Environment.GetEnvironmentVariable(ConformanceReport.DirectoryVariable));

    // On the thread pool, so that the synchronization context of a test framework cannot block the run.
    internal static void RunWith(IReadOnlyDictionary<string, string> assets, ProviderTckOptions options, Action<string>? output, string? reportDirectory = null) =>
        Task.Run(() => RunAsync(assets, options ?? throw new ArgumentNullException(nameof(options)), output ?? Console.WriteLine, reportDirectory)).GetAwaiter().GetResult();

    private static async Task RunAsync(IReadOnlyDictionary<string, string> assets, ProviderTckOptions options, Action<string> output, string? reportDirectory)
    {
        IReadOnlyList<Scenario> scenarios;
        var report = string.IsNullOrWhiteSpace(reportDirectory) ? null : new ConformanceReport(reportDirectory!, options.Name);
        string? teardownFailure = null;
        var stack = options.Control as ComposeControl;
        try
        {
            report?.Remove();
            var digest = Assets.Digest(assets);
            if (digest != Assets.ExpectedDigest)
            {
                throw new InvalidOperationException($"The files of the specification are not the ones this suite was written for. Their digest is {digest}.");
            }

            scenarios = FeatureCompiler.Compile(assets);
            Preflight.CheckScenarios(scenarios);
            Preflight.CheckOptions(options, scenarios);
            try
            {
                await StartBackendAsync(options).ConfigureAwait(false);
                await RunScenariosAsync(options, scenarios, output).ConfigureAwait(false);
            }
            finally
            {
                teardownFailure = await RemoveAsync(stack).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            var text = $"tck [{options.Name}]: conformance NO RESULT: {e.Message}";
            output(text);
            throw new ProviderTckException(text, e);
        }

        var verdict = new Verdict(options, scenarios, teardownFailure);
        string? written = null;
        if (report != null && verdict.IsReportable)
        {
            try
            {
                written = report.Write(options, scenarios, verdict);
            }
            catch (Exception e)
            {
                verdict = new Verdict(options, scenarios, $"writing the report failed: {e.Message}");
            }
        }

        try
        {
            if (written != null)
            {
                output($"tck [{options.Name}]: report written to {written}");
            }

            output(verdict.Text);
        }
        catch
        {
            // The caller's output threw, so the test fails, and no report may say otherwise.
            report?.Remove();
            throw;
        }

        if (!verdict.Passed)
        {
            throw new ProviderTckException(verdict.Text);
        }
    }

    private static async Task StartBackendAsync(ProviderTckOptions options)
    {
        var watch = Stopwatch.StartNew();
        if (options.Control is ComposeControl stack)
        {
            await stack.StartAsync(options.StartupTimeout).ConfigureAwait(false);
        }

        if (options.Control is HttpControl http)
        {
            await http.AwaitReadyAsync(options.StartupTimeout - watch.Elapsed).ConfigureAwait(false);
        }
    }

    private static async Task<string?> RemoveAsync(ComposeControl? stack)
    {
        try
        {
            await (stack?.StopAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            return null;
        }
        catch (Exception e)
        {
            return $"removing the backend failed: {e.Message}";
        }
    }

    private static async Task RunScenariosAsync(ProviderTckOptions options, IReadOnlyList<Scenario> scenarios, Action<string> output)
    {
        var claimed = new HashSet<string>(options.Capabilities.Select(c => CapabilityTags.Claimable[c]));
        var failuresToGetReady = 0;
        foreach (var scenario in scenarios)
        {
            // Only this may skip a scenario. Any other one that is left out did not run, and fails the run.
            scenario.Reason = WhySkipped(scenario, claimed);
            if (scenario.Reason != null)
            {
                scenario.Status = ScenarioStatus.Skipped;
                continue;
            }

            if (options.OnlyScenario != null && !scenario.Id.Contains(options.OnlyScenario))
            {
                continue;
            }

            if (failuresToGetReady == MaxFailuresToGetReady)
            {
                scenario.Reason = $"{MaxFailuresToGetReady} scenarios in a row failed to get ready";
                continue;
            }

            var becameReady = await RunScenarioAsync(options, scenario).ConfigureAwait(false);
            if (becameReady != null)
            {
                failuresToGetReady = becameReady == true ? 0 : failuresToGetReady + 1;
            }

            output($"tck [{options.Name}]: {(scenario.Status == ScenarioStatus.Passed ? "passed" : "FAILED")} {scenario.Id}");
        }
    }

    private static string? WhySkipped(Scenario scenario, ICollection<string> claimed)
    {
        var impossible = scenario.Tags.Where(CapabilityTags.NotExpressible.ContainsKey).Select(tag => $"{tag}: {CapabilityTags.NotExpressible[tag]}").ToList();
        if (impossible.Count > 0)
        {
            return $"not expressible in .NET: {string.Join(", ", impossible)}";
        }

        var missing = scenario.Tags.Where(tag => !claimed.Contains(tag)).ToList();
        return missing.Count > 0 ? $"not claimed: {string.Join(" ", missing)}" : null;
    }

    /// <returns>Whether backend and provider got ready, or null if the scenario did not get that far.</returns>
    private static async Task<bool?> RunScenarioAsync(ProviderTckOptions options, Scenario scenario)
    {
        var run = new ScenarioRun(options);
        scenario.Started = DateTime.UtcNow;
        var watch = Stopwatch.StartNew();
        var failures = new List<string>();
        foreach (var part in new Func<Task>[] { () => run.RunAsync(scenario), run.EndAsync })
        {
            try
            {
                await part().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // Whatever a provider throws is a failure of its scenario, and must not end the run.
                failures.Add(e.Message);
            }
        }

        scenario.Took = watch.Elapsed;
        scenario.ProviderName = run.ProviderName;
        scenario.Status = failures.Count == 0 ? ScenarioStatus.Passed : ScenarioStatus.Failed;
        scenario.Reason = failures.Count == 0 ? null : string.Join("; ", failures);
        return run.BecameReady;
    }
}
