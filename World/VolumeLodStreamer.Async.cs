using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics;
using Voxelith.Graphics;

namespace Voxelith.World;

internal sealed partial class VolumeLodStreamer
{
    private const long PlanMetadataLimit = 16L * 1024 * 1024;
    private static readonly long InstallLimit = Math.Max(1, Stopwatch.Frequency / 1000);
    private static readonly long InstallTarget = Math.Max(1, InstallLimit * 8 / 10);

    private readonly record struct PlanInput(long Id, long Epoch, long Revision, Request Request, bool Coarse,
        VolumeCut? Basis, bool ReuseCut, ImmutableHashSet<VolumeBrick> Dirty, bool AllDirty,
        WorldBounds Bounds, VolumeLodSettings Settings, long RequestedAt);

    private sealed record PlanResult(PlanInput Input, Stage? Target, long MetadataBytes, long WorkerBytes,
        double WorkerMs, double GcMs, long CompletedAt, int ReusedRoots, int ReusedLeaves, int CameraVisits, int BalanceVisits,
        int FacesComputed, int FacesReused, int FacesRetained, int ReferenceFaceQueries, bool Fallback);

    private sealed class PlannerState
    {
        public VolumeTopologyPlanner? Topology;
        public VolumePublicationIndex<VolumeFaceKeys>? Faces;
        public long BasisEpoch = -1;
        public VolumePublicationIndex<VolumeFaceKeys>? BasisFaces;
        public long CachedFaceBytes;

        public void Clear()
        {
            Topology = null;
            Faces = BasisFaces = null;
            BasisEpoch = -1;
            CachedFaceBytes = 0;
        }
    }

    private Task<PlanResult>? planning;
    private readonly PlannerState plannerState = new();
    private Request? latestRequest;
    private IEnumerator<int>? installation, maintenance;
    private PlanInput installingInput;
    private ImmutableHashSet<VolumeBrick> asyncEdits = ImmutableHashSet<VolumeBrick>.Empty;
    private bool allGridsDirty;
    private long topologyEpoch;
    private int groupCursor;
    private long stageMetadata;
    private long activeMetadata;
    private VolumePublicationIndex<int>? activeBranches;

    public long RejectedPlans { get; private set; }
    public long InstallOverruns { get; private set; }
    public long InstallFrames { get; private set; }
    public double PeakInstallMs { get; private set; }
    public double PeakWorkerMs { get; private set; }
    public double PeakPlanLatencyMs { get; private set; }
    public double PeakAdoptionLatencyMs { get; private set; }
    public long PlannerWorkerBytes { get; private set; }
    public long PlannerMainBytes { get; private set; }
    public double PlannerWorkerGcMs { get; private set; }
    public double PlannerMainGcMs { get; private set; }
    public long PeakPlanningMetadata { get; private set; }
    public long PeakWorkerAllocatedBytes { get; private set; }
    internal bool UsesAsyncPlanning => settings is { AsyncPlanning: true };
    internal bool HasRenderWork => planning is { IsCompleted: true } || stage != null || maintenance != null;

    internal readonly record struct AsyncPlanEvent(long Id, long Epoch, long EditRevision, string Outcome,
        bool Coarse, double LatencyMs, double WorkerMs, long AllocatedBytes, double GcMs, long MetadataBytes,
        int ReusedRoots, int ReusedLeaves, int CameraVisits, int BalanceVisits, int FacesComputed, int FacesReused,
        int FacesRetained, int ReferenceFaceQueries, bool Fallback);
    internal Action<AsyncPlanEvent>? OnAsyncPlan { get; set; }

