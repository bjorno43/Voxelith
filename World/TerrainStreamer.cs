using System.Numerics;
using Voxelith.Graphics;

namespace Voxelith.World;

internal sealed class TerrainStreamer(Terrain terrain, Action<ChunkCoord, Vertex[]> publish,
    Action<ChunkCoord>? onEdit = null, StreamingWorkTiming? generationTiming = null, StreamingWorkTiming? meshTiming = null,
    bool incremental = false, bool batched = false) : IDisposable
{
    public const int DefaultRadius = 3;
    public const int MaxRadius = LodStreamer.ViewDistance / Terrain.ChunkSize - 1;
    public const int JobLimit = 4;
    public const int UploadLimit = 3;
    private const int GenerationLimit = 2;
    private const int BatchedJobLimit = 12;
    private const int BatchedGenerationLimit = 6;

    private readonly List<GenerationJob> generation = [];
    private readonly List<MeshJob> meshing = [];
    private readonly Dictionary<ChunkCoord, DirtyChunk> dirty = [];
    private ChunkCoord[] requested = [];
    private HashSet<ChunkCoord> desired = [];
    private ChunkCoord? center;
    private int plannedRadius;
    private readonly HashSet<ChunkCoord> missing = [];
    private readonly PriorityQueue<ChunkCoord, (long Distance, int Z, int X)> generationQueue = new();
    private long revision;

    private readonly record struct GenerationJob(ChunkCoord Coord, Task<SectionData[]> Result);
    private readonly record struct MeshJob(ChunkCoord Coord, long Revision, Task<Vertex[]> Result);
    private readonly record struct DirtyChunk(long Revision, bool Edited);

    public int InFlight => generation.Count + meshing.Count;
    public int GenerationJobs => generation.Count;
    public int MeshJobs => meshing.Count;
    public int DirtyCount => dirty.Count;
    public int ReadyUploads
    {
        get
        {
            int count = 0;
            foreach (var job in meshing)
                if (job.Result.IsCompletedSuccessfully && dirty.TryGetValue(job.Coord, out var entry) &&
                    entry.Revision == job.Revision)
                    count++;
            return count;
        }
    }
    public int DetailRadius { get; private set; } = DefaultRadius;
    public int ResidentLimit => (2 * DetailRadius + 1) * (2 * DetailRadius + 1);
    public bool IsSettled => terrain.LoadedCount == ResidentLimit && InFlight == 0 && dirty.Count == 0;
    public long Loaded { get; private set; }

    public void SetDetailRadius(int radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(radius, MaxRadius);
        if (DetailRadius == radius)
            return;
        DetailRadius = radius;
    }

    public int Tick(Vector3 camera)
    {
        FramePhases phases = default;
        return Tick(camera, ref phases);
    }

    public int Tick(Vector3 camera, ref FramePhases phases, int budget = UploadLimit)
    {
        var phase = phases.Start();
        var current = ChunkCoord.FromCell(new Cell((int)MathF.Floor(camera.X), 0, (int)MathF.Floor(camera.Z)));
        if (center != current || plannedRadius != DetailRadius)
            MoveWindow(current, ref phases);
        phases.StreamWindow.End(phase);
        phase = phases.Start();
        PublishGeneratedChunks();
        int uploads = PublishMeshes(budget);
        phases.NearResults.End(phase);
        phase = phases.Start();
        StartJobs();
        phases.NearSchedule.End(phase);
        return uploads;
    }

    public bool Edit(Cell cell, MaterialHandle material)
    {
        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        int count = terrain.Set(cell, material, affected);
        foreach (var coord in affected[..count])
            Invalidate(coord, edited: true);
        if (count != 0)
            onEdit?.Invoke(affected[0]);
        return count != 0;
    }

    private void MoveWindow(ChunkCoord current, ref FramePhases phases)
    {
        if (incremental && center is { } old && ChunkRectangle.IsLocalMove(old, current) &&
            Math.Abs(plannedRadius - DetailRadius) <= 2)
        {
            var deltaPhase = phases.Start();
            var before = ChunkRectangle.Around(old, plannedRadius);
            var after = ChunkRectangle.Around(current, DetailRadius);
            before.VisitOutside(after, (x, z) =>
            {
                var coord = new ChunkCoord(x, z);
                desired.Remove(coord);
                missing.Remove(coord);
                Evict(coord);
            });
            after.VisitOutside(before, (x, z) =>
            {
                var coord = new ChunkCoord(x, z);
                desired.Add(coord);
                missing.Add(coord);
            });
            phases.WindowBuild.End(deltaPhase);
            center = current;
            plannedRadius = DetailRadius;
            ReprioritizeGeneration(current, ref phases);
            return;
        }

        center = current;
        plannedRadius = DetailRadius;
        var phase = phases.Start();
        var newWindow = new List<ChunkCoord>(ResidentLimit);
        for (int z = -DetailRadius; z <= DetailRadius; z++)
        for (int x = -DetailRadius; x <= DetailRadius; x++)
            newWindow.Add(current.Offset(x, z));
        var newDesired = newWindow.ToHashSet();
        phases.WindowBuild.End(phase);

        phase = phases.Start();
        foreach (var coord in incremental ? (IEnumerable<ChunkCoord>)desired : requested)
        {
            if (!newDesired.Contains(coord))
                Evict(coord);
        }
        phases.WindowEvict.End(phase);

        desired = newDesired;
        if (incremental)
        {
            missing.Clear();
            foreach (var coord in newWindow)
                if (!terrain.IsLoaded(coord))
                    missing.Add(coord);
            ReprioritizeGeneration(current, ref phases);
            return;
        }
        phase = phases.Start();
        requested = newWindow.OrderBy(coord =>
        {
            int x = coord.X - current.X;
            int z = coord.Z - current.Z;
            return x * x + z * z;
        }).ToArray();
        phases.WindowOrder.End(phase);
    }

    private void Evict(ChunkCoord coord)
    {
        if (!terrain.Unload(coord))
            return;
        dirty.Remove(coord);
        publish(coord, []);
        InvalidateNeighbors(coord);
    }

    private static (long Distance, int Z, int X) Priority(ChunkCoord coord, ChunkCoord focus)
    {
        long x = (long)coord.X - focus.X, z = (long)coord.Z - focus.Z;
        return (x * x + z * z, coord.Z, coord.X);
    }

    private void ReprioritizeGeneration(ChunkCoord current, ref FramePhases phases)
    {
        var phase = phases.Start();
        generationQueue.Clear();
        if (missing.Count != 0)
            generationQueue.EnqueueRange(missing.Where(coord => !IsGenerating(coord)).Select(coord => (coord, Priority(coord, current))));
        phases.WindowOrder.End(phase);
    }

    private void PublishGeneratedChunks()
    {
        for (int i = generation.Count - 1; i >= 0; i--)
        {
            var job = generation[i];
            if (!job.Result.IsCompleted)
                continue;

            generation.RemoveAt(i);
            var data = job.Result.GetAwaiter().GetResult();
            if (!desired.Contains(job.Coord))
                continue;

            terrain.Load(job.Coord, data);
            Loaded++;
            if (incremental)
                missing.Remove(job.Coord);
            Invalidate(job.Coord);
            InvalidateNeighbors(job.Coord);
        }
    }

    private int PublishMeshes(int budget)
    {
        int uploads = 0;
        for (int i = meshing.Count - 1; i >= 0; i--)
        {
            var job = meshing[i];
            if (!job.Result.IsCompleted)
                continue;

            bool current = dirty.TryGetValue(job.Coord, out var entry) && entry.Revision == job.Revision;
            if (current && uploads == budget)
                continue;

            meshing.RemoveAt(i);
            var vertices = job.Result.GetAwaiter().GetResult();
            if (!current)
                continue;

            dirty.Remove(job.Coord);
            publish(job.Coord, vertices);
            uploads++;
        }
        return uploads;
    }

    private void StartJobs()
    {
        while (InFlight < (batched ? BatchedJobLimit : JobLimit))
        {
            if (StartMesh(editedOnly: true))
                continue;
            if (generation.Count < (batched ? BatchedGenerationLimit : GenerationLimit) && StartGeneration())
                continue;
            if (!StartMesh(editedOnly: false))
                break;
        }
    }

    private bool StartGeneration()
    {
        if (incremental)
        {
            if (!generationQueue.TryDequeue(out var next, out _))
                return false;
            EnqueueGeneration(next);
            return true;
        }
        foreach (var coord in requested)
        {
            if (terrain.IsLoaded(coord) || IsGenerating(coord))
                continue;
            EnqueueGeneration(coord);
            return true;
        }
        return false;
    }

    private bool StartMesh(bool editedOnly)
    {
        if (dirty.Count == 0)
            return false;
        if (incremental)
        {
            ChunkCoord? selected = null;
            (long Distance, int Z, int X) best = (long.MaxValue, int.MaxValue, int.MaxValue);
            long needed = 0;
            foreach (var (coord, entry) in dirty)
            {
                if ((editedOnly && !entry.Edited) || IsMeshing(coord))
                    continue;
                var priority = Priority(coord, center!.Value);
                if (priority.CompareTo(best) >= 0)
                    continue;
                selected = coord;
                best = priority;
                needed = entry.Revision;
            }
            if (selected is not { } candidate)
                return false;
            EnqueueMesh(candidate, needed);
            return true;
        }
        foreach (var coord in requested)
        {
            if (!dirty.TryGetValue(coord, out var entry) || (editedOnly && !entry.Edited) ||
                IsMeshing(coord))
                continue;
            EnqueueMesh(coord, entry.Revision);
            return true;
        }
        return false;
    }

    internal bool Wants(ChunkCoord coord) => desired.Contains(coord);

    private bool IsGenerating(ChunkCoord coord)
    {
        foreach (var job in generation)
            if (job.Coord == coord)
                return true;
        return false;
    }

    private bool IsMeshing(ChunkCoord coord)
    {
        foreach (var job in meshing)
            if (job.Coord == coord)
                return true;
        return false;
    }

    private void EnqueueGeneration(ChunkCoord coord)
    {
        Func<SectionData[]> build = () => terrain.GenerateChunk(coord);
        generation.Add(new GenerationJob(coord, generationTiming == null ? Task.Run(build) : generationTiming.Queue(build)));
    }

    private void EnqueueMesh(ChunkCoord coord, long needed)
    {
        var snapshot = terrain.Snapshot(coord);
        int firstSectionY = terrain.Bounds.FirstSectionY;
        Func<Vertex[]> build = () => DetailColumnMesh.Build(snapshot, firstSectionY);
        meshing.Add(new MeshJob(coord, needed, meshTiming == null ? Task.Run(build) : meshTiming.Queue(build)));
    }

    private void InvalidateNeighbors(ChunkCoord coord)
    {
        Invalidate(coord.Offset(-1, 0));
        Invalidate(coord.Offset(1, 0));
        Invalidate(coord.Offset(0, -1));
        Invalidate(coord.Offset(0, 1));
    }

    private void Invalidate(ChunkCoord coord, bool edited = false)
    {
        if (terrain.IsLoaded(coord))
        {
            dirty.TryGetValue(coord, out var previous);
            dirty[coord] = new DirtyChunk(++revision, edited || previous.Edited);
        }
    }

    public void Dispose()
    {
        foreach (var job in generation)
            job.Result.GetAwaiter().GetResult();
        foreach (var job in meshing)
            job.Result.GetAwaiter().GetResult();
    }
}
