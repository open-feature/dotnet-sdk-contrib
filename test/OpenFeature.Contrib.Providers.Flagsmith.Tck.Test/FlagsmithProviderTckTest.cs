using System;
using Flagsmith;
using OpenFeature.Tck;
using Xunit;

namespace OpenFeature.Contrib.Providers.Flagsmith.Tck.Test;

/// <summary>Runs the provider conformance suite against the Flagsmith testbed, once per evaluation mode.</summary>
public class FlagsmithProviderTckTest
{
    // Fixed by the testbed. It is a server-side key, which local evaluation needs.
    private const string EnvironmentKey = "ser.provider-tck-server-key";

    private const int ProxyPort = 8000;

    [Fact]
    public void Remote() => Run("flagsmith-remote", localEvaluation: false);

    [Fact]
    public void Local() => Run("flagsmith-local", localEvaluation: true);

    private static void Run(string name, bool localEvaluation)
    {
        var backend = new ComposeControl("tck-backend/docker-compose.yaml");
        ProviderTck.Run(new ProviderTckOptions(name, backend, () => Provider(localEvaluation, backend.Host, backend.Port(ProxyPort)))
        {
            StartupTimeout = TimeSpan.FromMinutes(3), // includes pulling the images
            // Claimed is what passes completely, the same in both modes.
            Capabilities =
            [
                Capability.Object,
                Capability.DisabledFlags,
                Capability.Targeting,
            ],
            // Not claimed:
            // - Lifecycle, UnavailableInit, Reinitialization: the provider has no initialization or shutdown of its own.
            // - Events, ConfigurationChange, Stale: it emits no events.
            // - Variants: it returns no variant.
            // - StandardReasons: it sets no reason, except DISABLED.
            // - StringTyping: a boolean, number or object read as a string is returned as its text.
            // - FullyTypedValues: Flagsmith stores floats and objects as strings.
            // - NumericCoercion: "10.0" is not read as an integer.
            KnownDeviations =
            [
                KnownDeviation.ForBasicScenario(
                    "An unknown flag key returns the code default",
                    "A missing flag gives GENERAL, not FLAG_NOT_FOUND.",
                    new Uri("https://github.com/Flagsmith/flagsmith-tck-testbed/issues/19")),
            ],
        });
    }

    private static FlagsmithProvider Provider(bool localEvaluation, string host, int port) =>
        new(
            // Not the default: a boolean flag is its value, as in the canonical flag set, and not its enabled state.
            new FlagsmithProviderConfiguration { UsingBooleanConfigValue = true },
            new FlagsmithConfiguration
            {
                // Always set: the client's default is Flagsmith's hosted API.
                ApiUri = new Uri($"http://{host}:{port}/api/v1/"),
                EnvironmentKey = EnvironmentKey,
                EnableLocalEvaluation = localEvaluation,
                EnableAnalytics = false,
            });
}
