using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class StreamingBenchmark(int seed)
{
    private const int FlightFrames = 480;
    private const int HoldFrames = 180;
    private const int LegFrames = FlightFrames + HoldFrames;
    private static readonly float[] Stops = [48, -64, 144, -64, 48];
    private static readonly Vector3 ViewDirection = new(.1f, -.55f, -.85f);
    private readonly Sample[] samples = new Sample[(Stops.Length - 1) * LegFrames];
    private int count;
    private bool measuring;
    private Cell editedCell;
    private MaterialHandle originalMaterial;

    private readonly record struct Sample(long Start, Vector3 Eye, string Action, int Residents,
        int Meshes, ulong MeshBytes, int Jobs, int Uploads, double StreamMs, double UploadMs,
        double FrameMs = 0, double? GpuMs = null);

    public bool Draw(Terrain terrain, TerrainStreamer streamer, VulkanRenderer renderer)
    {
        long start = Stopwatch.GetTimestamp();
        if (count == samples.Length)
        {
            CompleteSample(count - 1, start, renderer.FinishGpuTiming());
            WriteResults(renderer);
            return true;
        }

        int leg = count / LegFrames;
        int frame = count % LegFrames;
        float progress = Math.Min(1, frame / (FlightFrames - 1f));
        var eye = new Vector3(measuring ? float.Lerp(Stops[leg], Stops[leg + 1], progress) : Stops[0], 42, 48);
        string action = measuring && frame == FlightFrames + HoldFrames - 1
            ? RunCheckpoint(terrain, streamer, leg)
            : "";

        long streamingStart = Stopwatch.GetTimestamp();
        int uploads = streamer.Tick(eye);
        double streamingMs = Stopwatch.GetElapsedTime(streamingStart).TotalMilliseconds;
        var view = Matrix4x4.CreateLookAt(eye, eye + ViewDirection, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, renderer.AspectRatio, .1f, 512f);
        projection.M22 = -projection.M22;
        if (!renderer.Draw(view * projection, out var draw))
            throw new InvalidOperationException("Streaming benchmark lost the swapchain. Restart the run.");

        if (terrain.LoadedCount > streamer.ResidentLimit || renderer.MeshCount > streamer.ResidentLimit ||
            streamer.InFlight > TerrainStreamer.JobLimit || uploads > TerrainStreamer.UploadLimit)
            throw new InvalidOperationException("Streaming benchmark exceeded a resource limit.");
        if (!measuring)
        {
            measuring = streamer.IsSettled;
            return false;
        }

        if (count > 0)
            CompleteSample(count - 1, start, draw.PreviousGpuMs);
        samples[count++] = new Sample(start, eye, action, terrain.LoadedCount, renderer.MeshCount,
            renderer.MeshMemoryBytes, streamer.InFlight, uploads, streamingMs, draw.UploadMs);
        return false;
    }

    private string RunCheckpoint(Terrain terrain, TerrainStreamer streamer, int leg)
    {
        if (!streamer.IsSettled)
            throw new InvalidOperationException($"Terrain did not finish streaming at checkpoint {leg + 1}.");

        switch (leg)
        {
            case 0:
                // At x=-64 this voxel is on the outside edge of the westernmost resident chunk.
                editedCell = terrain.Cast(new Vector3(-111.5f, terrain.WorldHeight + .5f, 48.5f),
                    -Vector3.UnitY, terrain.WorldHeight + 1)?.Hit
                    ?? throw new InvalidOperationException("Could not select the streaming boundary voxel.");
                originalMaterial = terrain.Get(editedCell);
                if (!streamer.Edit(editedCell, VoxelMaterial.Air))
                    throw new InvalidOperationException("Could not remove the streaming boundary voxel.");
                return "remove";
            case 1:
                if (terrain.IsLoaded(ChunkCoord.FromCell(editedCell)))
                    throw new InvalidOperationException("The edited chunk was not unloaded.");
                return "unloaded";
            case 2:
                if (!terrain.IsLoaded(ChunkCoord.FromCell(editedCell)) || terrain.Get(editedCell) != VoxelMaterial.Air ||
                    !streamer.Edit(editedCell, originalMaterial))
                    throw new InvalidOperationException("A removed voxel was lost on reload.");
                return "reload_and_restore";
            default:
                return "returned";
        }
    }

    private void CompleteSample(int index, long end, double? gpuMs)
    {
        var sample = samples[index];
        samples[index] = sample with
        {
            FrameMs = Stopwatch.GetElapsedTime(sample.Start, end).TotalMilliseconds,
            GpuMs = gpuMs
        };
    }

    private void WriteResults(VulkanRenderer renderer)
    {
        if (renderer.RenderWidth != 1920 || renderer.RenderHeight != 1080)
            throw new InvalidOperationException("Streaming benchmark expected a 1920x1080 framebuffer.");

        var now = DateTimeOffset.UtcNow;
        string path = Path.GetFullPath(Path.Combine("artifacts", "benchmarks", $"streaming-{now:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(path);

        using (var csv = new StreamWriter(Path.Combine(path, "frames.csv")))
        {
            csv.WriteLine("frame,eye_x,eye_y,eye_z,checkpoint,resident_chunks,gpu_meshes,mesh_allocation_bytes,in_flight,uploads,stream_cpu_ms,upload_cpu_ms,frame_ms,gpu_commands_ms");
            for (int i = 0; i < samples.Length; i++)
            {
                var s = samples[i];
                csv.WriteLine(FormattableString.Invariant(
                    $"{i},{s.Eye.X:R},{s.Eye.Y:R},{s.Eye.Z:R},{s.Action},{s.Residents},{s.Meshes},{s.MeshBytes},{s.Jobs},{s.Uploads},{s.StreamMs:F6},{s.UploadMs:F6},{s.FrameMs:F6},{s.GpuMs:F6}"));
            }
        }

        var frameTiming = BenchmarkRun.Percentiles(samples.Select(s => s.FrameMs));
        var gpuTimes = samples.Where(s => s.GpuMs.HasValue).Select(s => s.GpuMs!.Value).ToArray();
        var summary = new
        {
            RouteVersion = "streaming-flight-v1",
            Seed = seed,
            CapturedAtUtc = now,
            renderer.DeviceName,
            renderer.DriverInfo,
            Width = renderer.RenderWidth,
            Height = renderer.RenderHeight,
            PresentMode = renderer.PresentMode.ToString(),
            Frames = samples.Length,
            FrameMs = frameTiming,
            StreamingCpuMs = BenchmarkRun.Percentiles(samples.Select(s => s.StreamMs)),
            GpuCommandsMs = gpuTimes.Length == 0 ? null : BenchmarkRun.Percentiles(gpuTimes),
            PeakChunks = samples.Max(s => s.Residents),
            PeakMeshes = samples.Max(s => s.Meshes),
            PeakMeshAllocationBytes = samples.Max(s => s.MeshBytes),
            PeakJobs = samples.Max(s => s.Jobs),
            PeakUploadsPerFrame = samples.Max(s => s.Uploads),
            Checkpoints = samples.Select((s, i) => new { Frame = i, s.Action }).Where(s => s.Action.Length > 0)
        };
        File.WriteAllText(Path.Combine(path, "summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Console.WriteLine(FormattableString.Invariant(
            $"Streaming benchmark: {samples.Length} frames, p50 {frameTiming.P50:F2} ms, p99.9 {frameTiming.P999:F2} ms."));
        Console.WriteLine(path);
    }
}
