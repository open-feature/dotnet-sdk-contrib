using System;
using OpenFeature.Tck;
using Xunit;

namespace OpenFeature.Providers.Flagd.Tck.Test;

/// <summary>Runs the provider conformance suite against flagd, once per resolver.</summary>
public class FlagdProviderTckTest
{
    [Fact]
    public void Rpc() => Run("flagd-rpc", ResolverType.RPC, 8013);

    [Fact]
    public void InProcess() => Run("flagd-in-process", ResolverType.IN_PROCESS, 8015);

    private static void Run(string name, ResolverType resolver, int port)
    {
        var backend = new ComposeControl("tck-backend/docker-compose.yaml");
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

    private static FlagdProvider Flagd(ResolverType resolver, string host, int port) =>
        new(FlagdConfig.Builder().WithHost(host).WithPort(port).WithResolverType(resolver).Build());
}
