using System.Diagnostics;
using System.Numerics;
using Voxelith.Graphics;

namespace Voxelith.World;

internal readonly record struct LodBuildMetrics(int Level, double Milliseconds, long AllocatedBytes, int Vertices);

internal sealed class LodStreamer(Terrain terrain, Action<LodTile, Vertex[]> publish,
    Action<LodBuildMetrics>? measure = null, StreamingWorkTiming? buildTiming = null,
    bool incremental = false, bool batched = false) : IDisposable
{
    public const int RootLevel = 6;
    public const int ViewDistance = 2048;
    public const int FarClip = 2304;
    public const int JobLimit = 2;
    public const int UploadLimit = 2;
    private const int BatchedJobLimit = 8;
    private const int BatchedUploadLimit = 6;
    private const int RadiusInChunks = ViewDistance / Terrain.ChunkSize;

    private readonly record struct BuildResult(Vertex[] Mesh, LodBuildMetrics Metrics);
    private readonly record struct Job(LodTile Tile, long Revision, Task<BuildResult> Result);
    private readonly List<Job> jobs = [];
    private readonly Dictionary<LodTile, long> ready = [];
    private readonly HashSet<ChunkCoord> detailed = [];
    private readonly List<LodTile> visibleTiles = [];
    private readonly HashSet<ChunkCoord> visibleChunks = [];
    private Dictionary<LodTile, long> wanted = [];
    private LodTile[] ordered = [];
    private LodTile[] roots = [];
    private ChunkCoord? center;
    private int detailRadius = TerrainStreamer.DefaultRadius;
    private long revision;
    private bool cutChanged;
    private readonly HashSet<LodTile> pending = [];
    private readonly PriorityQueue<LodTile, (int Level, int Distance, int RootZ, int RootX, int Path)> pendingQueue = new();
    private readonly HashSet<LodTile> dirtyCutRoots = [];
    private readonly Dictionary<LodTile, RootCut> rootCuts = [];

    private sealed class RootCut
    {
        public readonly HashSet<ChunkCoord> Chunks = [];
        public readonly List<LodTile> Tiles = [];
    }

    public IReadOnlyList<LodTile> VisibleTiles => visibleTiles;
    public IReadOnlySet<ChunkCoord> VisibleChunks => visibleChunks;
    public LodDrawList DrawList => new(visibleChunks, visibleTiles);
    public int TileCount => ready.Count;
    public IEnumerable<LodTile> ResidentTiles => ready.Keys;
    public int InFlight => jobs.Count;
    public int ReadyUploads
    {
        get
        {
            int count = 0;
            foreach (var job in jobs)
                if (job.Result.IsCompletedSuccessfully && wanted.GetValueOrDefault(job.Tile) == job.Revision)
                    count++;
            return count;
        }
    }
    public bool IsSettled => jobs.Count == 0 && ready.Count == wanted.Count && (incremental ? pending.Count == 0 :
        wanted.All(pair => ready.GetValueOrDefault(pair.Key) == pair.Value));

    public void FineChanged(ChunkCoord coord, bool available)
    {
        if (available ? detailed.Add(coord) : detailed.Remove(coord))
            MarkCut(LodTile.At(coord, RootLevel));
    }

    public void Invalidate(ChunkCoord coord)
    {
        for (int level = 0; level <= RootLevel; level++)
        {
            var home = LodTile.At(coord, level);
            const int halo = 1;
            for (int z = -halo; z <= halo; z++)
            for (int x = -halo; x <= halo; x++)
            {
                var tile = new LodTile(level, home.X + x, home.Z + z);
                if (tile.DistanceInChunks(coord) <= halo && wanted.ContainsKey(tile))
                {
                    wanted[tile] = ++revision;
                    if (incremental && pending.Add(tile) && !IsBuilding(tile))
                        pendingQueue.Enqueue(tile, Priority(tile, center!.Value));
                }
            }
        }
    }

    public int Tick(Vector3 camera, int remainingUploads, int detailRadius)
    {
        FramePhases phases = default;
        return Tick(camera, remainingUploads, detailRadius, ref phases);
    }

    public int Tick(Vector3 camera, int remainingUploads, int detailRadius, ref FramePhases phases, bool refreshCut = true)
    {
        var phase = phases.Start();
        var current = ChunkCoord.FromCell(new Cell((int)MathF.Floor(camera.X), 0, (int)MathF.Floor(camera.Z)));
        if (center != current || this.detailRadius != detailRadius)
        {
            int previousRadius = this.detailRadius;
            this.detailRadius = detailRadius;
            if (incremental && center is { } old && ChunkRectangle.IsLocalMove(old, current) &&
                Math.Abs(previousRadius - detailRadius) <= 2)
                PlanDelta(old, current, previousRadius, ref phases);
            else
                Plan(current, ref phases);
        }
        phases.LodPlan.End(phase);
        phase = phases.Start();
        int uploaded = PublishFinished(Math.Min(remainingUploads, batched ? BatchedUploadLimit : UploadLimit));
        phases.LodResults.End(phase);
        phase = phases.Start();
        StartJobs();
        phases.LodSchedule.End(phase);
        if (refreshCut)
            RefreshCut(ref phases);
        return uploaded;
    }

    public void RefreshCut(ref FramePhases phases)
    {
        if (!cutChanged)
            return;
        var phase = phases.Start();
        UpdateCut();
        phases.LodCut.End(phase);
    }

    private void Plan(ChunkCoord current, ref FramePhases phases)
    {
        center = current;
        var phase = phases.Start();
        var first = LodTile.At(current.Offset(-RadiusInChunks, -RadiusInChunks), RootLevel);
        var last = LodTile.At(current.Offset(RadiusInChunks, RadiusInChunks), RootLevel);
        var nextRoots = new List<LodTile>();
        var next = new Dictionary<LodTile, long>();
        for (int z = first.Z; z <= last.Z; z++)
        for (int x = first.X; x <= last.X; x++)
        {
            var root = new LodTile(RootLevel, x, z);
            nextRoots.Add(root);
            AddTree(root, current, next);
        }
        phases.LodBuildTree.End(phase);

        phase = phases.Start();
        int removed = 0;
        foreach (var tile in wanted.Keys)
        {
            if (!next.ContainsKey(tile))
            {
                removed++;
                if (ready.Remove(tile))
                    publish(tile, []);
            }
        }
        phases.LodPrune.End(phase);
        phases.LodRetained = wanted.Count - removed;
        phases.LodPlanned = next.Count;

        phase = phases.Start();
        roots = nextRoots.ToArray();
        wanted = next;
        if (incremental)
        {
            rootCuts.Clear();
            dirtyCutRoots.Clear();
            dirtyCutRoots.UnionWith(roots);
            visibleChunks.Clear();
            pending.Clear();
            foreach (var (tile, needed) in wanted)
                if (ready.GetValueOrDefault(tile) != needed)
                    pending.Add(tile);
            Reprioritize(current);
        }
        else
            ordered = next.Keys.OrderByDescending(tile => tile.Level).ThenBy(tile => tile.DistanceInChunks(current)).ToArray();
        phases.LodOrder.End(phase);
        cutChanged = true;
    }

    private void PlanDelta(ChunkCoord old, ChunkCoord current, int previousRadius, ref FramePhases phases)
    {
        var phase = phases.Start();
        int previousCount = wanted.Count;
        int removed = 0;
        center = current;
        var oldRoots = ChunkRectangle.Around(old, RadiusInChunks).Tiles(RootLevel);
        var newRoots = ChunkRectangle.Around(current, RadiusInChunks).Tiles(RootLevel);
        if (oldRoots != newRoots)
        {
            oldRoots.VisitOutside(newRoots, (x, z) =>
            {
                var root = new LodTile(RootLevel, x, z);
                removed += RemoveBranch(root);
                MarkCut(root);
            });
            newRoots.VisitOutside(oldRoots, (x, z) =>
            {
                var root = new LodTile(RootLevel, x, z);
                AddBranch(root, current);
                MarkCut(root);
            });
            var nextRoots = new List<LodTile>();
            newRoots.Visit((x, z) => nextRoots.Add(new LodTile(RootLevel, x, z)));
            roots = nextRoots.ToArray();
        }

        // A retained tile can change state only across its enter or exit boundary.
        // Process parents first so newly added branches use the new camera at every level.
        for (int level = RootLevel; level >= 1; level--)
        {
            var oldExit = ChunkRectangle.Around(old, SplitDistance(level, previousRadius, true)).Tiles(level);
            var newExit = ChunkRectangle.Around(current, SplitDistance(level, detailRadius, true)).Tiles(level);
            var oldEnter = ChunkRectangle.Around(old, SplitDistance(level, previousRadius, false)).Tiles(level);
            var newEnter = ChunkRectangle.Around(current, SplitDistance(level, detailRadius, false)).Tiles(level);
            oldExit.VisitOutside(newExit, (x, z) =>
            {
                var tile = new LodTile(level, x, z);
                if (!wanted.ContainsKey(tile.Child(0)))
                    return;
                for (int i = 0; i < 4; i++)
                    removed += RemoveBranch(tile.Child(i));
                MarkCut(tile);
            });
            newEnter.VisitOutside(oldEnter, (x, z) =>
            {
                var tile = new LodTile(level, x, z);
                if (!wanted.ContainsKey(tile) || wanted.ContainsKey(tile.Child(0)))
                    return;
                for (int i = 0; i < 4; i++)
                    AddBranch(tile.Child(i), current);
                MarkCut(tile);
            });
        }
        phases.LodBuildTree.End(phase);
        phases.LodPlanned = wanted.Count;
        phases.LodRetained = previousCount - removed;
        phase = phases.Start();
        Reprioritize(current);
        phases.LodOrder.End(phase);
    }

    private void AddBranch(LodTile tile, ChunkCoord current)
    {
        wanted.Add(tile, ++revision);
        pending.Add(tile);
        if (tile.Level > 0 && ShouldSplit(tile, current, false, detailRadius))
            for (int i = 0; i < 4; i++)
                AddBranch(tile.Child(i), current);
    }

    private int RemoveBranch(LodTile tile)
    {
        if (!wanted.Remove(tile))
            return 0;
        pending.Remove(tile);
        if (ready.Remove(tile))
            publish(tile, []);
        int count = 1;
        if (tile.Level > 0 && wanted.ContainsKey(tile.Child(0)))
            for (int i = 0; i < 4; i++)
                count += RemoveBranch(tile.Child(i));
        return count;
    }

    private void Reprioritize(ChunkCoord current)
    {
        pendingQueue.Clear();
        if (pending.Count > 0)
            pendingQueue.EnqueueRange(pending.Where(tile => !IsBuilding(tile)).Select(tile => (tile, Priority(tile, current))));
    }

    private static (int Level, int Distance, int RootZ, int RootX, int Path) Priority(LodTile tile, ChunkCoord current)
    {
        // Resolve equal distances in the same root and child order as the full plan.
        int depth = RootLevel - tile.Level;
        int path = 0;
        for (int bit = depth - 1; bit >= 0; bit--)
            path = (path << 2) | (((tile.Z >> bit) & 1) << 1) | ((tile.X >> bit) & 1);
        return (-tile.Level, tile.DistanceInChunks(current), tile.Z >> depth, tile.X >> depth, path);
    }

    private void AddTree(LodTile tile, ChunkCoord current, Dictionary<LodTile, long> next)
    {
        next.Add(tile, wanted.TryGetValue(tile, out long previous) ? previous : ++revision);
        if (tile.Level == 0 || !ShouldSplit(tile, current, wanted.ContainsKey(tile.Child(0)), detailRadius))
            return;
        for (int i = 0; i < 4; i++)
            AddTree(tile.Child(i), current, next);
    }

    internal static bool ShouldSplit(LodTile tile, ChunkCoord camera, bool wasSplit,
        int detailRadius = TerrainStreamer.DefaultRadius)
    {
        // Split down to LOD 1 across the first ring just outside the detail window.
        return tile.DistanceInChunks(camera) <= SplitDistance(tile.Level, detailRadius, wasSplit);
    }

    private static int SplitDistance(int level, int radius, bool wasSplit)
    {
        int span = 1 << level;
        int enter = Math.Max(level > 1 ? radius + 1 : radius, span);
        return enter + (wasSplit ? Math.Max(1, span / 4) : 0);
    }

    private int PublishFinished(int budget)
    {
        int count = 0;
        for (int i = jobs.Count - 1; i >= 0; i--)
        {
            var job = jobs[i];
            if (!job.Result.IsCompleted)
                continue;
            bool current = wanted.GetValueOrDefault(job.Tile) == job.Revision;
            if (current && count >= budget)
                continue;
            jobs.RemoveAt(i);
            var result = job.Result.GetAwaiter().GetResult();
            measure?.Invoke(result.Metrics);
            if (!current)
            {
                if (incremental && pending.Contains(job.Tile))
                    pendingQueue.Enqueue(job.Tile, Priority(job.Tile, center!.Value));
                continue;
            }
            ready[job.Tile] = job.Revision;
            if (incremental)
                pending.Remove(job.Tile);
            publish(job.Tile, result.Mesh);
            MarkCut(job.Tile);
            count++;
        }
        return count;
    }

    private void StartJobs()
    {
        int limit = batched ? BatchedJobLimit : JobLimit;
        if (jobs.Count >= limit)
            return;
        if (incremental)
        {
            while (jobs.Count < limit && pendingQueue.TryDequeue(out var next, out _))
                if (pending.Contains(next) && !IsBuilding(next))
                    EnqueueBuild(next, wanted[next]);
            return;
        }
        foreach (var tile in ordered)
        {
            long needed = wanted[tile];
            if (ready.GetValueOrDefault(tile) == needed || IsBuilding(tile))
                continue;
            EnqueueBuild(tile, needed);
            if (jobs.Count == limit)
                return;
        }
    }

    internal IReadOnlyDictionary<LodTile, long> PlannedTiles => wanted;

    private void MarkCut(LodTile tile)
    {
        cutChanged = true;
        if (incremental)
            dirtyCutRoots.Add(LodTile.At(tile.OriginChunk, RootLevel));
    }

    private bool IsBuilding(LodTile tile)
    {
        foreach (var job in jobs)
            if (job.Tile == tile)
                return true;
        return false;
    }

    private void EnqueueBuild(LodTile tile, long needed)
    {
        var edits = terrain.CopyLodEdits(tile);
        Func<BuildResult> build = () => Build(tile, edits);
        jobs.Add(new Job(tile, needed, buildTiming == null ? Task.Run(build) : buildTiming.Queue(build)));
    }

    private BuildResult Build(LodTile tile, ChunkEdits[] edits)
    {
        if (measure == null)
            return new BuildResult(LodMesher.Build(terrain, tile, edits), default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var mesh = LodMesher.Build(terrain, tile, edits);
        var metrics = new LodBuildMetrics(tile.Level, Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - before, mesh.Length);
        return new BuildResult(mesh, metrics);
    }

    private void UpdateCut()
    {
        visibleTiles.Clear();
        if (incremental)
        {
            foreach (var root in dirtyCutRoots)
            {
                if (rootCuts.TryGetValue(root, out var cut))
                {
                    visibleChunks.ExceptWith(cut.Chunks);
                    cut.Chunks.Clear();
                    cut.Tiles.Clear();
                }
                if (!wanted.ContainsKey(root))
                {
                    rootCuts.Remove(root);
                    continue;
                }
                if (cut == null)
                    rootCuts.Add(root, cut = new RootCut());
                SelectRoot(root, cut.Chunks, cut.Tiles);
                visibleChunks.UnionWith(cut.Chunks);
            }
            dirtyCutRoots.Clear();
            foreach (var root in roots)
                if (rootCuts.TryGetValue(root, out var cut))
                    visibleTiles.AddRange(cut.Tiles);
        }
        else
        {
            visibleChunks.Clear();
            foreach (var root in roots)
                SelectRoot(root, visibleChunks, visibleTiles);
        }
        cutChanged = false;
    }

    private void SelectRoot(LodTile root, HashSet<ChunkCoord> fine, List<LodTile> coarse)
    {
        if (ready.ContainsKey(root))
            Select(root, fine, coarse);
        else
            foreach (var coord in detailed)
                if (root.Contains(coord))
                    fine.Add(coord);
    }

    private void Select(LodTile tile, HashSet<ChunkCoord> fine, List<LodTile> coarse)
    {
        if (tile.Level == 0 && detailed.Contains(tile.OriginChunk))
        {
            fine.Add(tile.OriginChunk);
            return;
        }
        if (tile.Level > 0 && ChildrenReady(tile))
        {
            for (int i = 0; i < 4; i++)
                Select(tile.Child(i), fine, coarse);
            return;
        }
        coarse.Add(tile);
    }

    private bool ChildrenReady(LodTile tile)
    {
        for (int i = 0; i < 4; i++)
            if (!ready.ContainsKey(tile.Child(i)))
                return false;
        return true;
    }

    public void Dispose()
    {
        foreach (var job in jobs)
            job.Result.GetAwaiter().GetResult();
    }
}
