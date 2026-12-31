using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenFeature.Tck;

internal static class TimeLimit
{
    /// <summary>The limit for a message, the same on every machine.</summary>
    internal static string Seconds(this TimeSpan limit) => limit.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s";

    /// <summary>
    /// Awaits a call into foreign code, or gives up on it. The call gets a thread of its own, because a provider may
    /// block before it returns its task.
    /// </summary>
    internal static async Task<T> Within<T>(this TimeSpan limit, string what, Func<Task<T>> call)
    {
        var running = Task.Run(call);
        using var cancel = new CancellationTokenSource();
        if (await Task.WhenAny(running, Task.Delay(limit, cancel.Token)).ConfigureAwait(false) != running)
        {
            throw new TimeoutException($"{what} did not finish within {limit.Seconds()}");
        }

        cancel.Cancel();
        return await running.ConfigureAwait(false);
    }

    internal static Task Within(this TimeSpan limit, string what, Func<Task> call) =>
        limit.Within(what, async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        });
}