    private static PlanResult Solve(PlanInput input, PlannerState state)
    {
        var editTrace = Voxelith.Benchmarks.EditChain.Current;
        editTrace?.Mark("solve-start");
        long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
        var gc = GC.GetTotalPauseDuration();
        VolumeCut? previous = state.Topology?.Cut;
        bool fallback = false;
        VolumeCut cut;
        if (input.Settings.Planner != VolumePlannerVariant.Full)
        {
#if VOLUME_QUALITY_PILOT
            state.Topology ??= new(input.Bounds, input.Settings with { ErrorSamples = null });
#else
            state.Topology ??= new(input.Bounds, input.Settings);
#endif
            try
            {
#if VOLUME_QUALITY_PILOT
                cut = state.Topology.Plan(input.Request.Focus, input.Request.Detail, input.Coarse,
                    input.Settings.Planner != VolumePlannerVariant.Topology, input.Settings.ErrorSamples);
#else
                cut = state.Topology.Plan(input.Request.Focus, input.Request.Detail, input.Coarse,
                    input.Settings.Planner != VolumePlannerVariant.Topology);
#endif
            }
            catch (VolumeFrontierLimitException)
            {
                state.Clear();
                fallback = true;
                cut = FullCut();
            }
        }
        else cut = FullCut();
#if VOLUME_QUALITY_PILOT
        if (input.ReuseCut && input.Settings.ErrorSamples != null && !ReferenceEquals(cut, input.Basis) &&
            !cut.Leaves.SetEquals(input.Basis!.Leaves))
            input = input with { ReuseCut = false };
#endif

        var topology = state.Topology;
        var faces = input.Settings.Planner == VolumePlannerVariant.Incremental && topology != null
            ? new VolumeFacePlan(cut, previous, state.Faces, topology.Added, topology.Removed, input.Basis,
                input.Epoch == state.BasisEpoch ? state.BasisFaces : null) : null;
        var target = new Stage(input.Id, input.Request, input.Coarse, input.Revision, cut);
        var dirty = input.AllDirty ? input.Basis?.Leaves : input.Dirty;
        if (input.Settings.Ao == null && input.Settings.LocalPublication && !input.Coarse && input.Basis != null)
        {
            VolumePlanMetrics metrics = default;
            bool useDelta = topology != null && previous != null && ReferenceEquals(previous, input.Basis);
            target.Groups = VolumePublication.Plan(input.Basis, cut,
                (dirty ?? Enumerable.Empty<VolumeBrick>()).Where(brick =>
                    input.Basis.Leaves.Contains(brick) && cut.Leaves.Contains(brick)), input.Request.Focus,
                ref metrics, faces, useDelta ? topology!.Added : null, useDelta ? topology!.Removed : null);
            foreach (var group in target.Groups)
                foreach (var brick in group.After)
                {
                    target.GroupByBrick.Add(brick, group);
                    target.MeshQueue.Enqueue(brick);
                }
            target.Ordered = target.MeshQueue.ToArray();
        }
        else
        {
            IEnumerable<VolumeBrick> work = cut.Leaves;
            if (input.ReuseCut && !input.AllDirty && input.Dirty.Count != 0)
            {
                var affected = new HashSet<VolumeBrick>();
                foreach (var brick in input.Dirty)
                    if (cut.Leaves.Contains(brick))
                    {
                        affected.Add(brick);
                        if (faces == null)
                            foreach (var face in cut.Neighbors(brick))
                                affected.UnionWith(face);
                        else
                            foreach (var neighbor in faces.Get(cut, brick).All) affected.Add(neighbor);
                    }
                work = affected;
                var ordered = affected.OrderBy(brick => VolumePublication.Priority(brick, input.Request.Focus)).ToArray();
                var patch = new VolumePublication(ordered, ordered);
                target.Groups = [patch];
                foreach (var brick in ordered)
                {
                    target.GroupByBrick.Add(brick, patch);
                    target.MeshQueue.Enqueue(brick);
                }
            }
            target.Ordered = work.OrderBy(brick => VolumePublication.Priority(brick, input.Request.Focus)).ToArray();
        }

        // Account conservatively for retained cut indexes, entry slots and ordered neighbor/group arrays.
        long metadata = 512L * cut.Leaves.Count + 64L * (input.Basis?.Leaves.Count ?? 0) +
            64L * input.Dirty.Count;
        metadata += (topology?.MetadataEstimate ?? 0) + state.CachedFaceBytes;
#if VOLUME_QUALITY_PILOT
        metadata += input.Settings.ErrorSamples?.PlanningBytesEstimate ?? 0;
#endif
        if (faces != null) target.CompactNeighbors = new(target.Ordered.Length);
        foreach (var brick in target.Ordered)
        {
            if (metadata > PlanMetadataLimit)
                break;
            if (faces != null)
            {
                var packed = faces.Get(cut, brick);
                metadata += 96 + 16 * packed.Count;
                target.CompactNeighbors!.Add(brick, packed);
            }
            else
            {
                var neighbors = cut.Neighbors(brick);
                metadata += 288 + 16 * neighbors.Sum(face => face.Length);
                target.NeighborKeys.Add(brick, neighbors);
            }
        }
        if (faces != null)
        {
            // Capacity includes sparsely populated cache pages and up to four keys per face.
            var reusable = faces.Seal();
            var published = faces.SealBasis();
            long retained = 512L * (reusable.Count + (published?.Count ?? 0));
            metadata += Math.Max(0, retained - state.CachedFaceBytes);
            state.CachedFaceBytes = retained;
            state.Faces = reusable;
            // A hybrid cut can carry its render entry index. Keep only the epoch and packed keys.
            state.BasisEpoch = input.Epoch;
            state.BasisFaces = published;
        }
        if (metadata <= PlanMetadataLimit)
            target.Entries = new(target.Groups == null ? cut.Leaves.Count : target.Ordered.Length);
        else
        {
            state.Clear();
            if (input.Settings.Planner != VolumePlannerVariant.Full)
            {
                var reference = Solve(input with { Settings = input.Settings with { Planner = VolumePlannerVariant.Full } }, state);
                return reference with
                {
                    Input = input, Fallback = true,
                    WorkerBytes = GC.GetAllocatedBytesForCurrentThread() - bytes,
                    WorkerMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                    GcMs = (GC.GetTotalPauseDuration() - gc).TotalMilliseconds
                };
            }
        }
        long end = Stopwatch.GetTimestamp();
        editTrace?.Mark("solve-end");
        return new(input, metadata <= PlanMetadataLimit ? target : null, metadata,
            GC.GetAllocatedBytesForCurrentThread() - bytes, Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
            (GC.GetTotalPauseDuration() - gc).TotalMilliseconds, end, topology?.RootsReused ?? 0,
            previous == null || topology == null ? 0 : cut.Leaves.Count - topology.Added.Count,
            topology?.CameraVisits ?? 0, topology?.BalanceVisits ?? 0, faces?.Computed ?? 0,
            faces?.Reused ?? 0, faces?.Retained ?? 0,
            input.ReuseCut && topology == null ? 0 : cut.ReferenceFaceQueries, fallback);

        VolumeCut FullCut() => input.ReuseCut ? input.Basis! :
            new(input.Request.Focus, input.Request.Detail, input.Bounds, input.Coarse, input.Settings);
    }

