namespace Voxelith.World;

internal sealed class VolumeLodStreamer(Terrain terrain, Action<VolumeMesh, Vertex[]> publish,
    VolumeLodSettings? settings = null) : IDisposable
{
    public const int JobLimit = 8;
    public const long MeshBytesLimit = 64 * 1024 * 1024;
    public const long ArenaBytesLimit = 256 * 1024 * 1024;
    private const int MeshScanBudget = 32;
    private const int VertexBytes = 16;
    private const int PublishBudget = 12;
    private const int CoverageGuardSections = 6;

    private readonly Dictionary<VolumeBrick, VolumeGrid> grids = [];
    private readonly List<GridJob> generation = [];
    private readonly List<MeshJob> meshing = [];
    private readonly HashSet<SectionCoord> editedSections = [];
    private Dictionary<VolumeBrick, Entry> active = [];
    private VolumeCut? activeCut;
    private Request? activeRequest;
    private Request? rejectedDetail;
    private long activeRevision = -1;
    private long observedRevision = terrain.EditRevision;
    private bool activeCoarse;
    private Stage? stage;
    private long nextStage, nextMesh;

    private readonly record struct Request(SectionCoord Focus, SectionBox Detail);
    private readonly record struct Entry(VolumeGrid Grid, VolumeGrid[][] Neighbors, VolumeMesh Mesh, int Vertices);
    private readonly record struct GridJob(long Stage, VolumeBrick Brick, Task<VolumeGrid> Work);
    private readonly record struct MeshJob(long Stage, VolumeGrid Grid, VolumeGrid[][] Neighbors, Task<Vertex[]> Work);

    private sealed class Stage(long id, Request request, bool coarse, long revision, VolumeCut cut)
    {
        public long Id { get; } = id;
        public Request Request { get; } = request;
        public bool Coarse { get; } = coarse;
        public long Revision { get; } = revision;
        public VolumeCut Cut { get; } = cut;
        public VolumeBrick[] Ordered { get; private set; } = [];
        public Dictionary<VolumeBrick, Entry> Entries { get; } = [];
        public int GenerationIndex, MeshIndex, Missing;
        public long MeshBytes;

        public void Prepare(Dictionary<VolumeBrick, VolumeGrid> grids, IEnumerable<VolumeBrick> work)
        {
            Ordered = work.OrderBy(brick =>
            {
                var first = brick.First;
                int x = first.X + brick.Span / 2 - Request.Focus.X;
                int y = first.Y + brick.Span / 2 - Request.Focus.Y;
                int z = first.Z + brick.Span / 2 - Request.Focus.Z;
                return (x * x + y * y + z * z, brick.Level, first.Y, first.Z, first.X);
            }).ToArray();
            Missing = Ordered.Count(brick => !grids.ContainsKey(brick));
        }
    }

    public LodDrawList DrawList { get; private set; } = new([], []) { Volumes = Array.Empty<VolumeMesh>() };
    public IReadOnlySet<VolumeBrick>? Coverage => activeCut?.Leaves;
    public int InFlight => generation.Count + meshing.Count;
    private int WorkLimit => settings?.Workers ?? JobLimit;
    public int ResidentGrids => grids.Count;
    public IEnumerable<VolumeBrick> ResidentBricks => grids.Keys;
    public bool Covers(SectionCoord section) => activeCut?.At(section) != null;
    public long GridPayload => grids.Values.Sum(grid => (long)grid.PayloadBytes);
    public int ActiveCount => active.Count;
    public int StagedCount => stage?.Entries.Count ?? 0;
    public long Generated { get; private set; }
    public long Published { get; private set; }
    public long Commits { get; private set; }
    public long Discarded { get; private set; }
    public long BudgetFallbacks { get; private set; }
    public int PeakBalanceAddedBricks { get; private set; }
    public long PeakActiveMeshBytes { get; private set; }
    public int[] PeakActiveByLevel { get; } = new int[VolumeLodSettings.ExtendedRootLevel + 1];

    public bool IsSettled(SectionCoord focus, SectionBox detail) => stage == null &&
        activeRequest == new Request(focus, detail) && activeRevision == terrain.EditRevision &&
        (!activeCoarse || rejectedDetail == activeRequest);

    public VolumeMesh? ActiveMeshAt(SectionCoord coord) => activeCut?.At(coord) is VolumeBrick brick &&
        active.TryGetValue(brick, out var entry) && entry.Vertices != 0 ? entry.Mesh : null;

    public void Invalidate(Cell cell)
    {
        var section = SectionCoord.FromCell(cell);
        editedSections.Add(section);
        observedRevision = terrain.EditRevision;
        for (int level = 0; level <= (settings.HasValue ? VolumeLodSettings.ExtendedRootLevel : VolumeBrick.RootLevel); level++)
            grids.Remove(VolumeBrick.At(section, level));
        rejectedDetail = null;
        Cancel();
    }

    public void Tick(SectionCoord focus, SectionBox detail, int pending, int available)
    {
        if (observedRevision != terrain.EditRevision)
        {
            Cancel();
            grids.Clear();
            editedSections.Clear();
            observedRevision = terrain.EditRevision;
        }
        var request = new Request(focus, detail);
        bool nearWorld = focus.Y >= terrain.Bounds.FirstSectionY && focus.Y <= terrain.Bounds.LastSectionY;
        bool needsPreview = activeCut == null || (nearWorld && !HasCoverageMargin(activeCut, focus));
        if (stage != null && (stage.Revision != terrain.EditRevision ||
            (nearWorld && stage.Cut.At(focus) == null) ||
            (needsPreview && !stage.Coarse && activeRequest != request)))
            Cancel();

        CompleteGrids();
        long publishedBefore = Published;
        CompleteMeshes(Math.Clamp(available, 0, PublishBudget));
        if (stage is { } finished && finished.Entries.Count == finished.Cut.Leaves.Count && pending == 0 &&
            Published == publishedBefore && finished.MeshBytes <= MeshBytesLimit)
            Commit(finished);

        if (stage == null && !IsSettled(focus, detail))
        {
            bool coarse = activeCut == null || (nearWorld && !HasCoverageMargin(activeCut, focus)) ||
                rejectedDetail == request;
            stage = Begin(request, coarse);
            Prune();
        }

        if (stage is not { } target)
            return;
        ScheduleGrids(target);
        if (target.Missing == 0)
            ScheduleMeshes(target);
        if (target.MeshBytes > MeshBytesLimit)
        {
            if (target.Coarse)
                throw new InvalidOperationException("The coarse volumetric cut exceeded its mesh budget.");
            rejectedDetail = target.Request;
            BudgetFallbacks++;
            Cancel();
        }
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

    private Stage Begin(Request request, bool coarse)
    {
        if (activeRequest == request && activeCut != null && activeCoarse == coarse && editedSections.Count != 0)
        {
            // The partition is unchanged. Only the edited leaves and their face neighbors can acquire new interfaces.
            var affected = new HashSet<VolumeBrick>();
            foreach (var section in editedSections)
                if (activeCut.At(section) is VolumeBrick brick)
                {
                    affected.Add(brick);
                    foreach (var side in activeCut.Neighbors(brick))
                        affected.UnionWith(side);
                }
            var update = new Stage(++nextStage, request, coarse, terrain.EditRevision, activeCut);
            foreach (var (brick, entry) in active)
                if (!affected.Contains(brick))
                {
                    update.Entries.Add(brick, entry);
                    update.MeshBytes += (long)entry.Vertices * VertexBytes;
                }
            update.Prepare(grids, affected);
            return update;
        }

        var cut = new VolumeCut(request.Focus, request.Detail, terrain.Bounds, coarse, settings);
        PeakBalanceAddedBricks = Math.Max(PeakBalanceAddedBricks, cut.BalanceAddedBricks);
        var target = new Stage(++nextStage, request, coarse, terrain.EditRevision, cut);
        target.Prepare(grids, cut.Leaves);
        return target;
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
            var mesh = new VolumeMesh(job.Grid.Brick, ++nextMesh);
            stage.MeshBytes += (long)vertices.Length * VertexBytes;
            stage.Entries.Add(job.Grid.Brick, new(job.Grid, job.Neighbors, mesh, vertices.Length));
            if (vertices.Length == 0 || stage.MeshBytes > MeshBytesLimit)
                continue;
            publish(mesh, vertices);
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

    private void ScheduleMeshes(Stage target)
    {
        int visits = 0;
        while (InFlight < WorkLimit && target.MeshIndex < target.Ordered.Length && visits++ < MeshScanBudget)
        {
            var brick = target.Ordered[target.MeshIndex++];
            var grid = grids[brick];
            if (grid.State == SectionState.Empty)
            {
                target.Entries.Add(brick, new(grid, [], new(brick, 0), 0));
                continue;
            }

            var neighbors = target.Cut.Neighbors(brick).Select(side => side.Select(key => grids[key]).ToArray()).ToArray();
            if (active.TryGetValue(brick, out var old) && ReferenceEquals(grid, old.Grid) &&
                SameNeighbors(neighbors, old.Neighbors))
            {
                target.Entries.Add(brick, old);
                target.MeshBytes += (long)old.Vertices * VertexBytes;
                continue;
            }
            meshing.Add(new(target.Id, grid, neighbors, Task.Run(() => VolumeSeams.Build(grid, neighbors))));
        }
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
        activeCut = target.Cut;
        activeRequest = target.Request;
        activeRevision = target.Revision;
        activeCoarse = target.Coarse;
        PeakActiveMeshBytes = Math.Max(PeakActiveMeshBytes, target.MeshBytes);
        Span<int> countByLevel = stackalloc int[PeakActiveByLevel.Length];
        countByLevel.Clear();
        foreach (var brick in active.Keys)
            countByLevel[brick.Level]++;
        for (int level = 0; level < countByLevel.Length; level++)
            PeakActiveByLevel[level] = Math.Max(PeakActiveByLevel[level], countByLevel[level]);
        DrawList = DrawList with { Volumes = active.Values.Where(entry => entry.Vertices != 0)
            .Select(entry => entry.Mesh).ToArray() };
        Commits++;
        stage = null;
        editedSections.Clear();
        Retire(old, active);
        Prune();
    }

    private void Cancel()
    {
        if (stage == null)
            return;
        Retire(stage.Entries, active);
        stage = null;
        Prune();
    }

    private void Retire(Dictionary<VolumeBrick, Entry> from, Dictionary<VolumeBrick, Entry> keep)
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

    public void Dispose()
    {
        foreach (var job in generation)
            job.Work.GetAwaiter().GetResult();
        foreach (var job in meshing)
            job.Work.GetAwaiter().GetResult();
    }
}
