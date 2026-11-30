using System.Diagnostics;

namespace Voxelith.World;

// Only supplied by the loading study. Totals are worker time, so parallel jobs can overlap.
internal sealed class StreamingWorkTiming
{
    private long started, finished, queueTicks, workTicks;

    public Task<T> Queue<T>(Func<T> work)
    {
        long enqueued = Stopwatch.GetTimestamp();
        return Task.Run(() =>
        {
            long begin = Stopwatch.GetTimestamp();
            Interlocked.Add(ref queueTicks, begin - enqueued);
            Interlocked.Increment(ref started);
            T result = work();
            Interlocked.Add(ref workTicks, Stopwatch.GetTimestamp() - begin);
            Interlocked.Increment(ref finished);
            return result;
        });
    }

    public WorkTotals Read() => new(Interlocked.Read(ref started), Interlocked.Read(ref finished),
        Interlocked.Read(ref queueTicks) / (double)Stopwatch.Frequency,
        Interlocked.Read(ref workTicks) / (double)Stopwatch.Frequency);
}

internal readonly record struct WorkTotals(long Started, long Finished, double QueueSeconds, double WorkerSeconds)
{
    public WorkTotals Since(WorkTotals earlier) => new(Started - earlier.Started, Finished - earlier.Finished,
        QueueSeconds - earlier.QueueSeconds, WorkerSeconds - earlier.WorkerSeconds);
}
