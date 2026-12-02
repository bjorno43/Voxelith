using System.Numerics;
using Voxelith.Graphics;

namespace Voxelith.World;

internal sealed class SectionStreamer(Terrain terrain, Action<SectionCoord, Vertex[]>? publish) : IDisposable
{
    public const int DefaultVerticalRadius = 3;
    public const int MaxVerticalRadius = 8;
    public const int MaxHorizontalRadius = 16;
    public const int JobLimit = 12;
    public const int PublishLimit = 12;
    private const int GenerationLimit = 6;
    private const int HysteresisCells = 2;

    private readonly HashSet<SectionCoord> missing = [];
    private readonly HashSet<SectionCoord> published = [];
    private readonly Dictionary<SectionCoord, DirtySection> dirty = [];
    private readonly Dictionary<SectionCoord, Task<SectionData>> generating = [];
    private readonly Dictionary<SectionCoord, MeshJob> meshing = [];
    private readonly PriorityQueue<SectionCoord, (long Distance, int Y, int Z, int X)> generationQueue = new();
    private readonly List<SectionCoord> completed = new(JobLimit);
    private Window window;
    private SectionCoord focus;
    private int? verticalCenter;
    private long revision;

    private readonly record struct DirtySection(long Revision, bool Edited);
    private readonly record struct MeshJob(long Revision, Task<Vertex[]> Result);

    private readonly record struct Window(ChunkRectangle Columns, int MinY, int MaxY)
    {
        public static Window Empty => new(default, 0, -1);
        public int Count => MinY > MaxY ? 0 :
            (Columns.MaxX - Columns.MinX + 1) * (Columns.MaxZ - Columns.MinZ + 1) * (MaxY - MinY + 1);
        public bool Contains(SectionCoord coord) => coord.Y >= MinY && coord.Y <= MaxY &&
            coord.X >= Columns.MinX && coord.X <= Columns.MaxX && coord.Z >= Columns.MinZ && coord.Z <= Columns.MaxZ;

        public void VisitOutside(Window other, Action<SectionCoord> visit)
        {
            for (int y = MinY; y <= MaxY; y++)
            {
                int layer = y;
                if (y < other.MinY || y > other.MaxY)
                    Columns.Visit((x, z) => visit(new(x, layer, z)));
                else
                    Columns.VisitOutside(other.Columns, (x, z) => visit(new(x, layer, z)));
            }
        }
    }

    public int HorizontalRadius { get; private set; } = TerrainStreamer.DefaultRadius;
    public int VerticalRadius { get; private set; } = DefaultVerticalRadius;
    public int TargetCount => verticalCenter.HasValue ? window.Count : 0;
    public SectionBox RefinementBox { get; private set; }
    public SectionBox ResidentBox => new(window.Columns, window.MinY, window.MaxY);
    public SectionCoord Focus => focus;
    public int PublishedCount => published.Count;
    public int GenerationJobs => generating.Count;
    public int MeshJobs => meshing.Count;
    public int InFlight => GenerationJobs + MeshJobs;
    public int DirtyCount => dirty.Count;
    public int ReadyUploads
    {
        get
        {
            int count = 0;
            foreach (var (coord, job) in meshing)
                if (job.Result.IsCompletedSuccessfully && dirty.TryGetValue(coord, out var entry) &&
                    entry.Revision == job.Revision)
                    count++;
            return count;
        }
    }
    public long Loaded { get; private set; }
    public long Evicted { get; private set; }
    public long MeshPublications { get; private set; }
    public long DiscardedMeshes { get; private set; }
    public LodDrawList DrawList { get; } = new([], []) { Sections = [] };
    public bool IsSettled => verticalCenter.HasValue && missing.Count == 0 && dirty.Count == 0 && InFlight == 0;
    public bool IsCurrent(SectionCoord coord) => published.Contains(coord) && !dirty.ContainsKey(coord);

