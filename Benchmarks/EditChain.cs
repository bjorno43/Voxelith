using System.Collections.Concurrent;
using System.Diagnostics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// One serial edit at a time in the route fixtures. Jobs capture the trace at enqueue.
internal sealed class EditChain(long start, SectionCoord section)
{
    private readonly ConcurrentQueue<Event> events = new();
    private static readonly List<object> completed = [];
    internal static volatile EditChain? Current;
    internal sealed record Event(string Phase, double Ms, SectionCoord? First, int? Level, string? Role);
    internal static IReadOnlyList<object> Completed => completed;
    internal static void Begin(long start, Cell cell)
    {
        if (SectionWorkStudy.Enabled) Current = new(start, SectionCoord.FromCell(cell));
    }

    internal void Mark(string phase, VolumeBrick? brick = null)
    {
        string? role = null;
        if (brick is { } b)
            role = b.Level != 0 ? "lod" : b.First == section ? "own" : "neighbor";
        events.Enqueue(new(phase, Stopwatch.GetElapsedTime(start).TotalMilliseconds, brick?.First, brick?.Level, role));
    }

    internal static void End()
    {
        var chain = Current;
        if (chain == null) return;
        chain.Mark("presented");
        Current = null;
        completed.Add(chain.events.OrderBy(e => e.Ms).ToArray());
    }
}
