using System.Globalization;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class PublicationTrace
{
    private readonly List<Sample> samples = [];
    private DrawTiming previous;
    private FramePhases previousPhases;
    private double previousDrawMs;
    private TimeSpan gcPause = GC.GetTotalPauseDuration();

    private readonly record struct Sample(string Phase, double Seconds, double FrameMs, double StreamingMs,
        double PlanMs, double CutMs, double ScheduleMs, double ResultsMs, double PreviousDrawMs,
        double PreviousFenceMs, double PreviousUploadMs, double PreviousAcquireMs, double PreviousRecordSubmitMs,
        double PreviousPresentMs, double PreviousArenaCreateMs, double PreviousArenaCopyMs, double GcPauseMs,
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
            previousPhases.ArenaCopy.Ms, (pause - gcPause).TotalMilliseconds, lod?.ActiveGroups ?? 0,
            lod?.WaitingGroups ?? 0, activeBytes, renderer.MeshMemoryBytes - activeBytes, renderer.TerrainArenaBytes,
            arena.Holes, arena.Free, arena.LargestFree, arena.Ranges));
        previous = timing;
        previousPhases = phases;
        previousDrawMs = drawMs;
        gcPause = pause;
    }

    public object Save(string path, VolumeLodStreamer? lod)
    {
        using var csv = new StreamWriter(Path.Combine(path, "publication.csv"));
        csv.WriteLine("phase,seconds,frame_ms,streaming_ms,lod_plan_ms,lod_cut_ms,lod_schedule_ms,lod_results_ms," +
            "previous_draw_ms,previous_fence_ms,previous_upload_ms,previous_acquire_ms,previous_record_submit_ms," +
            "previous_present_ms,previous_arena_create_ms,previous_arena_copy_ms,gc_pause_delta_ms,other_ms," +
            "active_groups,waiting_groups,active_mesh_bytes,staged_mesh_bytes,arena_bytes,arena_holes,arena_free," +
            "arena_largest_free,arena_free_ranges,arena_external_fragmentation");
        foreach (var s in samples)
            csv.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{s.Phase},{s.Seconds:F6},{s.FrameMs:F6},{s.StreamingMs:F6},{s.PlanMs:F6},{s.CutMs:F6},{s.ScheduleMs:F6},{s.ResultsMs:F6},{s.PreviousDrawMs:F6},{s.PreviousFenceMs:F6},{s.PreviousUploadMs:F6},{s.PreviousAcquireMs:F6},{s.PreviousRecordSubmitMs:F6},{s.PreviousPresentMs:F6},{s.PreviousArenaCreateMs:F6},{s.PreviousArenaCopyMs:F6},{s.GcPauseMs:F6},{s.OtherMs:F6},{s.ActiveGroups},{s.WaitingGroups},{s.ActiveMeshBytes},{s.StagedMeshBytes},{s.ArenaBytes},{s.ArenaHoles},{s.ArenaFree},{s.ArenaLargestFree},{s.ArenaRanges},{s.Fragmentation:F6}"));
        return new
        {
            GroupsPublished = lod?.GroupPublications,
            PeakActiveGroups = samples.Max(s => s.ActiveGroups), PeakWaitingGroups = samples.Max(s => s.WaitingGroups),
            PeakActiveMeshBytes = samples.Max(s => s.ActiveMeshBytes), PeakStagedMeshBytes = samples.Max(s => s.StagedMeshBytes),
            PeakArenaHolesBytes = samples.Max(s => s.ArenaHoles), PeakArenaFreeRanges = samples.Max(s => s.ArenaRanges),
            PeakArenaExternalFragmentation = samples.Max(s => s.Fragmentation),
            SlowestFlightFrames = samples.Where(s => s.Phase == "flight").OrderByDescending(s => s.FrameMs).Take(5).ToArray()
        };
    }
}