    public void SetRadii(int horizontal, int vertical)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(horizontal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(horizontal, MaxHorizontalRadius);
        ArgumentOutOfRangeException.ThrowIfLessThan(vertical, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(vertical, MaxVerticalRadius);
        HorizontalRadius = horizontal;
        VerticalRadius = vertical;
    }

    public int Tick(Vector3 eye, ref FramePhases phases, int budget = PublishLimit)
    {
        var phase = phases.Start();
        MoveWindow(eye);
        phases.StreamWindow.End(phase);
        phase = phases.Start();
        CompleteGeneration();
        int uploads = CompleteMeshes(Math.Clamp(budget, 0, PublishLimit));
        phases.NearResults.End(phase);
        phase = phases.Start();
        Schedule();
        phases.NearSchedule.End(phase);
        return uploads;
    }

    public bool Edit(Cell cell, MaterialHandle material)
    {
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        int count = terrain.SetSection(cell, material, affected);
        foreach (var coord in affected[..count])
            Invalidate(coord, edited: true);
        return count != 0;
    }

    private void MoveWindow(Vector3 eye)
    {
        var camera = SectionCoord.FromCell(new((int)MathF.Floor(eye.X), (int)MathF.Floor(eye.Y), (int)MathF.Floor(eye.Z)));
        int y = camera.Y;
        if (verticalCenter is int old && eye.Y >= (long)old * Terrain.ChunkSize - HysteresisCells &&
            eye.Y < ((long)old + 1) * Terrain.ChunkSize + HysteresisCells)
            y = old;

        var nextFocus = camera with { Y = y };
        // Refinement follows the hysteretic camera even when no detail section is resident.
        var refinement = new SectionBox(ChunkRectangle.Around(camera.Column, HorizontalRadius),
            y - VerticalRadius, y + VerticalRadius);
        if (verticalCenter.HasValue && focus == nextFocus && RefinementBox == refinement)
            return;

        var next = new Window(refinement.Columns, Math.Max(terrain.Bounds.FirstSectionY, refinement.MinY),
            Math.Min(terrain.Bounds.LastSectionY, refinement.MaxY));
        var previous = verticalCenter.HasValue ? window : Window.Empty;
        verticalCenter = y;
        focus = nextFocus;
        RefinementBox = refinement;
        window = next;
        previous.VisitOutside(next, Evict);
        next.VisitOutside(previous, coord => missing.Add(coord));
        generationQueue.Clear();
        generationQueue.EnqueueRange(missing.Where(coord => !generating.ContainsKey(coord))
            .Select(coord => (coord, Priority(coord))));
    }

    private void Evict(SectionCoord coord)
    {
        missing.Remove(coord);
        if (!terrain.UnloadSection(coord))
            return;
        Evicted++;
        dirty.Remove(coord);
        published.Remove(coord);
        if (DrawList.Sections!.Remove(coord))
            publish!(coord, []);
        InvalidateNeighbors(coord);
    }

    private void CompleteGeneration()
    {
        foreach (var (coord, job) in generating)
            if (job.IsCompleted)
                completed.Add(coord);
        foreach (var coord in completed)
        {
            generating.Remove(coord, out var job);
            var data = job!.GetAwaiter().GetResult();
            if (!window.Contains(coord))
                continue;
            missing.Remove(coord);
            terrain.LoadSection(coord, data);
            Loaded++;
            Invalidate(coord);
            InvalidateNeighbors(coord);
        }
        completed.Clear();
    }

    private int CompleteMeshes(int budget)
    {
        int uploads = 0;
        foreach (var (coord, job) in meshing)
        {
            if (!job.Result.IsCompleted)
                continue;
            bool current = dirty.TryGetValue(coord, out var entry) && entry.Revision == job.Revision;
            if (current && uploads >= budget)
                continue;
            completed.Add(coord);
            var vertices = job.Result.GetAwaiter().GetResult();
            if (!current)
            {
                DiscardedMeshes++;
                continue;
            }
            dirty.Remove(coord);
            published.Add(coord);
            if (vertices.Length != 0)
                DrawList.Sections!.Add(coord);
            else
                DrawList.Sections!.Remove(coord);
            publish!(coord, vertices);
            uploads++;
            MeshPublications++;
        }
        foreach (var coord in completed)
            meshing.Remove(coord);
        completed.Clear();
        return uploads;
    }

    private void Schedule()
    {
        while (InFlight < JobLimit)
        {
            if (StartMesh(editedOnly: true))
                continue;
            if (GenerationJobs < GenerationLimit && generationQueue.TryDequeue(out var coord, out _))
            {
                generating.Add(coord, Task.Run(() => terrain.GenerateSection(coord)));
                continue;
            }
            if (!StartMesh(editedOnly: false))
                break;
        }
    }

    private bool StartMesh(bool editedOnly)
    {
        SectionCoord? selected = null;
        var best = (long.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue);
        foreach (var (coord, entry) in dirty)
        {
            if ((editedOnly && !entry.Edited) || meshing.ContainsKey(coord))
                continue;
            var priority = Priority(coord);
            if (priority.CompareTo(best) >= 0)
                continue;
            selected = coord;
            best = priority;
        }
        if (selected is not { } target)
            return false;
        var snapshot = terrain.SnapshotSection(target) with { HideUnknownFaces = true };
        var result = snapshot.Center.State == SectionState.Empty ? Task.FromResult(Array.Empty<Vertex>()) :
            Task.Run(() => Mesher.Build(snapshot));
        meshing.Add(target, new(dirty[target].Revision, result));
        return true;
    }

    private (long Distance, int Y, int Z, int X) Priority(SectionCoord coord)
    {
        long x = (long)coord.X - focus.X, y = (long)coord.Y - focus.Y, z = (long)coord.Z - focus.Z;
        return (x * x + y * y + z * z, coord.Y, coord.Z, coord.X);
    }

    private void InvalidateNeighbors(SectionCoord coord)
    {
        for (int side = 0; side < Mesher.DirectionCount; side++)
            Invalidate(coord.Offset(Mesher.FaceNormal(side)));
    }

    private void Invalidate(SectionCoord coord, bool edited = false)
    {
        if (publish == null || !terrain.IsResident(coord) || !window.Contains(coord))
            return;
        dirty.TryGetValue(coord, out var previous);
        dirty[coord] = new(++revision, edited || previous.Edited);
    }

    public void Dispose()
    {
        foreach (var job in generating.Values)
            job.GetAwaiter().GetResult();
        foreach (var job in meshing.Values)
            job.Result.GetAwaiter().GetResult();
    }
}
