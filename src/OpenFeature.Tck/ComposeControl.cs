using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace OpenFeature.Tck;

/// <summary>
/// Starts the backend from a Docker Compose file and changes it over its control API. <see cref="ProviderTck.Run"/>
/// starts it once, before the first scenario, and removes it after the last one.
/// </summary>
public sealed class ComposeControl : HttpControl
{
    // Testcontainers runs Docker Compose in this image, so the machine needs no Compose of its own.
    private const string ComposeImage = "docker:29-cli";

    private readonly string _composeFile;
    private readonly string _service;
    private readonly Lazy<ComposeContainer> _stack;

    /// <summary>Creates the control. Nothing starts yet.</summary>
    /// <param name="composeFile">
    /// The Compose file. A relative path starts at the folder of the test assembly. Keep the file in a folder of its
    /// own, because the whole folder is copied into a container. It must not choose the host ports.
    /// </param>
    /// <param name="service">The service with the control API and the ports the provider uses.</param>
    /// <param name="controlPort">The port of the control API in the container.</param>
    /// <param name="configuration">The configuration of the backend that serves the canonical flag set.</param>
    public ComposeControl(string composeFile, string service = "backend", int controlPort = 8080, string configuration = "default")
        : this(composeFile, service, controlPort, configuration, new Address())
    {
    }

    private ComposeControl(string composeFile, string service, int controlPort, string configuration, Address address)
        : base(() => address.Resolve!(), configuration)
    {
        this._composeFile = Path.Combine(AppContext.BaseDirectory, composeFile);
        this._service = service;
        this._stack = new Lazy<ComposeContainer>(() => new ComposeBuilder(ComposeImage).WithComposeFile(this._composeFile).Build());
        address.Resolve = () => new Uri($"http://{this.Host}:{this.Port(controlPort)}");
    }

    /// <summary>The host the backend can be reached on. Known only while the suite runs, so use it in the factory.</summary>
    public string Host => this._stack.Value.GetServiceContainer(this._service).Hostname;

    /// <summary>The host port for a port of the backend. Known only while the suite runs, so use it in the factory.</summary>
    /// <param name="containerPort">The port in the container, as in the Compose file.</param>
    /// <returns>The port on <see cref="Host"/>.</returns>
    public int Port(int containerPort) => this._stack.Value.GetServiceContainer(this._service).GetMappedPublicPort(containerPort);

    internal async Task StartAsync(TimeSpan limit)
    {
        if (!File.Exists(this._composeFile))
        {
            throw new FileNotFoundException($"The Compose file {this._composeFile} does not exist. Is it copied to the output folder?");
        }

        using var cancel = new CancellationTokenSource(limit);
        try
        {
            await this._stack.Value.StartAsync(cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e)
        {
            throw new TimeoutException($"The backend did not start within {limit.Seconds()}. StartupTimeout gives it more time.", e);
        }
    }

    internal async Task StopAsync()
    {
        if (this._stack.IsValueCreated)
        {
            await this._stack.Value.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The base class needs the address before "this" exists.
    private sealed class Address
    {
        internal Func<Uri>? Resolve { get; set; }
    }
}
