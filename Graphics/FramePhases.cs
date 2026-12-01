using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Voxelith.Graphics;

internal readonly record struct PhaseStart(long Ticks, long Allocated);

internal struct PhaseMeasurement
{
    private long ticks;
    public long Bytes { get; private set; }
    public readonly double Ms => ticks * (1000.0 / Stopwatch.Frequency);

    public void End(PhaseStart start)
    {
        if (start.Ticks == 0)
            return;
        ticks += Stopwatch.GetTimestamp() - start.Ticks;
        Bytes += GC.GetAllocatedBytesForCurrentThread() - start.Allocated;
    }
}

internal struct FramePhases(bool enabled)
{
    public bool Enabled = enabled;
    public PhaseMeasurement StreamWindow, NearSchedule, NearResults, LodPlan, LodCut, LodSchedule, LodResults;
    public PhaseMeasurement MeshUpload, BufferManagement, BufferGrowth, Record, Submit, Swapchain;
    public PhaseMeasurement ArenaCreate, ArenaAllocate, ArenaCopy, ArenaRetire, ArenaTransferRecord;
    public double? PreviousArenaGpuMs, PreviousArenaFenceMs;
    public ulong ArenaBeforeBytes, ArenaAfterBytes, ArenaTransferBytes;
    public uint ArenaSourceMemoryFlags, ArenaDestinationMemoryFlags;
    public PhaseMeasurement MetricsReadback, OverlayPrepare, OverlayRecord;
    public PhaseMeasurement StateSample, OverlaySample;
    public PhaseMeasurement WindowBuild, WindowEvict, WindowOrder, LodBuildTree, LodPrune, LodOrder;
    public int LodPlanned, LodRetained;
    public VolumePlanMetrics VolumePlan;
    public long VolumeInstallTicks;
    public readonly PhaseStart Start() => Enabled ? StartMeasured() : default;
    public static PhaseStart StartMeasured() => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());

    public static void WriteHeader(TextWriter writer)
    {
        foreach (string name in new[] { "stream_window", "near_schedule", "near_results", "lod_plan", "lod_cut", "lod_schedule",
                     "lod_results", "mesh_upload", "buffer_management", "buffer_growth", "arena_create", "arena_allocate",
                     "arena_copy", "arena_retire", "arena_transfer_record", "vk_record", "vk_submit", "swapchain",
                     "metrics_readback", "overlay_prepare", "overlay_record", "state_sample", "overlay_sample",
                     "window_build", "window_evict", "window_order", "lod_build_tree", "lod_prune", "lod_order" })
            writer.Write($",{name}_ms,{name}_alloc_bytes");
        writer.Write(",arena_before_bytes,arena_after_bytes,arena_transfer_bytes,previous_arena_gpu_ms,previous_arena_fence_ms,arena_source_memory_flags,arena_destination_memory_flags,lod_planned,lod_retained");
    }

    public readonly void Append(StringBuilder line)
    {
        WriteMeasurement(StreamWindow); WriteMeasurement(NearSchedule); WriteMeasurement(NearResults);
        WriteMeasurement(LodPlan); WriteMeasurement(LodCut); WriteMeasurement(LodSchedule); WriteMeasurement(LodResults);
        WriteMeasurement(MeshUpload); WriteMeasurement(BufferManagement); WriteMeasurement(BufferGrowth);
        WriteMeasurement(ArenaCreate); WriteMeasurement(ArenaAllocate); WriteMeasurement(ArenaCopy); WriteMeasurement(ArenaRetire);
        WriteMeasurement(ArenaTransferRecord);
        WriteMeasurement(Record); WriteMeasurement(Submit); WriteMeasurement(Swapchain);
        WriteMeasurement(MetricsReadback); WriteMeasurement(OverlayPrepare); WriteMeasurement(OverlayRecord);
        WriteMeasurement(StateSample); WriteMeasurement(OverlaySample);
        WriteMeasurement(WindowBuild); WriteMeasurement(WindowEvict); WriteMeasurement(WindowOrder);
        WriteMeasurement(LodBuildTree); WriteMeasurement(LodPrune); WriteMeasurement(LodOrder);
        line.Append(CultureInfo.InvariantCulture, $",{ArenaBeforeBytes},{ArenaAfterBytes},{ArenaTransferBytes},{PreviousArenaGpuMs:F6},{PreviousArenaFenceMs:F6},{ArenaSourceMemoryFlags},{ArenaDestinationMemoryFlags},{LodPlanned},{LodRetained}");

        void WriteMeasurement(PhaseMeasurement phase) => line.Append(CultureInfo.InvariantCulture, $",{phase.Ms:F6},{phase.Bytes}");
    }
}
