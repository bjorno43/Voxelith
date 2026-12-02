using System.Numerics;
using Voxelith.Graphics;

namespace Voxelith.World;

internal enum StreamingStage { Reference, Detail, Lod, Batched }

internal sealed class StreamingPump
{
    private const int PendingLimit = 64;
    private const int NearPublishBudget = 12;
    private FramePhases phases;
    private int nearUpdates, lodUpdates;
    private PhaseMeasurement workload;
    private (VolumeLodStreamer Lod, VulkanRenderer Renderer, SectionCoord Focus, SectionBox Refinement, bool Profile)? renderVolume;

    public void Update(Vector3 eye, TerrainStreamer near, LodStreamer lod, VulkanRenderer renderer, bool trace, bool profile)
    {
        phases.Enabled = trace;
        var start = profile ? FramePhases.StartMeasured() : default;
        int available = Math.Max(0, PendingLimit - renderer.PendingMeshCount);
        int nearPublished = near.Tick(eye, ref phases, Math.Min(NearPublishBudget, available));
        nearUpdates += nearPublished;
        lodUpdates += lod.Tick(eye, available - nearPublished, near.DetailRadius, ref phases, refreshCut: false);
        workload.End(start);
    }

    public void Update(Vector3 eye, SectionStreamer near, VulkanRenderer renderer, bool trace, bool profile,
        VolumeLodStreamer? volumeLod = null)
    {
        phases.Enabled = trace;
        var start = profile ? FramePhases.StartMeasured() : default;
        int available = Math.Max(0, PendingLimit - renderer.PendingMeshCount);
        nearUpdates += near.Tick(eye, ref phases, available);
        if (volumeLod != null)
        {
            if (volumeLod.UsesAsyncPlanning)
                renderVolume = (volumeLod, renderer, near.Focus, near.RefinementBox, profile);
            volumeLod.Tick(near.Focus, near.RefinementBox, renderer.PendingMeshCount,
                Math.Max(0, PendingLimit - renderer.PendingMeshCount), renderer.HasVolumeMesh, ref phases);
        }
        workload.End(start);
    }

    public StreamingBatch Take(bool trace)
    {
        phases.Enabled = trace;
        if (renderVolume is { } pulse && pulse.Lod.HasRenderWork)
        {
            var start = pulse.Profile ? FramePhases.StartMeasured() : default;
            pulse.Lod.Tick(pulse.Focus, pulse.Refinement, pulse.Renderer.PendingMeshCount,
                Math.Max(0, PendingLimit - pulse.Renderer.PendingMeshCount), pulse.Renderer.HasVolumeMesh, ref phases);
            workload.End(start);
        }
        var result = new StreamingBatch(phases, nearUpdates, lodUpdates, workload);
        phases = default;
        nearUpdates = lodUpdates = 0;
        workload = default;
        return result;
    }
}

internal readonly record struct StreamingBatch(FramePhases Phases, int NearUpdates, int LodUpdates, PhaseMeasurement Workload);
