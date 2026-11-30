using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class LodBenchmark(int seed)
{
    private const int InitialHold = 120;
    private const int FlightFrames = 480;
    private const int HoldFrames = 300;
    private const int LegFrames = FlightFrames + HoldFrames;
    private static readonly float[] Stops = [48, 640, -300, 48];
    private static readonly Vector3 ViewDirection = new(0, -.12f, -1);
    private readonly Dictionary<LodTile, Vertex[]> published = [];
    private readonly List<LodBuildMetrics> builds = [];
    private readonly Sample[] samples = new Sample[InitialHold + (Stops.Length - 1) * LegFrames];
    private int count;
    private bool measuring;
    private Cell edited;

    public void Built(LodBuildMetrics metrics) => builds.Add(metrics);

    private readonly record struct Sample(long Start, float X, string Checkpoint, int Detailed, int VisibleTiles,
        int ResidentTiles, int Jobs, int Uploads, ulong MeshBytes, TerrainTiming Terrain, double RecordAndSubmitMs,
        double FrameMs = 0, double? GpuMs = null);

    public void Published(LodTile tile, Vertex[] mesh)
    {
        if (mesh.Length == 0)
            published.Remove(tile);
        else
            published[tile] = mesh;
    }

    public bool Draw(Terrain terrain, TerrainStreamer near, LodStreamer far, VulkanRenderer renderer)
    {
        long start = Stopwatch.GetTimestamp();
        if (count == samples.Length)
        {
            CompleteFrame(count - 1, start, renderer.FinishGpuTiming());
            WriteResults(renderer);
            return true;
        }

        int routeFrame = count - InitialHold;
        int leg = routeFrame < 0 ? 0 : routeFrame / LegFrames;
        int legFrame = routeFrame < 0 ? 0 : routeFrame % LegFrames;
        float progress = Math.Min(1, legFrame / (FlightFrames - 1f));
        var eye = new Vector3(float.Lerp(Stops[leg], Stops[leg + 1], progress), 75, 48);
        var view = Matrix4x4.CreateLookAt(eye, eye + ViewDirection, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, renderer.AspectRatio, .1f, LodStreamer.FarClip);
        projection.M22 = -projection.M22;
        var viewProjection = view * projection;

        string checkpoint = "";
        if (measuring && count == 0)
        {
            VerifyCut(far, eye, viewProjection, near.ResidentLimit);
            edited = new Cell(51, terrain.GeneratedHeight(51, 51), 51);
            if (!far.VisibleChunks.Contains(ChunkCoord.FromCell(edited)) || !near.Edit(edited, VoxelMaterial.Air))
                throw new InvalidOperationException("Could not edit a detailed voxel at the start of the LOD route.");
            checkpoint = "removed";
        }
        if (measuring && routeFrame >= 0 && legFrame == LegFrames - 1)
        {
            if (!near.IsSettled || !far.IsSettled)
                throw new InvalidOperationException($"LOD did not settle at checkpoint {leg + 1}.");
            VerifyCut(far, eye, viewProjection, near.ResidentLimit);
            checkpoint = VerifyEdit(terrain, far, leg);
        }

        int nearUploads = near.Tick(eye);
        int uploads = nearUploads + far.Tick(eye, TerrainStreamer.UploadLimit - nearUploads, near.DetailRadius);
        int jobs = near.InFlight + far.InFlight;
        if (uploads > TerrainStreamer.UploadLimit || jobs > TerrainStreamer.JobLimit + LodStreamer.JobLimit)
            throw new InvalidOperationException("LOD render budget exceeded.");
        if (!renderer.Draw(viewProjection, out var draw, far.DrawList))
            throw new InvalidOperationException("LOD benchmark lost the swapchain.");

        if (!measuring)
        {
            measuring = near.IsSettled && far.IsSettled;
            return false;
        }
        if (count > 0)
            CompleteFrame(count - 1, start, draw.PreviousGpuMs);
        samples[count++] = new Sample(start, eye.X, checkpoint, far.VisibleChunks.Count, far.VisibleTiles.Count,
            far.TileCount, jobs, uploads, renderer.MeshMemoryBytes, draw.Terrain, draw.RecordAndSubmitMs);
        return false;
    }

    private string VerifyEdit(Terrain terrain, LodStreamer far, int leg)
    {
        var coord = ChunkCoord.FromCell(edited);
        if (leg == Stops.Length - 2)
        {
            if (!far.VisibleChunks.Contains(coord) || terrain.Get(edited) != VoxelMaterial.Air ||
                terrain.Get(edited with { Y = edited.Y - 1 }) == VoxelMaterial.Air)
                throw new InvalidOperationException("Coming back to full detail did not restore the exact edit.");
            return "full_detail_restored";
        }

        var tile = far.VisibleTiles.Single(tile => tile.Contains(coord));
        if (tile.Level == 0 || terrain.IsLoaded(coord))
            throw new InvalidOperationException("Checkpoint did not reach a coarser LOD for the edit.");
        var savedEdits = terrain.CopyLodEdits(tile);
        if (!savedEdits.Any(chunk => chunk.Coord == coord &&
            chunk.Voxels.Contains(new VoxelEdit(Terrain.Offset(edited.X, edited.Y, edited.Z), VoxelMaterial.Air))) ||
            !published[tile].AsSpan().SequenceEqual(LodMesher.Build(terrain, tile, savedEdits)))
            throw new InvalidOperationException("The rendered coarse mesh did not use the saved voxel edit.");
        return $"coarse_edit_source_at_lod_{tile.Level}";
    }

    private void VerifyCut(LodStreamer far, Vector3 eye, Matrix4x4 viewProjection, int detailChunks)
    {
        var cut = far.VisibleTiles.Concat(far.VisibleChunks.Select(coord => LodTile.At(coord, 0))).ToHashSet();
        int area = 0;
        foreach (var tile in cut)
        {
            area += tile.ChunkSpan * tile.ChunkSpan;
            for (int level = tile.Level + 1; level <= LodStreamer.RootLevel; level++)
                if (cut.Contains(LodTile.At(tile.OriginChunk, level)))
                    throw new InvalidOperationException("Parent and child are visible over the same area.");
        }
        const int rootChunks = 1 << LodStreamer.RootLevel;
        if (area != 25 * rootChunks * rootChunks || far.VisibleChunks.Count != detailChunks)
            throw new InvalidOperationException("The settled terrain cut contains holes.");

        float distantZ = eye.Z - LodStreamer.ViewDistance;
        var target = new Cell((int)MathF.Floor(eye.X), 0, (int)MathF.Floor(distantZ));
        var distantTile = far.VisibleTiles.Single(tile => tile.Contains(ChunkCoord.FromCell(target)));
        float height = TopAt(distantTile, published[distantTile], eye.X, distantZ);
        var clip = Vector4.Transform(new Vector4(eye.X, height, distantZ, 1), viewProjection);
        if (distantTile.Level < 1 || clip.W <= 0 || MathF.Abs(clip.X) >= clip.W ||
            MathF.Abs(clip.Y) >= clip.W || clip.Z < 0 || clip.Z >= clip.W)
            throw new InvalidOperationException("The surface 2,048 units away was outside the camera frustum.");

        // Each side of a mixed-resolution edge keeps its actual voxel boundary faces.
        var fine = far.VisibleTiles.First(tile => tile.Level > 0 && tile.Level < LodStreamer.RootLevel &&
            cut.Any(other => other.Level == tile.Level + 1 && other.Contains(tile.OriginChunk.Offset(tile.ChunkSpan, 0))));
        var neighbor = cut.Single(tile => tile.Contains(fine.OriginChunk.Offset(fine.ChunkSpan, 0)));
        if (!HasBoundaryFace(published[fine], 0, fine.ChunkSpan * Terrain.ChunkSize) ||
            !HasBoundaryFace(published[neighbor], 1, 0))
            throw new InvalidOperationException("A mixed-resolution edge is missing its voxel boundary faces.");
    }

    private static bool HasBoundaryFace(Vertex[] mesh, uint direction, int x)
    {
        for (int i = 0; i < mesh.Length; i += 6)
            if ((mesh[i].Surface & 7) == direction && mesh[i].Position.X == x)
                return true;
        return false;
    }

    private static float TopAt(LodTile tile, Vertex[] mesh, float x, float z)
    {
        x -= tile.Origin.X;
        z -= tile.Origin.Z;
        float top = float.NegativeInfinity;
        for (int i = 0; i < mesh.Length; i += 6)
        {
            if ((mesh[i].Surface & 7) != 2)
                continue;
            var a = mesh[i].Position;
            var c = mesh[i + 2].Position;
            if (x >= a.X && x < c.X && z >= a.Z && z < c.Z)
                top = MathF.Max(top, a.Y);
        }
        return float.IsNegativeInfinity(top)
            ? throw new InvalidOperationException($"No top surface at ({x}, {z}) in tile {tile}.") : top;
    }

    private void CompleteFrame(int index, long end, double? gpuMs)
    {
        var sample = samples[index];
        samples[index] = sample with { FrameMs = Stopwatch.GetElapsedTime(sample.Start, end).TotalMilliseconds, GpuMs = gpuMs };
    }

    private void WriteResults(VulkanRenderer renderer)
    {
        if (renderer.RenderWidth != 1920 || renderer.RenderHeight != 1080)
            throw new InvalidOperationException("LOD benchmark expected a 1920x1080 framebuffer.");
        var now = DateTimeOffset.UtcNow;
        string mode = renderer.TerrainMode.ToString().ToLowerInvariant();
        string path = Path.GetFullPath(Path.Combine("artifacts", "benchmarks", $"lod-{mode}-{now:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(path);
        using (var csv = new StreamWriter(Path.Combine(path, "frames.csv")))
        {
            csv.WriteLine("frame,eye_x,checkpoint,detailed_chunks,cut_tiles,resident_tiles,in_flight,uploads,mesh_payload_bytes,frame_ms,gpu_commands_ms,candidates,draw_calls,cpu_visible,terrain_cpu_ms,record_submit_cpu_ms");
            for (int i = 0; i < samples.Length; i++)
            {
                var s = samples[i];
                csv.WriteLine(FormattableString.Invariant(
                    $"{i},{s.X:R},{s.Checkpoint},{s.Detailed},{s.VisibleTiles},{s.ResidentTiles},{s.Jobs},{s.Uploads},{s.MeshBytes},{s.FrameMs:F6},{s.GpuMs:F6},{s.Terrain.Candidates},{s.Terrain.DrawCalls},{s.Terrain.CpuVisible},{s.Terrain.CpuMs:F6},{s.RecordAndSubmitMs:F6}"));
            }
        }

        var frameTiming = BenchmarkRun.Percentiles(samples.Select(s => s.FrameMs));
        var gpuTimes = samples.Where(s => s.GpuMs.HasValue).Select(s => s.GpuMs!.Value).ToArray();
        var summary = new
        {
            RouteVersion = "lod-flight-v1",
            LodRepresentation = "cubic-voxels",
            LodMaterials = "surface-per-face",
            TerrainMode = mode,
            Seed = seed, CapturedAtUtc = now,
            renderer.DeviceName, renderer.DriverInfo,
            Width = renderer.RenderWidth, Height = renderer.RenderHeight,
            PresentMode = renderer.PresentMode.ToString(),
            LodStreamer.ViewDistance,
            Frames = samples.Length,
            FrameMs = frameTiming,
            TerrainCpuMs = BenchmarkRun.Percentiles(samples.Select(s => s.Terrain.CpuMs)),
            RecordAndSubmitCpuMs = BenchmarkRun.Percentiles(samples.Select(s => s.RecordAndSubmitMs)),
            MeanCandidates = samples.Average(s => s.Terrain.Candidates),
            MeanTerrainDrawCalls = samples.Average(s => s.Terrain.DrawCalls),
            GpuCommandsMs = gpuTimes.Length == 0 ? null : BenchmarkRun.Percentiles(gpuTimes),
            PeakDetailedChunks = samples.Max(s => s.Detailed),
            PeakVisibleTiles = samples.Max(s => s.VisibleTiles),
            PeakResidentTiles = samples.Max(s => s.ResidentTiles),
            PeakJobs = samples.Max(s => s.Jobs),
            PeakUploadsPerFrame = samples.Max(s => s.Uploads),
            PeakMeshPayloadBytes = samples.Max(s => s.MeshBytes),
            TerrainArenaBytes = renderer.TerrainArenaBytes,
            LodBuilds = SummarizeBuilds(builds),
            LodBuildsByLevel = builds.GroupBy(build => build.Level)
                .OrderBy(group => group.Key)
                .Select(group => new { Level = group.Key, Metrics = SummarizeBuilds(group.ToArray()) }),
            renderer.VerifiedFrames,
            renderer.VerifiedCandidates, renderer.VerifiedArenaCopies,
            Checkpoints = samples.Select((s, i) => new { Frame = i, s.Checkpoint }).Where(s => s.Checkpoint.Length > 0)
        };
        File.WriteAllText(Path.Combine(path, "summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Console.WriteLine(FormattableString.Invariant(
            $"LOD benchmark ({mode}): {samples.Length} frames, p50 {frameTiming.P50:F2} ms, p99 {frameTiming.P99:F2} ms, verified {renderer.VerifiedCandidates} commands."));
        Console.WriteLine(path);
    }

    private static object SummarizeBuilds(IReadOnlyCollection<LodBuildMetrics> metrics) => new
    {
        Count = metrics.Count,
        BuildMs = BenchmarkRun.Percentiles(metrics.Select(build => build.Milliseconds)),
        AllocatedBytes = BenchmarkRun.Percentiles(metrics.Select(build => (double)build.AllocatedBytes)),
        Vertices = BenchmarkRun.Percentiles(metrics.Select(build => (double)build.Vertices))
    };
}
