using System;
using System.IO;
using OpenFeature.Tck;
using Xunit;

namespace OpenFeature.Providers.Flagd.Tck.Test;

/// <summary>Runs the provider conformance suite against flagd, once per resolver.</summary>
public class FlagdProviderTckTest
{
    private static readonly string FlagsFolder = Path.Combine(AppContext.BaseDirectory, "tck-backend", "flags");

    [Fact]
    public void Rpc() => Run("flagd-rpc", ResolverType.RPC, 8013);

    [Fact]
    public void InProcess() => Run("flagd-in-process", ResolverType.IN_PROCESS, 8015);

    /// <summary>Reads the flag file of the backend, from a folder the container shares with this machine.</summary>
    [Fact]
    public void File()
    {
        var flagd = FlagdConfig.Builder()
            .WithResolverType(ResolverType.FILE)
            .WithOfflineFlagSourcePath(Path.Combine(FlagsFolder, "allFlags.json"))
            .WithOfflinePollIntervalMs(100); // the default of 5 s would only make the suite slow
        ProviderTck.Run(new ProviderTckOptions("flagd-file", Backend(), () => new FlagdProvider(flagd.Build()))
        {
            StartupTimeout = TimeSpan.FromMinutes(3), // includes pulling the images
            Capabilities =
            [
                Capability.Events,
                Capability.ConfigurationChange,
                Capability.Object,
                Capability.Variants,
                Capability.DisabledFlags,
                Capability.Targeting,
                Capability.StandardReasons,
                Capability.StringTyping,
                Capability.FullyTypedValues,
                Capability.NumericCoercion,
            ],
            // Not claimed:
            // - Lifecycle: everything passes but a second shutdown, which throws. Requirement 2.5.3 (SHOULD) asks for no effect.
            // - Stale and UnavailableInit: a file is no connection that could be lost or refused.
            // - Reinitialization: needs Lifecycle, and nothing works again after a shutdown, https://github.com/open-feature/flagd/issues/2048
        });
    }

    private static void Run(string name, ResolverType resolver, int port)
    {
        var backend = Backend();
        ProviderTck.Run(new ProviderTckOptions(name, backend, () => Flagd(resolver, backend.Host, backend.Port(port)))
        {
            CreateUnavailableProvider = () => Flagd(resolver, "localhost", 9999),
            StartupTimeout = TimeSpan.FromMinutes(3), // includes pulling the images
            Capabilities =
            [
                Capability.Lifecycle,
                Capability.UnavailableInit, // passes, but the provider also reports READY: https://github.com/open-feature/dotnet-sdk-contrib/issues/637
                Capability.Events,
                Capability.ConfigurationChange,
                Capability.Object,
                Capability.Variants,
                Capability.DisabledFlags,
                Capability.Targeting,
                Capability.StandardReasons,
                Capability.StringTyping,
                Capability.FullyTypedValues,
                Capability.NumericCoercion,
            ],
            // Not claimed, and the OpenFeature specification allows both:
            // - Stale: the provider goes straight to ERROR, https://github.com/open-feature/dotnet-sdk-contrib/issues/730
            // - Reinitialization: it does not reconnect after a shutdown, https://github.com/open-feature/flagd/issues/2048
        });
    }

    private static ComposeControl Backend()
    {
        // The Compose file mounts this folder. If it is missing, Docker creates it, owned by root.
        Directory.CreateDirectory(FlagsFolder);
        return new ComposeControl("tck-backend/docker-compose.yaml");
    }

    private static FlagdProvider Flagd(ResolverType resolver, string host, int port) =>
        new(FlagdConfig.Builder().WithHost(host).WithPort(port).WithResolverType(resolver).Build());
}