    private void TickAsync(Request request, int pending, int available, Func<VolumeMesh, bool> uploaded, ref FramePhases phases)
    {
        latestRequest = request;
        if (observedRevision != terrain.EditRevision || aoSources != null && observedOccupancy != terrain.OccupancyRevision)
        {
#if VOLUME_QUALITY_PILOT
            DiscardErrorSamples();
#endif
            AbortAsyncStage();
            observedOccupancy = terrain.OccupancyRevision;
            activeRevision = -1;
            aoSources?.Clear();
            rejectedAo = null;
            grids = [];
            allGridsDirty = true;
            asyncEdits = ImmutableHashSet<VolumeBrick>.Empty;
            observedRevision = terrain.EditRevision;
            rejectedDetail = null;
        }

        bool preview = NeedsPreview(request.Focus);
        if (stage is { } current && !CanUse(current.Cut, current.Request, current.Coarse, request, preview))
            AbortAsyncStage();
        if (installation != null &&
            (installingInput.Revision != terrain.EditRevision || installingInput.Epoch != topologyEpoch))
        {
            AbortAsyncStage();
        }

        var timing = phases.Start();
        if (maintenance == null && installation == null) CompleteGrids();
        long publishedBefore = Published;
        CompleteMeshes(Math.Clamp(available, 0, PublishBudget));
        phases.LodResults.End(timing);

        timing = phases.Start();
        if (phases.VolumeInstallTicks < InstallTarget)
            RunInstallBudget(request, preview, pending, Published == publishedBefore, uploaded, ref phases);
        phases.LodCut.End(timing);

        if (stage is { } target && installation == null && maintenance == null)
        {
            timing = phases.Start();
            if (transaction == null)
            {
                if (target.Groups != null) ScheduleLocalMeshes(target);
                ScheduleGrids(target);
                if (target.Groups == null && target.Missing == 0)
                    ScheduleMeshes(target, ref phases.VolumePlan, phases.Enabled && VolumePlanMetrics.Capture);
            }
            phases.LodSchedule.End(timing);
            if (RetryWithoutAo(target)) return;
            if (target.MeshBytes > MeshBytesLimit)
            {
                if (target.Coarse)
                    throw new InvalidOperationException("The coarse volumetric cut exceeded its mesh budget.");
                rejectedDetail = target.Request;
                BudgetFallbacks++;
                AbortAsyncStage();
            }
        }
    }

