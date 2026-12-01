using System.Globalization;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class PublicationTrace
{
    private readonly List<Sample> samples = [];
    private readonly List<PlanSample> plans = [];
    private readonly List<VolumeLodStreamer.AsyncPlanEvent> asynchronousPlans = [];
    private DrawTiming previous;
    private FramePhases previousPhases;
    private double previousDrawMs;
    private TimeSpan gcPause = GC.GetTotalPauseDuration();
    public void RecordAsyncPlan(VolumeLodStreamer.AsyncPlanEvent plan) => asynchronousPlans.Add(plan);
    private readonly record struct PlanSample(string Phase, double Seconds, double FrameMs,
        long Started, long Canceled, VolumePlanMetrics Metrics);

    private readonly record struct Sample(string Phase, double Seconds, double FrameMs, double StreamingMs,
        double PlanMs, double CutMs, double ScheduleMs, double ResultsMs, double PreviousDrawMs,
        double PreviousFenceMs, double PreviousUploadMs, double PreviousAcquireMs, double PreviousRecordSubmitMs,
        double PreviousPresentMs, double PreviousArenaCreateMs, double PreviousArenaCopyMs, double GcPauseMs,
        double PlanInstallMs, long PlanBytes,
        int ActiveGroups, int WaitingGroups, ulong ActiveMeshBytes, ulong StagedMeshBytes, ulong ArenaBytes,
        ulong ArenaHoles, ulong ArenaFree, ulong ArenaLargestFree, int ArenaRanges)
    {
        public double Fragmentation => ArenaFree == 0 ? 0 : 1 - ArenaLargestFree / (double)ArenaFree;
        public double OtherMs => Math.Max(0, FrameMs - PreviousDrawMs - StreamingMs);
    }

    public void Add(string phase, double elapsed, double frameMs, VulkanRenderer renderer, VolumeLodStreamer? lod,
        ulong activeBytes, double streamingMs, DrawTiming timing, FramePhases phases, double drawMs)
    {
        var arena = renderer.MeasureArenaFree();
        var pause = GC.GetTotalPauseDuration();
        samples.Add(new(phase, elapsed, frameMs, streamingMs, phases.LodPlan.Ms, phases.LodCut.Ms,
            phases.LodSchedule.Ms, phases.LodResults.Ms, previousDrawMs, previous.FenceMs, previous.UploadMs,
            previous.AcquireMs, previous.RecordAndSubmitMs, previous.PresentMs, previousPhases.ArenaCreate.Ms,
            previousPhases.ArenaCopy.Ms, (pause - gcPause).TotalMilliseconds,
            phases.VolumeInstallTicks * 1000d / System.Diagnostics.Stopwatch.Frequency, phases.LodPlan.Bytes,
            lod?.ActiveGroups ?? 0,
            lod?.WaitingGroups ?? 0, activeBytes, renderer.MeshMemoryBytes - activeBytes, renderer.TerrainArenaBytes,
            arena.Holes, arena.Free, arena.LargestFree, arena.Ranges));
        previous = timing;
        previousPhases = phases;
        previousDrawMs = drawMs;
        gcPause = pause;
        if (lod != null && VolumePlanMetrics.Capture &&
            (phases.VolumePlan.Plans > 0 || phases.VolumePlan.ScheduledNeighborQueries > 0))
            plans.Add(new(phase, elapsed, frameMs, lod.PlansStarted, lod.PlansCanceled, phases.VolumePlan));
    }

    public object Save(string path, VolumeLodStreamer? lod)
    {
        if (plans.Count != 0) WritePlans(path);
        if (asynchronousPlans.Count != 0)
        {
            using var sidecar = new StreamWriter(Path.Combine(path, "async-plans.csv"));
            sidecar.WriteLine("id,topology_epoch,edit_revision,outcome,coarse,latency_ms,worker_ms,allocated_bytes,gc_ms,estimated_metadata_bytes,roots_reused,leaves_reused,camera_visits,balance_visits,faces_computed,faces_reused,faces_retained,reference_face_queries,fallback");
            foreach (var plan in asynchronousPlans)
                sidecar.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{plan.Id},{plan.Epoch},{plan.EditRevision},{plan.Outcome},{plan.Coarse},{plan.LatencyMs:F6},{plan.WorkerMs:F6},{plan.AllocatedBytes},{plan.GcMs:F6},{plan.MetadataBytes},{plan.ReusedRoots},{plan.ReusedLeaves},{plan.CameraVisits},{plan.BalanceVisits},{plan.FacesComputed},{plan.FacesReused},{plan.FacesRetained},{plan.ReferenceFaceQueries},{plan.Fallback}"));
        }
        using var csv = new StreamWriter(Path.Combine(path, "publication.csv"));
        csv.WriteLine("phase,seconds,frame_ms,streaming_ms,lod_plan_ms,lod_cut_ms,lod_schedule_ms,lod_results_ms," +
            "previous_draw_ms,previous_fence_ms,previous_upload_ms,previous_acquire_ms,previous_record_submit_ms," +
            "previous_present_ms,previous_arena_create_ms,previous_arena_copy_ms,gc_pause_delta_ms,other_ms,plan_install_ms,plan_bytes," +
            "active_groups,waiting_groups,active_mesh_bytes,staged_mesh_bytes,arena_bytes,arena_holes,arena_free," +
            "arena_largest_free,arena_free_ranges,arena_external_fragmentation");
        foreach (var s in samples)
            csv.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{s.Phase},{s.Seconds:F6},{s.FrameMs:F6},{s.StreamingMs:F6},{s.PlanMs:F6},{s.CutMs:F6},{s.ScheduleMs:F6},{s.ResultsMs:F6},{s.PreviousDrawMs:F6},{s.PreviousFenceMs:F6},{s.PreviousUploadMs:F6},{s.PreviousAcquireMs:F6},{s.PreviousRecordSubmitMs:F6},{s.PreviousPresentMs:F6},{s.PreviousArenaCreateMs:F6},{s.PreviousArenaCopyMs:F6},{s.GcPauseMs:F6},{s.OtherMs:F6},{s.PlanInstallMs:F6},{s.PlanBytes},{s.ActiveGroups},{s.WaitingGroups},{s.ActiveMeshBytes},{s.StagedMeshBytes},{s.ArenaBytes},{s.ArenaHoles},{s.ArenaFree},{s.ArenaLargestFree},{s.ArenaRanges},{s.Fragmentation:F6}"));
        return new
        {
            GroupsPublished = lod?.GroupPublications,
            PlansStarted = lod?.PlansStarted, PlansCanceled = lod?.PlansCanceled,
            PlansRejected = lod?.RejectedPlans,
            InstallFrames = lod?.InstallFrames, InstallOverruns = lod?.InstallOverruns,
            PeakInstallMs = lod?.PeakInstallMs, PeakWorkerMs = lod?.PeakWorkerMs,
            PeakPlanLatencyMs = lod?.PeakPlanLatencyMs, PeakAdoptionLatencyMs = lod?.PeakAdoptionLatencyMs,
            PlannerMainBytes = lod?.PlannerMainBytes, PlannerWorkerBytes = lod?.PlannerWorkerBytes,
            PlannerMainGcMs = lod?.PlannerMainGcMs, PlannerWorkerGcMs = lod?.PlannerWorkerGcMs,
            PeakPlanningMetadataEstimateBytes = lod?.PeakPlanningMetadata,
            PeakWorkerAllocatedBytes = lod?.PeakWorkerAllocatedBytes,
            SyncPlanAllocatedBytes = samples.Sum(s => s.PlanBytes),
            SyncPlanFrameGcMs = samples.Where(s => s.PlanMs > 0).Sum(s => s.GcPauseMs),
            FlightFramesOver16_67WithPlanning = samples.Count(s => s.Phase == "flight" && s.FrameMs > 16.67 &&
                (s.PlanMs > 0 || s.PlanInstallMs > 1)),
            PeakActiveGroups = samples.Max(s => s.ActiveGroups), PeakWaitingGroups = samples.Max(s => s.WaitingGroups),
            PeakActiveMeshBytes = samples.Max(s => s.ActiveMeshBytes), PeakStagedMeshBytes = samples.Max(s => s.StagedMeshBytes),
            PeakArenaHolesBytes = samples.Max(s => s.ArenaHoles), PeakArenaFreeRanges = samples.Max(s => s.ArenaRanges),
            PeakArenaExternalFragmentation = samples.Max(s => s.Fragmentation),
            SlowestFlightFrames = samples.Where(s => s.Phase == "flight").OrderByDescending(s => s.FrameMs).Take(5).ToArray()
        };
    }

    private void WritePlans(string path)
    {
        using var csv = new StreamWriter(Path.Combine(path, "planning.csv"));
        csv.Write("phase,seconds,frame_ms,plans_started,plans_canceled,plans,roots,initial_leaves,final_leaves," +
            "balance_passes,balance_face_queries,graph_neighbor_queries,planned_neighbor_queries,scheduled_neighbor_queries," +
            "retained_leaves,cached_work,work");
        foreach (var name in new[] { "total", "candidates", "refinement", "balance", "membership", "dependencies",
                     "graph_neighbors", "planned_neighbors", "scheduled_neighbors", "groups", "prepare" })
            csv.Write($",{name}_ms,{name}_bytes,{name}_gc_ms");
        csv.WriteLine();
        foreach (var row in plans)
        {
            var m = row.Metrics;
            csv.Write(string.Create(CultureInfo.InvariantCulture,
                $"{row.Phase},{row.Seconds:F6},{row.FrameMs:F6},{row.Started},{row.Canceled},{m.Plans},{m.Roots},{m.InitialLeaves},{m.FinalLeaves},{m.BalancePasses},{m.BalanceFaceQueries},{m.GraphNeighborQueries},{m.PlannedNeighborQueries},{m.ScheduledNeighborQueries},{m.RetainedLeaves},{m.CachedWork},{m.Work}"));
            foreach (var phase in new[] { m.Total, m.Candidates, m.Refinement, m.Balance, m.Membership, m.Dependencies,
                         m.GraphNeighbors, m.PlannedNeighbors, m.ScheduledNeighbors, m.Groups, m.Prepare })
                csv.Write(string.Create(CultureInfo.InvariantCulture, $",{phase.Ms:F6},{phase.Bytes},{phase.GcMs:F6}"));
            csv.WriteLine();
        }
    }
}
