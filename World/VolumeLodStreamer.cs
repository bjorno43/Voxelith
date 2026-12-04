using System.Collections.Immutable;
using Voxelith.Graphics;

namespace Voxelith.World;

internal sealed partial class VolumeLodStreamer(Terrain terrain, Action<VolumeMesh, Vertex[]> publish,
    VolumeLodSettings? settings = null, Action<VolumeMesh, VoxelGpuVertex[]>? publishAo = null) : IDisposable
{
    public const int JobLimit = 8;
    public const long MeshBytesLimit = 64 * 1024 * 1024;
    public const long ArenaBytesLimit = 256 * 1024 * 1024;
    private const int MeshScanBudget = 32;
    private const int VertexBytes = 16;
    private const int PublishBudget = 12;
    private const int CoverageGuardSections = 6;

    private Dictionary<VolumeBrick, VolumeGrid> grids = [];
    private readonly List<GridJob> generation = [];
    private readonly List<MeshJob> meshing = [];
    private readonly HashSet<SectionCoord> editedSections = [];
    private IReadOnlyDictionary<VolumeBrick, Entry> active = new Dictionary<VolumeBrick, Entry>();
    private VolumeCut? activeCut;
    private Request? activeRequest;
    private Request? rejectedDetail;
    private long activeRevision = -1;
    private long observedRevision = terrain.EditRevision;
    private bool activeCoarse;
    private Stage? stage;
    private long nextStage, nextMesh;
    private long activeMeshBytes;
    private readonly AoSources? aoSources = settings?.Ao is { } config ? new(terrain, config) : null;
    private readonly HashSet<VolumeBrick> dirtyAo = [];
    private long observedOccupancy = terrain.OccupancyRevision;
    private Request? rejectedAo;
    private long meshTicks, meshAllocations, meshReturnedBytes, meshJobs, aoMeshJobs, aoUploadBytes;
#if VOXEL_AO_PILOT
    internal bool ReferenceAoMesher { get; set; }
#endif
    internal bool MeasureMeshWork { get; set; }
    internal long AoFallbacks { get; private set; }
    internal long AoRadiusClamps { get; private set; }
    internal long ActiveMeshBytes => activeMeshBytes;
    internal double MeshWorkMs => Interlocked.Read(ref meshTicks) * 1000d / System.Diagnostics.Stopwatch.Frequency;
    internal long MeshAllocations => Interlocked.Read(ref meshAllocations);
    internal long MeshReturnedBytes => Interlocked.Read(ref meshReturnedBytes);
    internal long MeshJobs => Interlocked.Read(ref meshJobs);
    internal long AoMeshJobs => Interlocked.Read(ref aoMeshJobs);
    internal long AoUploadBytes => Interlocked.Read(ref aoUploadBytes);
    internal AoSources? Sources => aoSources;

    internal int ActiveAoRadius
    {
        get
        {
            if (activeSourceAo is not { } config || activeRequest is not { } request) return 0;
            // Keep the visual sphere inside the L0/L1 neighborhood guaranteed by ShouldRefine.
            var f = request.Focus;
            var box = request.Detail;
            int edge = Math.Min(Math.Min(f.X - box.Columns.MinX, box.Columns.MaxX - f.X),
                Math.Min(Math.Min(f.Z - box.Columns.MinZ, box.Columns.MaxZ - f.Z), Math.Min(f.Y - box.MinY, box.MaxY - f.Y)));
            return Math.Clamp((edge + 2) * 16 - 2, 1, config.Radius);
        }
    }
    private VoxelAo? activeSourceAo;

    private readonly record struct Request(SectionCoord Focus, SectionBox Detail);
    private readonly record struct Entry(VolumeGrid Grid, VolumeGrid[][] Neighbors, VolumeMesh Mesh, int Vertices, bool Ao = false);
    private readonly record struct GridJob(long Stage, VolumeBrick Brick, Task<VolumeGrid> Work);
    private readonly record struct MeshJob(long Stage, VolumeGrid Grid, VolumeGrid[][] Neighbors, Task<TerrainMeshData> Work, bool Ao);

    private sealed class Stage(long id, Request request, bool coarse, long revision, VolumeCut cut)
    {
        public long Id { get; } = id;
        public Request Request { get; } = request;
        public bool Coarse { get; } = coarse;
        public long Revision { get; } = revision;
        public VolumeCut Cut { get; } = cut;
        public VolumeBrick[] Ordered { get; set; } = [];
        public Dictionary<VolumeBrick, Entry> Entries { get; set; } = [];
        public int GenerationIndex, MeshIndex, Missing;
        public long MeshBytes;
        public bool AoOverflow;
        public VoxelAo? SourceAo;
        public long AoRevision;
        public VolumePublication[]? Groups;
        public int GroupsCommitted;
        public Dictionary<VolumeBrick, VolumePublication> GroupByBrick { get; } = [];
        public Queue<VolumeBrick> MeshQueue { get; } = new();
        public Dictionary<VolumeBrick, VolumeBrick[][]> NeighborKeys { get; } = [];
        public Dictionary<VolumeBrick, VolumeFaceKeys>? CompactNeighbors;

        public void Prepare(Dictionary<VolumeBrick, VolumeGrid> grids, IEnumerable<VolumeBrick> work)
        {
            Ordered = Groups == null ? work.OrderBy(brick => VolumePublication.Priority(brick, Request.Focus)).ToArray()
                : work.ToArray();
            Missing = Ordered.Count(brick => !grids.ContainsKey(brick));
        }

        public void Add(VolumeBrick brick, Entry entry)
        {
            Entries.Add(brick, entry);
            MeshBytes += (long)entry.Vertices * VertexBytes;
            if (GroupByBrick.TryGetValue(brick, out var group))
                group.Remaining--;
        }
    }

    public LodDrawList DrawList { get; private set; } = new([], []) { Volumes = Array.Empty<VolumeMesh>() };
    public IReadOnlySet<VolumeBrick>? Coverage => activeCut?.Leaves;
    public int InFlight => generation.Count + meshing.Count + (planning != null ? 1 : 0);
    private int WorkLimit => settings?.Workers ?? JobLimit;
    public int ResidentGrids => grids.Count;
    public IEnumerable<VolumeBrick> ResidentBricks => grids.Keys;
    public bool Covers(SectionCoord section) => activeCut?.At(section) != null;
    public long GridPayload => grids.Values.Sum(grid => (long)grid.PayloadBytes);
    public int ActiveCount => active.Count;
    public int StagedCount => stage?.Entries.Count ?? 0;
    public int WaitingGroups => stage == null ? 0 : (stage.Groups?.Length ?? 1) - stage.GroupsCommitted;
    public int ActiveGroups { get; private set; }
    public long GroupPublications { get; private set; }
    public long PlansStarted => nextStage;
    public long PlansCanceled { get; private set; }
    public long Generated { get; private set; }
    public long Published { get; private set; }
    public long Commits { get; private set; }
    public long Discarded { get; private set; }
    public long BudgetFallbacks { get; private set; }
    public int PeakBalanceAddedBricks { get; private set; }
    public long PeakActiveMeshBytes { get; private set; }
    public int[] PeakActiveByLevel { get; } = new int[VolumeLodSettings.ExtendedRootLevel + 1];

    public bool IsSettled(SectionCoord focus, SectionBox detail) => stage == null && planning == null &&
        installation == null && maintenance == null &&
        activeRequest == new Request(focus, detail) && activeRevision == terrain.EditRevision &&
        (!activeCoarse || rejectedDetail == activeRequest);

    internal VolumeGrid? PublishedGridAt(SectionCoord coord) => activeCut?.At(coord) is VolumeBrick brick &&
        active.TryGetValue(brick, out var entry) ? entry.Grid : null;

    public VolumeMesh? ActiveMeshAt(SectionCoord coord) => activeCut?.At(coord) is VolumeBrick brick &&
        active.TryGetValue(brick, out var entry) && entry.Vertices != 0 ? entry.Mesh : null;

    public void Invalidate(Cell cell)
    {
#if VOLUME_QUALITY_PILOT
        if (settings?.ErrorSamples?.Intersects(cell) == true) DiscardErrorSamples();
#endif
        var section = SectionCoord.FromCell(cell);
        if (aoSources != null)
        {
            if (terrain.EditRevision > observedRevision + 1)
            {
                aoSources.Clear();
                grids.Clear();
                allGridsDirty = true;
                foreach (var (brick, entry) in active) if (entry.Ao) dirtyAo.Add(brick);
            }
            if (observedOccupancy != terrain.OccupancyRevision)
            {
                aoSources.Invalidate(section);
                for (int level = 0; level <= 1; level++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                for (int x = -1; x <= 1; x++)
                {
                    var brick = VolumeBrick.At(SectionCoord.FromCell(cell + new Cell(x, y, z)), level);
                    if (active.TryGetValue(brick, out var entry) && entry.Ao)
                    {
                        dirtyAo.Add(brick);
                        if (settings is { AsyncPlanning: true } && !allGridsDirty)
                            asyncEdits = asyncEdits.Add(brick);
                    }
                }
                observedOccupancy = terrain.OccupancyRevision;
            }
            rejectedAo = null;
        }
        if (settings is not { AsyncPlanning: true }) editedSections.Add(section);
        observedRevision = terrain.EditRevision;
        for (int level = 0; level <= (settings.HasValue ? VolumeLodSettings.ExtendedRootLevel : VolumeBrick.RootLevel); level++)
        {
            grids.Remove(VolumeBrick.At(section, level));
            if (settings is { AsyncPlanning: true } && !allGridsDirty)
                asyncEdits = asyncEdits.Add(VolumeBrick.At(section, level));
        }
        if (asyncEdits.Count > VolumeCut.MaxBricks)
        {
            allGridsDirty = true;
            asyncEdits = ImmutableHashSet<VolumeBrick>.Empty;
        }
        rejectedDetail = null;
        if (settings is { AsyncPlanning: true })
        {
            AbortAsyncStage();
            return;
        }
        Cancel();
    }

#if VOLUME_QUALITY_PILOT
    // The pilot has immutable precomputed samples. An intersecting edit returns to distance selection.
    private void DiscardErrorSamples()
    {
        if (settings?.ErrorSamples == null) return;
        settings = settings.Value with { ErrorSamples = null };
        activeRequest = null;
    }
#endif

    public void Tick(SectionCoord focus, SectionBox detail, int pending, int available,
        Func<VolumeMesh, bool>? uploaded = null)
    {
        FramePhases phases = default;
        Tick(focus, detail, pending, available, uploaded, ref phases);
    }

    public void Tick(SectionCoord focus, SectionBox detail, int pending, int available,
        Func<VolumeMesh, bool>? uploaded, ref FramePhases phases)
    {
        if (aoSources != null && uploaded == null)
            throw new InvalidOperationException("Volumetric AO needs upload status for atomic publication.");
        if (settings is { AsyncPlanning: true })
        {
            TickAsync(new(focus, detail), pending, available,
                uploaded ?? throw new InvalidOperationException("Asynchronous planning needs upload status."), ref phases);
            return;
        }
        var phase = phases.Start();
        if (observedRevision != terrain.EditRevision || aoSources != null && observedOccupancy != terrain.OccupancyRevision)
        {
            Cancel();
            observedOccupancy = terrain.OccupancyRevision;
            activeRevision = -1;
            aoSources?.Clear();
            rejectedAo = null;
            grids.Clear();
            editedSections.Clear();
            observedRevision = terrain.EditRevision;
        }
        var request = new Request(focus, detail);
        bool nearWorld = focus.Y >= terrain.Bounds.FirstSectionY && focus.Y <= terrain.Bounds.LastSectionY;
        bool needsPreview = activeCut == null || (nearWorld && !HasCoverageMargin(activeCut, focus));
        if (stage != null && (stage.Revision != terrain.EditRevision ||
            (nearWorld && stage.Cut.At(focus) == null) ||
            (needsPreview && !stage.Coarse && activeRequest != request) ||
            (stage.Groups != null && stage.Request != request && activeRequest == request)))
            Cancel();

        CompleteGrids();
        long publishedBefore = Published;
        CompleteMeshes(Math.Clamp(available, 0, PublishBudget));
        phases.LodResults.End(phase);
        phase = phases.Start();
        if (stage is { AoOverflow: false } finished && finished.MeshBytes <= MeshBytesLimit)
        {
            if (finished.Groups != null)
            {
                CommitReadyGroups(finished, uploaded ?? throw new InvalidOperationException("Local publication needs upload status."));
                // A fully uploaded target can switch together if no intermediate group ordering fits the limits.
                if (stage == finished && finished.Entries.Count == finished.Cut.Leaves.Count && pending == 0 &&
                    Published == publishedBefore && finished.Entries.Values.All(entry =>
                        entry.Vertices == 0 || uploaded(entry.Mesh)))
                    Commit(finished);
            }
            else if (finished.Entries.Count == finished.Cut.Leaves.Count && pending == 0 && Published == publishedBefore &&
                (aoSources == null || finished.Entries.Values.All(entry =>
                    entry.Vertices == 0 || uploaded!(entry.Mesh))))
                Commit(finished);
        }
        phases.LodCut.End(phase);

        if (stage == null && !IsSettled(focus, detail))
        {
            phase = phases.Start();
            bool coarse = activeCut == null || (nearWorld && !HasCoverageMargin(activeCut, focus)) ||
                rejectedDetail == request;
            ref var metrics = ref phases.VolumePlan;
            metrics.Enabled = phases.Enabled && VolumePlanMetrics.Capture;
            var measuredPlan = metrics.Start();
            if (metrics.Enabled) metrics.Plans++;
            stage = Begin(request, coarse, ref metrics);
            PrepareAo(stage);
            ActiveGroups = 0;
            var prepare = metrics.Start();
            Prune();
            metrics.Prepare.End(prepare);
            metrics.Total.End(measuredPlan);
            phases.LodPlan.End(phase);
        }

        if (stage is not { } target)
            return;
        phase = phases.Start();
        if (target.Groups != null)
            ScheduleLocalMeshes(target);
        ScheduleGrids(target);
        if (target.Groups == null && target.Missing == 0)
            ScheduleMeshes(target, ref phases.VolumePlan, phases.Enabled && VolumePlanMetrics.Capture);
        phases.LodSchedule.End(phase);
        if (RetryWithoutAo(target)) return;
        if (target.MeshBytes > MeshBytesLimit)
        {
            if (target.Coarse)
                throw new InvalidOperationException("The coarse volumetric cut exceeded its mesh budget.");
            rejectedDetail = target.Request;
            BudgetFallbacks++;
            Cancel();
        }
    }

    private void PrepareAo(Stage target)
    {
        if (settings?.Ao is not { } requested || target.Coarse) return;
        if (publishAo == null) throw new InvalidOperationException("The AO streamer requires a typed upload sink.");
        target.AoRevision = terrain.OccupancyRevision;
        if (rejectedAo != target.Request)
        {
            target.SourceAo = requested.LimitToBudget(target.Request.Focus, terrain.Bounds);
            if (target.SourceAo == null) AoFallbacks++;
            else if (target.SourceAo.Radius < requested.Radius) AoRadiusClamps++;
        }
        if (target.SourceAo is { } source) aoSources!.Move(target.Request.Focus, source.SourceReach);
        else aoSources!.Clear();
    }

    private bool RetryWithoutAo(Stage target)
    {
        if (target.SourceAo == null ||
            !target.AoOverflow && target.MeshBytes <= MeshBytesLimit) return false;
        rejectedAo = target.Request;
        AoFallbacks++;
        if (settings is { AsyncPlanning: true }) AbortAsyncStage(); else Cancel();
        return true;
    }

    private bool HasCoverageMargin(VolumeCut cut, SectionCoord focus)
    {
        for (int side = 0; side < Mesher.DirectionCount; side++)
        {
            var normal = Mesher.FaceNormal(side);
            var guard = focus.Offset(new(normal.X * CoverageGuardSections, normal.Y * CoverageGuardSections,
                normal.Z * CoverageGuardSections));
            if (guard.Y < terrain.Bounds.FirstSectionY || guard.Y > terrain.Bounds.LastSectionY)
                continue;
            if (cut.At(guard) == null)
                return false;
        }
        return true;
    }

    private Stage Begin(Request request, bool coarse, ref VolumePlanMetrics metrics)
    {
        if (aoSources == null && settings is { LocalPublication: true } && !coarse && activeCut != null)
        {
            var localCut = activeRequest == request && activeCoarse == coarse ? activeCut :
                new VolumeCut(request.Focus, request.Detail, terrain.Bounds, coarse, settings, ref metrics);
            PeakBalanceAddedBricks = Math.Max(PeakBalanceAddedBricks, localCut.BalanceAddedBricks);
            var update = new Stage(++nextStage, request, coarse, terrain.EditRevision, localCut);
            var dirty = localCut.Leaves.Where(brick => active.TryGetValue(brick, out var old) &&
                (!grids.TryGetValue(brick, out var grid) || !ReferenceEquals(grid, old.Grid)));
            update.Groups = VolumePublication.Plan(activeCut, localCut, dirty, request.Focus, ref metrics);
            var prepare = metrics.Start();
            foreach (var group in update.Groups)
                foreach (var brick in group.After)
                {
                    update.GroupByBrick.Add(brick, group);
                    update.MeshQueue.Enqueue(brick);
                    var lookup = metrics.Start();
                    var neighbors = localCut.Neighbors(brick);
                    metrics.PlannedNeighbors.End(lookup);
                    if (metrics.Enabled) metrics.PlannedNeighborQueries++;
                    update.NeighborKeys.Add(brick, neighbors);
                }
            foreach (var (brick, entry) in active)
                if (localCut.Leaves.Contains(brick) && !update.GroupByBrick.ContainsKey(brick))
                    update.Add(brick, entry);
            Prepare(update, update.MeshQueue, prepare, ref metrics);
            return update;
        }

        if ((aoSources == null || activeSourceAo != null && rejectedAo != request && !allGridsDirty) &&
            activeRequest == request && activeCut != null && activeCoarse == coarse && editedSections.Count != 0)
        {
            // Face neighbors own changed interfaces. Edge and corner neighbors may also carry changed AO.
            var prepare = metrics.Start();
            var affected = new HashSet<VolumeBrick>(dirtyAo);
            foreach (var section in editedSections)
                if (activeCut.At(section) is VolumeBrick brick)
                {
                    affected.Add(brick);
                    var lookup = metrics.Start();
                    var neighbors = activeCut.Neighbors(brick);
                    metrics.PlannedNeighbors.End(lookup);
                    if (metrics.Enabled) metrics.PlannedNeighborQueries++;
                    foreach (var side in neighbors)
                        affected.UnionWith(side);
                }
            var update = new Stage(++nextStage, request, coarse, terrain.EditRevision, activeCut);
            foreach (var (brick, entry) in active)
                if (!affected.Contains(brick))
                {
                    update.Add(brick, entry);
                }
            if (metrics.Enabled) metrics.RetainedLeaves += activeCut.Leaves.Count;
            Prepare(update, affected, prepare, ref metrics);
            return update;
        }

        var cut = new VolumeCut(request.Focus, request.Detail, terrain.Bounds, coarse, settings, ref metrics);
        var phase = metrics.Start();
        PeakBalanceAddedBricks = Math.Max(PeakBalanceAddedBricks, cut.BalanceAddedBricks);
        var target = new Stage(++nextStage, request, coarse, terrain.EditRevision, cut);
        Prepare(target, cut.Leaves, phase, ref metrics);
        return target;
    }

    private void Prepare(Stage target, IEnumerable<VolumeBrick> work, VolumePlanStart started, ref VolumePlanMetrics metrics)
    {
        target.Prepare(grids, work);
        if (metrics.Enabled)
        {
            metrics.Work += target.Ordered.Length;
            metrics.CachedWork += target.Ordered.Length - target.Missing;
        }
        metrics.Prepare.End(started);
    }

    private void CompleteGrids()
    {
        for (int i = generation.Count - 1; i >= 0; i--)
        {
            var job = generation[i];
            if (!job.Work.IsCompleted)
                continue;
            generation.RemoveAt(i);
            var grid = job.Work.GetAwaiter().GetResult();
            if (stage?.Id != job.Stage)
            {
                Discarded++;
                continue;
            }
            grids.Add(job.Brick, grid);
            stage.Missing--;
            Generated++;
        }
    }

    private void CompleteMeshes(int budget)
    {
        for (int i = meshing.Count - 1; i >= 0; i--)
        {
            var job = meshing[i];
            if (!job.Work.IsCompleted || (stage?.Id == job.Stage && budget == 0))
                continue;
            meshing.RemoveAt(i);
            var vertices = job.Work.GetAwaiter().GetResult();
            if (stage?.Id != job.Stage)
            {
                Discarded++;
                continue;
            }
            if (job.Ao && vertices.Packed == null)
            {
                stage.AoOverflow = true;
                continue;
            }
            var mesh = new VolumeMesh(job.Grid.Brick, ++nextMesh);
            stage.Add(job.Grid.Brick, new(job.Grid, job.Neighbors, mesh, vertices.Length, job.Ao));
            if (vertices.Length == 0 || stage.MeshBytes > MeshBytesLimit)
                continue;
            Voxelith.Benchmarks.EditChain.Current?.Mark("upload-queued", mesh.Brick);
            if (vertices.Packed is { } packed) publishAo!(mesh, packed);
            else publish(mesh, vertices.Ordinary!);
            Published++;
            budget--;
        }
    }

    private void ScheduleGrids(Stage target)
    {
        int visits = 0;
        while (InFlight < WorkLimit && target.GenerationIndex < target.Ordered.Length && visits++ < MeshScanBudget)
        {
            var brick = target.Ordered[target.GenerationIndex++];
            if (grids.ContainsKey(brick))
                continue;
            if (brick.Level == 0 && terrain.IsResident(brick.First))
            {
                grids.Add(brick, new(brick, terrain.GetSection(brick.First)));
                target.Missing--;
                Generated++;
                continue;
            }
            var edits = terrain.SnapshotVolumeEdits(brick);
            generation.Add(new(target.Id, brick, Task.Run(() => VolumeGrid.Generate(terrain, brick, edits))));
        }
    }

    private void ScheduleMeshes(Stage target, ref VolumePlanMetrics metrics, bool trace)
    {
        metrics.Enabled = trace;
        int visits = 0;
        while (InFlight < WorkLimit && target.MeshIndex < target.Ordered.Length && visits++ < MeshScanBudget)
        {
            var brick = target.Ordered[target.MeshIndex++];
            var grid = grids[brick];
            var lookup = metrics.Start();
            if (grid.State != SectionState.Empty && target.CompactNeighbors is { } compact)
            {
                ScheduleMesh(target, grid, null, compact[brick]);
                continue;
            }
            var neighbors = grid.State == SectionState.Empty ? [] :
                target.NeighborKeys.TryGetValue(brick, out var saved) ? saved : target.Cut.Neighbors(brick);
            metrics.ScheduledNeighbors.End(lookup);
            if (metrics.Enabled && grid.State != SectionState.Empty) metrics.ScheduledNeighborQueries++;
            ScheduleMesh(target, grid, neighbors);
        }
    }

    private void ScheduleLocalMeshes(Stage target)
    {
        // Rotate blocked meshes so another group's ready work can take the available worker slots.
        int visits = Math.Min(MeshScanBudget, target.MeshQueue.Count);
        while (InFlight < WorkLimit && visits-- > 0)
        {
            var brick = target.MeshQueue.Dequeue();
            if (target.CompactNeighbors is { } compact)
            {
                var packed = compact[brick];
                if (grids.TryGetValue(brick, out var own) && (own.State == SectionState.Empty || HaveNeighbors(packed)))
                    ScheduleMesh(target, own, null, packed);
                else
                    target.MeshQueue.Enqueue(brick);
                continue;
            }
            var keys = target.NeighborKeys[brick];
            if (grids.TryGetValue(brick, out var grid) &&
                (grid.State == SectionState.Empty || keys.All(side => side.All(grids.ContainsKey))))
                ScheduleMesh(target, grid, keys);
            else
                target.MeshQueue.Enqueue(brick);
        }
    }

    private bool HaveNeighbors(VolumeFaceKeys keys)
    {
        foreach (var brick in keys.All)
            if (!grids.ContainsKey(brick)) return false;
        return true;
    }

    private void ScheduleMesh(Stage target, VolumeGrid grid, VolumeBrick[][]? keys, VolumeFaceKeys packed = default)
    {
        var brick = grid.Brick;
        if (grid.State == SectionState.Empty)
        {
            target.Add(brick, new(grid, [], new(brick, 0), 0));
            return;
        }

        var neighbors = keys == null ? ResolveNeighbors(packed) :
            keys.Select(side => side.Select(key => grids[key]).ToArray()).ToArray();
        bool retained = active.TryGetValue(brick, out var old);
        bool useAo = target.SourceAo?.Includes(target.Request.Focus, brick, retained && old.Ao) == true;
        if (retained && ReferenceEquals(grid, old.Grid) && old.Ao == useAo &&
            (!useAo || !dirtyAo.Contains(brick)) && SameNeighbors(neighbors, old.Neighbors))
            target.Add(brick, old);
        else
        {
            var trace = Voxelith.Benchmarks.EditChain.Current;
            trace?.Mark("mesh-queued", brick);
            var halo = useAo ? aoSources!.Capture(brick) : null;
            meshing.Add(new(target.Id, grid, neighbors, Task.Run(() =>
            {
                trace?.Mark("mesh-start", brick);
                long started = MeasureMeshWork ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                long bytes = MeasureMeshWork ? GC.GetAllocatedBytesForCurrentThread() : 0;
                TerrainMeshData result;
                if (halo == null) result = new(VolumeSeams.Build(grid, neighbors, terrain.Materials));
                else
                {
                    var packed =
#if VOXEL_AO_PILOT
                        ReferenceAoMesher ? new Voxelith.Benchmarks.StreamingAoReference(grid, neighbors, halo, terrain.Materials).Build() :
#endif
                        SectionMeshWork.BuildAo(grid, neighbors, halo, terrain.Materials);
                    result = packed != null ? new(packed) : default;
                }
                if (MeasureMeshWork)
                {
                    Interlocked.Add(ref meshTicks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
                    Interlocked.Add(ref meshAllocations, GC.GetAllocatedBytesForCurrentThread() - bytes);
                    Interlocked.Add(ref meshReturnedBytes, result.Length * (long)VertexBytes);
                    Interlocked.Increment(ref meshJobs);
                    if (halo != null)
                    {
                        Interlocked.Increment(ref aoMeshJobs);
                        Interlocked.Add(ref aoUploadBytes, (long)result.Length * VertexBytes);
                    }
                }
                trace?.Mark("mesh-end", brick);
                return result;
            }), useAo));
        }
    }

    private VolumeGrid[][] ResolveNeighbors(VolumeFaceKeys keys)
    {
        var neighbors = new VolumeGrid[Mesher.DirectionCount][];
        for (int side = 0; side < neighbors.Length; side++)
        {
            var face = keys.Face(side);
            var resolved = face.Length == 0 ? [] : new VolumeGrid[face.Length];
            for (int index = 0; index < face.Length; index++) resolved[index] = grids[face[index]];
            neighbors[side] = resolved;
        }
        return neighbors;
    }

    private static bool SameNeighbors(VolumeGrid[][] a, VolumeGrid[][] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (!a[i].AsSpan().SequenceEqual(b[i]))
                return false;
        return true;
    }

    private void Commit(Stage target)
    {
        var old = active;
        active = target.Entries;
        activeMeshBytes = target.MeshBytes;
        if (target.Groups == null || target.GroupsCommitted < target.Groups.Length)
        {
            ActiveGroups = 1;
            GroupPublications++;
        }
        Finish(target);
        RefreshDrawList();
        Retire(old, active);
        Prune();
    }

    private void Finish(Stage target)
    {
        activeCut = target.Cut;
        activeRequest = target.Request;
        activeRevision = target.Revision;
        activeSourceAo = target.SourceAo;
        allGridsDirty = false;
        dirtyAo.Clear();
        activeCoarse = target.Coarse;
        Commits++;
        stage = null;
        editedSections.Clear();
    }

    private void RefreshDrawList()
    {
        PeakActiveMeshBytes = Math.Max(PeakActiveMeshBytes, activeMeshBytes);
        Span<int> countByLevel = stackalloc int[PeakActiveByLevel.Length];
        countByLevel.Clear();
        foreach (var brick in active.Keys)
            countByLevel[brick.Level]++;
        for (int level = 0; level < countByLevel.Length; level++)
            PeakActiveByLevel[level] = Math.Max(PeakActiveByLevel[level], countByLevel[level]);
        DrawList = DrawList with { Volumes = active.Values.Where(entry => entry.Vertices != 0)
            .Select(entry => entry.Mesh).ToArray() };
    }

    private void CommitReadyGroups(Stage target, Func<VolumeMesh, bool> uploaded)
    {
        if (target.Revision != terrain.EditRevision)
            return;
        bool changed = false;
        foreach (var group in target.Groups!)
        {
            if (group.Committed || group.Remaining != 0)
                continue;
            long bytes = activeMeshBytes;
            bool ready = true;
            foreach (var brick in group.After)
            {
                var entry = target.Entries[brick];
                if ((entry.Vertices != 0 && !uploaded(entry.Mesh)) || !IsCurrent(entry.Grid) ||
                    !entry.Neighbors.All(side => side.All(IsCurrent)))
                {
                    ready = false;
                    break;
                }
                bytes += (long)entry.Vertices * VertexBytes;
            }
            if (!ready)
                continue;
            foreach (var brick in group.Before)
                bytes -= (long)active[brick].Vertices * VertexBytes;
            if (bytes > MeshBytesLimit || active.Count - group.Before.Length + group.After.Length > VolumeCut.MaxBricks)
                continue;

            // Retire through the renderer's pending queue. The submitted draw list stays valid until its fence.
            var mutable = (Dictionary<VolumeBrick, Entry>)active;
            foreach (var brick in group.Before)
                if (mutable.Remove(brick, out var entry) && entry.Vertices != 0 &&
                    (!target.Entries.TryGetValue(brick, out var replacement) || replacement.Mesh != entry.Mesh))
                    publish(entry.Mesh, []);
            foreach (var brick in group.After)
                mutable.Add(brick, target.Entries[brick]);
            activeMeshBytes = bytes;
            group.Committed = true;
            target.GroupsCommitted++;
            ActiveGroups++;
            GroupPublications++;
            changed = true;
        }
        if (target.GroupsCommitted == target.Groups!.Length)
        {
            Finish(target);
            Prune();
        }
        else if (changed)
        {
            activeCut = new VolumeCut(active.Keys, terrain.Bounds, balanced: true);
            Prune();
        }
        if (changed)
            RefreshDrawList();

        bool IsCurrent(VolumeGrid snapshot) =>
            grids.TryGetValue(snapshot.Brick, out var current) && ReferenceEquals(snapshot, current);
    }

    private void Cancel()
    {
        if (stage == null)
            return;
        PlansCanceled++;
        if (stage.GroupsCommitted != 0)
            activeRequest = null;
        Retire(stage.Entries, active);
        stage = null;
        Prune();
    }

    private void Retire(IReadOnlyDictionary<VolumeBrick, Entry> from, IReadOnlyDictionary<VolumeBrick, Entry> keep)
    {
        foreach (var (brick, entry) in from)
            if (entry.Vertices != 0 && (!keep.TryGetValue(brick, out var other) || other.Mesh != entry.Mesh))
                publish(entry.Mesh, []);
    }

    private void Prune()
    {
        foreach (var key in grids.Keys)
            if (!active.ContainsKey(key) && stage?.Cut.Leaves.Contains(key) != true)
                grids.Remove(key);
    }

    internal bool ActiveSeamsMatch() => activeCut == null || activeCut.Leaves.SetEquals(active.Keys) &&
        active.Values.All(entry => entry.Grid.State == SectionState.Empty ||
            SameNeighbors(entry.Neighbors, activeCut.Neighbors(entry.Grid.Brick)
                .Select(side => side.Select(brick => active[brick].Grid).ToArray()).ToArray()));

    public void Dispose()
    {
        planning?.GetAwaiter().GetResult();
        installation?.Dispose();
        transaction?.Dispose();
        maintenance?.Dispose();
        foreach (var job in generation)
            job.Work.GetAwaiter().GetResult();
        foreach (var job in meshing)
            job.Work.GetAwaiter().GetResult();
    }
}