    private bool NeedsPreview(SectionCoord focus) => activeCut == null ||
        (InWorld(focus) && !HasCoverageMargin(activeCut, focus));

    private bool InWorld(SectionCoord focus) =>
        focus.Y >= terrain.Bounds.FirstSectionY && focus.Y <= terrain.Bounds.LastSectionY;

    private bool CanUse(VolumeCut cut, Request planned, bool coarse, Request latest, bool preview)
    {
        if (planned == latest) return true;
        if (preview && !coarse) return false;
        // Retain a progressing plan along ordinary movement. In uncovered regions require
        // the destination and its guard to fit, even when a teleport stays in the same root.
        return !InWorld(latest.Focus) ||
            (preview ? HasCoverageMargin(cut, latest.Focus) : cut.At(latest.Focus) != null);
    }

    private void RunInstallBudget(Request request, bool preview, int pending, bool noNewUploads,
        Func<VolumeMesh, bool> uploaded, ref FramePhases phases)
    {
        long begin = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
        var gc = GC.GetTotalPauseDuration();
        long previous = phases.VolumeInstallTicks;
        if (previous == 0) InstallFrames++;
        long deadline = begin + InstallTarget - previous;

        while (Stopwatch.GetTimestamp() < deadline)
        {
            if (maintenance != null)
            {
                if (maintenance.MoveNext()) continue;
                maintenance.Dispose();
                maintenance = null;
                continue;
            }
            if (installation != null)
            {
                if (installation.MoveNext()) continue;
                installation.Dispose();
                installation = null;
                PeakAdoptionLatencyMs = Math.Max(PeakAdoptionLatencyMs,
                    Stopwatch.GetElapsedTime(installingInput.RequestedAt).TotalMilliseconds);
                Report(installingInput, "installed", stageMetadata);
                installingInput = default;
                continue;
            }
            if (transaction != null)
            {
                if (transaction.MoveNext()) continue;
                transaction.Dispose();
                transaction = null;
                continue;
            }
            if (stage is { } ready)
            {
                if (TryStartTransaction(ready, pending, noNewUploads, uploaded)) continue;
                break;
            }
            if (planning is { IsCompleted: true })
            {
                var result = planning.GetAwaiter().GetResult();
                planning = null;
                RecordPlan(result);
                var input = result.Input;
                if (input.Revision != terrain.EditRevision || input.Epoch != topologyEpoch)
                {
                    RejectedPlans++;
                    Report(input, "stale", result.MetadataBytes, result);
                    continue;
                }
                if (result.Target == null)
                {
                    RejectedPlans++;
                    Report(input, "metadata", result.MetadataBytes, result);
                    if (input.Coarse) throw new InvalidOperationException("The coarse plan exceeded its metadata budget.");
                    rejectedDetail = input.Request;
                    BudgetFallbacks++;
                    continue;
                }
                if (!CanUse(result.Target.Cut, input.Request, input.Coarse, request, preview))
                {
                    RejectedPlans++;
                    Report(input, "coverage", result.MetadataBytes, result);
                    continue;
                }
                stage = result.Target;
                PrepareAo(stage);
                Report(input, "ready", result.MetadataBytes, result);
                stageMetadata = result.MetadataBytes;
                installingInput = input;
                groupCursor = 0;
                ActiveGroups = 0;
                PeakBalanceAddedBricks = Math.Max(PeakBalanceAddedBricks, stage.Cut.BalanceAddedBricks);
                installation = Install(stage).GetEnumerator();
                continue;
            }
            if (planning == null && InFlight < WorkLimit && !IsSettled(request.Focus, request.Detail))
            {
                var desired = latestRequest!.Value;
                bool coarse = preview || rejectedDetail == desired;
                var input = new PlanInput(++nextStage, topologyEpoch, terrain.EditRevision, desired, coarse,
                    activeCut, activeCut != null && activeRequest == desired && activeCoarse == coarse &&
                        (aoSources == null || activeSourceAo != null && rejectedAo != desired) &&
                        (settings!.Value.LocalPublication && !coarse || asyncEdits.Count != 0),
                    asyncEdits, allGridsDirty, terrain.Bounds, settings!.Value, Stopwatch.GetTimestamp());
                planning = Task.Run(() => Solve(input, plannerState));
            }
            break;
        }

        long ticks = Stopwatch.GetTimestamp() - begin;
        phases.VolumeInstallTicks += ticks;
        if (previous <= InstallLimit && phases.VolumeInstallTicks > InstallLimit) InstallOverruns++;
        PeakInstallMs = Math.Max(PeakInstallMs, phases.VolumeInstallTicks * 1000d / Stopwatch.Frequency);
        PlannerMainBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
        PlannerMainGcMs += (GC.GetTotalPauseDuration() - gc).TotalMilliseconds;
    }

