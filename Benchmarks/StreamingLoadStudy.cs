using System.Diagnostics;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class StreamingLoadStudy
{
    public StreamingWorkTiming Generation { get; } = new();
    public StreamingWorkTiming Meshing { get; } = new();
    public StreamingWorkTiming LodBuild { get; } = new();

    public LoadPhase Begin(int residents) => new(residents, Generation.Read(), Meshing.Read(), LodBuild.Read());

    public sealed class LoadPhase(int startResidents, WorkTotals genStart, WorkTotals meshStart, WorkTotals lodStart)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private int frames, detailsPublished, lodPublished, meshChanges, framesWithMeshReady;
        private double? fullResidents, detailSettled;
        private double nearScheduleMs, lodScheduleMs, nearPublishMs, lodPublishMs, meshUploadMs, bufferMs, fenceMs, acquireMs, presentMs;
        private double generationSlots, meshSlots, lodSlots, previousMs;

        public bool Observe(int residents, TerrainStreamer near, LodStreamer lod, int detailUpdates, int lodUpdates,
            DrawTiming draw, in FramePhases phases)
        {
            frames++;
            detailsPublished += detailUpdates;
            lodPublished += lodUpdates;
            meshChanges += draw.UploadedMeshes;
            if (near.ReadyUploads + lod.ReadyUploads > 0)
                framesWithMeshReady++;
            nearScheduleMs += phases.NearSchedule.Ms;
            lodScheduleMs += phases.LodSchedule.Ms;
            nearPublishMs += phases.NearResults.Ms;
            lodPublishMs += phases.LodResults.Ms;
            meshUploadMs += phases.MeshUpload.Ms;
            bufferMs += phases.BufferManagement.Ms;
            fenceMs += draw.FenceMs;
            acquireMs += draw.AcquireMs;
            presentMs += draw.PresentMs;

            double ms = clock.Elapsed.TotalMilliseconds;
            double frameMs = ms - previousMs;
            previousMs = ms;
            generationSlots += frameMs * near.GenerationJobs;
            meshSlots += frameMs * near.MeshJobs;
            lodSlots += frameMs * lod.InFlight;
            if (residents == near.ResidentLimit)
                fullResidents ??= ms / 1000;
            if (near.IsSettled)
                detailSettled ??= ms / 1000;
            return detailSettled.HasValue && lod.IsSettled;
        }

        public object Read(StreamingLoadStudy study) => new
        {
            StartResidents = startResidents, Frames = frames, SecondsToFullResidents = fullResidents,
            SecondsToDetailSettled = detailSettled, SecondsToDetailAndLodSettled = previousMs / 1000,
            DetailsPublished = detailsPublished, LodPublished = lodPublished, MeshChanges = meshChanges,
            FramesWithMeshReadyAfterTick = framesWithMeshReady,
            Generation = study.Generation.Read().Since(genStart), Meshing = study.Meshing.Read().Since(meshStart),
            LodBuild = study.LodBuild.Read().Since(lodStart),
            MeanGenerationJobsInFlight = generationSlots / previousMs,
            MeanMeshJobsInFlight = meshSlots / previousMs, MeanLodJobsInFlight = lodSlots / previousMs,
            NearScheduleMs = nearScheduleMs, LodScheduleMs = lodScheduleMs, NearPublishMs = nearPublishMs,
            LodPublishMs = lodPublishMs, MeshUploadMs = meshUploadMs, BufferManagementMs = bufferMs,
            FenceMs = fenceMs, AcquireMs = acquireMs, PresentMs = presentMs
        };
    }
}
