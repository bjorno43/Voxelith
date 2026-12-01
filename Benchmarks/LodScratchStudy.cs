namespace Voxelith.Benchmarks;

// Logical simultaneous sampler payload, separate from cumulative managed allocations per job.
internal static class LodScratchStudy
{
    internal static bool Enabled;
    internal static long PeakBytes, PeakJobs;
    private static long liveBytes, jobs;
    internal readonly record struct Lease(long Bytes) : IDisposable
    {
        public void Dispose()
        {
            if (Bytes == 0) return;
            Interlocked.Add(ref liveBytes, -Bytes);
            Interlocked.Decrement(ref jobs);
        }
    }

    internal static Lease Track(int samples, bool wide, bool columnSurfaces)
    {
        if (!Enabled) return default;
        long bytes = (long)samples * ((wide ? sizeof(uint) : 1) + (columnSurfaces ? 2 : 0))
            + 4096 * sizeof(uint) + 64 * (sizeof(uint) + sizeof(int)) + 6 * sizeof(uint);
        Peak(ref PeakBytes, Interlocked.Add(ref liveBytes, bytes));
        Peak(ref PeakJobs, Interlocked.Increment(ref jobs));
        return new(bytes);
    }
    private static void Peak(ref long peak, long value)
    {
        long previous = Volatile.Read(ref peak);
        while (value > previous)
        {
            long observed = Interlocked.CompareExchange(ref peak, value, previous);
            if (observed == previous) return;
            previous = observed;
        }
    }
}