    private void RecordPlan(PlanResult result)
    {
        PlannerWorkerBytes += result.WorkerBytes;
        PeakWorkerAllocatedBytes = Math.Max(PeakWorkerAllocatedBytes, result.WorkerBytes);
        PlannerWorkerGcMs += result.GcMs;
        PeakWorkerMs = Math.Max(PeakWorkerMs, result.WorkerMs);
        PeakPlanLatencyMs = Math.Max(PeakPlanLatencyMs,
            Stopwatch.GetElapsedTime(result.Input.RequestedAt, result.CompletedAt).TotalMilliseconds);
        PeakPlanningMetadata = Math.Max(PeakPlanningMetadata,
            activeMetadata + Math.Min(result.MetadataBytes, PlanMetadataLimit));
    }

    private void Report(PlanInput input, string outcome, long metadata, PlanResult? result = null)
    {
        long end = result?.CompletedAt ?? Stopwatch.GetTimestamp();
        OnAsyncPlan?.Invoke(new(input.Id, input.Epoch, input.Revision, outcome, input.Coarse,
            Stopwatch.GetElapsedTime(input.RequestedAt, end).TotalMilliseconds, result?.WorkerMs ?? 0,
            result?.WorkerBytes ?? 0, result?.GcMs ?? 0, metadata, result?.ReusedRoots ?? 0,
            result?.ReusedLeaves ?? 0, result?.CameraVisits ?? 0, result?.BalanceVisits ?? 0, result?.FacesComputed ?? 0,
            result?.FacesReused ?? 0, result?.FacesRetained ?? 0, result?.ReferenceFaceQueries ?? 0,
            result?.Fallback ?? false));
    }

