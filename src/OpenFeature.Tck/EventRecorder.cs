using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Model;

namespace OpenFeature.Tck;

/// <summary>
/// Records the events of one kind. A step takes an event out, so the scenario that waits for a second ready event
/// cannot be satisfied by the first.
/// </summary>
internal sealed class EventRecorder
{
    private readonly ConcurrentQueue<ProviderEventPayload?> _events = new();
    private readonly SemaphoreSlim _available = new(0);

    internal void Record(ProviderEventPayload? payload)
    {
        this._events.Enqueue(payload);
        this._available.Release();
    }

    /// <summary>Takes the next event.</summary>
    /// <returns>Whether one came in time.</returns>
    internal async Task<bool> NextAsync(TimeSpan limit)
    {
        if (!await this._available.WaitAsync(limit).ConfigureAwait(false))
        {
            return false;
        }

        this._events.TryDequeue(out var payload);
        this.Last = payload;
        return true;
    }

    /// <summary>The event taken last.</summary>
    internal ProviderEventPayload? Last { get; private set; }
}
