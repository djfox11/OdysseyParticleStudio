using System.Collections.Concurrent;
using System.Diagnostics;

namespace OdysseyParticleStudio.Rendering;

/// <summary>Queues work (mostly GL uploads) from background threads onto the render thread.</summary>
public static class MainThread
{
    private static readonly ConcurrentQueue<Action> Queue = new();

    public static void Post(Action action) => Queue.Enqueue(action);

    /// <summary>Runs queued work, stopping after a time budget so large batches spread over frames.</summary>
    public static void RunPending(TimeSpan budget)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < budget && Queue.TryDequeue(out var action))
            action();
    }
}