    private IEnumerable<int> Install(Stage target)
    {
        // Grid completions from a previous stage may only be discarded while installing.
        foreach (var brick in target.Ordered)
        {
            if (!grids.ContainsKey(brick)) target.Missing++;
            yield return 0;
        }
        if (target.Groups is { } groups)
        {
            target.MeshBytes = activeMeshBytes;
            foreach (var group in groups)
                foreach (var brick in group.Before)
                {
                    target.MeshBytes -= (long)active[brick].Vertices * VertexBytes;
                    yield return 0;
                }
        }
        else if (target.Ordered.Length != target.Cut.Leaves.Count)
            foreach (var (brick, entry) in active)
            {
                if (target.Cut.Leaves.Contains(brick) && !target.NeighborKeys.ContainsKey(brick))
                    target.Add(brick, entry);
                yield return 0;
            }
        if (!installingInput.ReuseCut)
            foreach (var step in PruneAsync()) yield return step;
    }

    private IEnumerable<int> PruneAsync()
    {
        // Dictionary.Remove preserves this enumerator. No new grid work is scheduled during maintenance.
        var cache = grids;
        foreach (var brick in cache.Keys)
        {
            if (!active.ContainsKey(brick) && stage?.Cut.Leaves.Contains(brick) != true)
                cache.Remove(brick);
            yield return 0;
        }
    }

    private void AbortAsyncStage()
    {
        if (stage is not { } canceled) return;
        if (installation != null)
        {
            RejectedPlans++;
            Report(installingInput, "installation_canceled", stageMetadata);
        }
        installation?.Dispose();
        installation = null;
        installingInput = default;
        transaction?.Dispose();
        transaction = null;
        if (canceled.GroupsCommitted != 0) activeRequest = null;
        PlansCanceled++;
        stage = null;
        stageMetadata = 0;
        var previous = maintenance;
        maintenance = RetireAsync(canceled.Entries, previous).GetEnumerator();
    }

    private IEnumerable<int> RetireAsync(IReadOnlyDictionary<VolumeBrick, Entry> old, IEnumerator<int>? previous = null)
    {
        if (previous != null)
            using (previous)
                while (previous.MoveNext()) yield return 0;
        foreach (var (brick, entry) in old)
        {
            if (entry.Vertices != 0 && (!active.TryGetValue(brick, out var keep) || keep.Mesh != entry.Mesh))
                publish(entry.Mesh, []);
            yield return 0;
        }
        foreach (var step in PruneAsync()) yield return step;
    }

    private IEnumerator<int>? transaction;

    private bool TryStartTransaction(Stage target, int pending, bool noNewUploads, Func<VolumeMesh, bool> uploaded)
    {
        if (target.AoOverflow || target.Revision != terrain.EditRevision || target.MeshBytes > MeshBytesLimit) return false;
        if (target.Groups is { } groups)
        {
            int scans = Math.Min(groups.Length, 8);
            while (scans-- > 0)
            {
                var group = groups[groupCursor];
                groupCursor = (groupCursor + 1) % groups.Length;
                if (group.Committed || group.Remaining != 0 || group.BlockedTopology == topologyEpoch ||
                    group.CheckedFrame == InstallFrames) continue;
                group.CheckedFrame = InstallFrames;
                // Upload acknowledgement is cached by the renderer. Avoid restarting a full scan on each tick.
                transaction = PrepareTransaction(target, group, uploaded).GetEnumerator();
                return true;
            }
            if (target.GroupsCommitted == groups.Length)
            {
                FinishAsync(target);
                return false;
            }
        }
        int expected = target.Groups == null ? target.Cut.Leaves.Count : target.Ordered.Length;
        if (target.Entries.Count != expected || pending != 0 || !noNewUploads)
            return false;
        transaction = PrepareTransaction(target, null, uploaded).GetEnumerator();
        return true;
    }

