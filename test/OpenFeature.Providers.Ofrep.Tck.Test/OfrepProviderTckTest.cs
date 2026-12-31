using System;
using System.IO;
using OpenFeature.Providers.Ofrep.Configuration;
using OpenFeature.Tck;
using Xunit;

namespace OpenFeature.Providers.Ofrep.Tck.Test;

/// <summary>Runs the provider conformance suite against the OFREP provider, with flagd's OFREP API as the backend.</summary>
public class OfrepProviderTckTest
{
    [Fact]
    public void Ofrep()
    {
        // The Compose file mounts this folder. If it is missing, Docker creates it, owned by root.
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "tck-backend", "flags"));
        var backend = new ComposeControl("tck-backend/docker-compose.yaml");
        ProviderTck.Run(new ProviderTckOptions("ofrep", backend, () => new OfrepProvider(new OfrepOptions($"http://{backend.Host}:{backend.Port(8016)}")))
        {
            StartupTimeout = TimeSpan.FromMinutes(3), // includes pulling the images
            Capabilities =
            [
                Capability.Variants,
                Capability.DisabledFlags, // flagd sends no value for a disabled flag, and the provider then returns the default
                Capability.Targeting,
            ],
            KnownDeviations =
            [
                KnownDeviation.ForBasicScenario("Requesting the wrong type returns the code default", "a value of the wrong type is reported as PARSE_ERROR, not as TYPE_MISMATCH"),
            ],
            // Not claimed, because of the same PARSE_ERROR: Object, StandardReasons, StringTyping, FullyTypedValues and
            // NumericCoercion. Each has a scenario that expects TYPE_MISMATCH; all their other scenarios pass.
            // Not claimed, because the provider is stateless and sends one request per evaluation:
            // - Lifecycle, UnavailableInit, Reinitialization: it has no initialization that could reach or miss the backend.
            // - Events, ConfigurationChange, Stale: it emits no events and holds no connection and no flags.
        });
    }
}
