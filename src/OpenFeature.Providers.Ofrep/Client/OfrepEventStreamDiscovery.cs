using OpenFeature.Providers.Ofrep.Models;

namespace OpenFeature.Providers.Ofrep.Client;

/// <summary>
/// The outcome of looking for event streams through a bulk evaluation request.
/// </summary>
internal sealed class OfrepEventStreamDiscovery
{
    private OfrepEventStreamDiscovery(OfrepEventStreamDiscoveryStatus status)
    {
        this.Status = status;
    }

    public OfrepEventStreamDiscoveryStatus Status { get; }

    /// <summary>
    /// The advertised event streams. Empty unless the request succeeded.
    /// </summary>
    public IReadOnlyList<OfrepEventStream> Streams { get; private set; } = [];

    /// <summary>
    /// The minimum time to wait before the next request, if the server asked for one.
    /// </summary>
    public TimeSpan? RetryAfter { get; private set; }

    public static OfrepEventStreamDiscovery Succeeded(IReadOnlyList<OfrepEventStream>? streams) =>
        new(OfrepEventStreamDiscoveryStatus.Succeeded) { Streams = streams ?? [] };

    public static OfrepEventStreamDiscovery Unavailable(TimeSpan? retryAfter = null) =>
        new(OfrepEventStreamDiscoveryStatus.Unavailable) { RetryAfter = retryAfter };

    public static OfrepEventStreamDiscovery ContextRejected() => new(OfrepEventStreamDiscoveryStatus.ContextRejected);

    public static OfrepEventStreamDiscovery Unsupported() => new(OfrepEventStreamDiscoveryStatus.Unsupported);
}

internal enum OfrepEventStreamDiscoveryStatus
{
    /// <summary>The server answered the bulk evaluation.</summary>
    Succeeded,

    /// <summary>A temporary failure. The same request can succeed later.</summary>
    Unavailable,

    /// <summary>The server rejected the request. Another evaluation context can succeed.</summary>
    ContextRejected,

    /// <summary>The server doesn't offer bulk evaluation to this client.</summary>
    Unsupported
}