    private IEnumerable<int> PrepareTransaction(Stage target, VolumePublication? group, Func<VolumeMesh, bool> uploaded)
    {
        long epoch = topologyEpoch;
        IReadOnlyDictionary<VolumeBrick, Entry> next = target.Entries;
        VolumeCut cut = target.Cut;
        long nextBytes = target.MeshBytes;
        IReadOnlyDictionary<VolumeBrick, Entry> previous = active;
        var previousCut = activeCut;
        var branches = activeBranches;
        var dirty = asyncEdits;
        if (target.Groups != null)
        {
            var draft = ((VolumePublicationIndex<Entry>)active).Fork();
            branches = activeBranches?.Fork();
            bool shapeChanges = false;
            nextBytes = activeMeshBytes;
            IEnumerable<VolumePublication> applying = group != null ? [group] :
                target.Groups.Where(candidate => !candidate.Committed);
            foreach (var applyingGroup in applying)
            {
                foreach (var brick in applyingGroup.Before)
                {
                    nextBytes -= (long)active[brick].Vertices * VertexBytes;
                    if (!target.GroupByBrick.TryGetValue(brick, out var replacement) || replacement != applyingGroup)
                    {
                        draft.Remove(brick);
                        ChangeBranches(brick, -1, branches!);
                        shapeChanges = true;
                    }
                    yield return 0;
                }
                foreach (var brick in applyingGroup.After)
                {
                    var entry = target.Entries[brick];
                    if (!Ready(entry, uploaded)) yield break;
                    if (!active.ContainsKey(brick))
                    {
                        ChangeBranches(brick, 1, branches!);
                        shapeChanges = true;
                    }
                    draft.Set(brick, entry);
                    dirty = dirty.Remove(brick);
                    nextBytes += (long)entry.Vertices * VertexBytes;
                    yield return 0;
                }
            }
            if (nextBytes > MeshBytesLimit || draft.Count > VolumeCut.MaxBricks)
            {
                if (group != null) group.BlockedTopology = topologyEpoch;
                yield break;
            }
            next = draft;
            if (group != null && target.GroupsCommitted + 1 < target.Groups.Length)
                cut = shapeChanges ? new(draft.KeySet, branches!, terrain.Bounds) : activeCut!;
        }
        else
        {
            var draft = new VolumePublicationIndex<Entry>();
            branches = settings is { LocalPublication: true } ? new() : null;
            foreach (var (brick, entry) in next)
            {
                draft.Set(brick, entry);
                if (branches != null) ChangeBranches(brick, 1, branches);
                yield return 0;
            }
            next = draft;
        }

        var draw = new PagedVolumeDraw();
        int[] byLevel = new int[PeakActiveByLevel.Length];
        foreach (var (brick, entry) in next)
        {
            if (target.Groups == null && !Ready(entry, uploaded)) yield break;
            if (entry.Vertices != 0)
            {
                draw.Add(entry.Mesh);
            }
            byLevel[brick.Level]++;
            yield return 0;
        }
        if (target.Revision != terrain.EditRevision || epoch != topologyEpoch || stage != target ||
            target.SourceAo != null && target.AoRevision != terrain.OccupancyRevision)
            yield break;

        active = next;
        if (next is VolumePublicationIndex<Entry> index) index.Seal();
        branches?.Seal();
        activeBranches = branches;
        asyncEdits = dirty;
        activeCut = cut;
        activeMeshBytes = nextBytes;
        DrawList = DrawList with { Volumes = draw };
        Voxelith.Benchmarks.EditChain.Current?.Mark("published");
        topologyEpoch++;
        activeMetadata = 512L * next.Count;
        PeakPlanningMetadata = Math.Max(PeakPlanningMetadata, activeMetadata + stageMetadata + 512L * previous.Count);
        PeakActiveMeshBytes = Math.Max(PeakActiveMeshBytes, nextBytes);
        for (int level = 0; level < byLevel.Length; level++)
            PeakActiveByLevel[level] = Math.Max(PeakActiveByLevel[level], byLevel[level]);
        ActiveGroups++;
        GroupPublications++;
        if (group != null)
        {
            group.Committed = true;
            target.GroupsCommitted++;
        }
        bool complete = group == null || target.GroupsCommitted == target.Groups!.Length;
        bool prune = complete && !ReferenceEquals(cut, previousCut);
        if (complete) FinishAsync(target);
        maintenance = (group == null ? RetireAsync(previous) : RetireGroup(previous, group, prune)).GetEnumerator();
    }

    private static void ChangeBranches(VolumeBrick brick, int delta, VolumePublicationIndex<int> branches)
    {
        for (int level = brick.Level + 1; level <= VolumeLodSettings.ExtendedRootLevel; level++)
        {
            var parent = VolumeBrick.At(brick.First, level);
            int count = (branches.TryGetValue(parent, out int current) ? current : 0) + delta;
            if (count == 0) branches.Remove(parent);
            else branches.Set(parent, count);
        }
    }

    private IEnumerable<int> RetireGroup(IReadOnlyDictionary<VolumeBrick, Entry> previous, VolumePublication group, bool prune)
    {
        foreach (var brick in group.Before)
        {
            var entry = previous[brick];
            if (entry.Vertices != 0 && (!active.TryGetValue(brick, out var keep) || keep.Mesh != entry.Mesh))
                publish(entry.Mesh, []);
            yield return 0;
        }
        if (prune)
            foreach (var step in PruneAsync()) yield return step;
    }

    private bool Ready(Entry entry, Func<VolumeMesh, bool> uploaded)
    {
        if (entry.Vertices != 0 && !uploaded(entry.Mesh)) return false;
        if (!IsCurrent(entry.Grid)) return false;
        foreach (var side in entry.Neighbors)
            foreach (var neighbor in side)
                if (!IsCurrent(neighbor)) return false;
        return true;
    }

    private bool IsCurrent(VolumeGrid snapshot) =>
        grids.TryGetValue(snapshot.Brick, out var grid) && ReferenceEquals(snapshot, grid);

    private void FinishAsync(Stage target)
    {
        Finish(target);
        stageMetadata = 0;
        asyncEdits = ImmutableHashSet<VolumeBrick>.Empty;
        allGridsDirty = false;
    }

    private sealed class PagedVolumeDraw : IReadOnlyList<VolumeMesh>
    {
        private const int Page = 128;
        private readonly List<VolumeMesh[]> pages = [];
        public int Count { get; private set; }
        public VolumeMesh this[int index] => pages[index / Page][index % Page];

        public void Add(VolumeMesh mesh)
        {
            if (Count % Page == 0) pages.Add(new VolumeMesh[Page]);
            pages[Count / Page][Count % Page] = mesh;
            Count++;
        }

        public IEnumerator<VolumeMesh> GetEnumerator()
        {
            for (int index = 0; index < Count; index++) yield return this[index];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static bool VerifyWorkerPlan(VolumeCut basis, SectionCoord focus, SectionBox detail, WorldBounds bounds,
        VolumeLodSettings settings, ImmutableHashSet<VolumeBrick> dirty)
    {
        var expected = new VolumeCut(focus, detail, bounds, false, settings);
        var groups = settings.LocalPublication
            ? VolumePublication.Plan(basis, expected, dirty.Where(expected.Leaves.Contains), focus) : null;
        var input = new PlanInput(1, 1, 1, new(focus, detail), false, basis, false, dirty, false, bounds, settings, 0);
        var plan = Task.Run(() => Solve(input, new())).GetAwaiter().GetResult().Target!;
        if (!expected.Leaves.SetEquals(plan.Cut.Leaves) || (groups == null) != (plan.Groups == null))
            return false;
        if (groups != null && (groups.Length != plan.Groups!.Length ||
            groups.Zip(plan.Groups).Any(pair => !pair.First.Before.SequenceEqual(pair.Second.Before) ||
                !pair.First.After.SequenceEqual(pair.Second.After))))
            return false;
        foreach (var brick in plan.Ordered)
        {
            var sides = expected.Neighbors(brick);
            if (plan.CompactNeighbors is { } compact)
            {
                for (int side = 0; side < sides.Length; side++)
                    if (!compact[brick].Face(side).SequenceEqual(sides[side])) return false;
            }
            else if (!sides.Zip(plan.NeighborKeys[brick]).All(pair => pair.First.SequenceEqual(pair.Second)))
                return false;
        }
        return true;
    }
}
