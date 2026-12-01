using Voxelith.Demo;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal readonly record struct RouteEdit(Cell Cell, MaterialHandle Material, int ExpectedMeshes);
internal readonly record struct RouteFrame(string Phase, Vector3 Eye, Vector3 Target, RouteEdit? Edit = null);

internal readonly record struct GcCounts(int Gen0, int Gen1, int Gen2, double PauseMs)
{
    public bool HasActivity => Gen0 != 0 || Gen1 != 0 || Gen2 != 0 || PauseMs > 0;

    public static GcCounts Capture() => new(
        GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration().TotalMilliseconds);

    public static GcCounts operator -(GcCounts a, GcCounts b) =>
        new(a.Gen0 - b.Gen0, a.Gen1 - b.Gen1, a.Gen2 - b.Gen2, a.PauseMs - b.PauseMs);
}

internal readonly record struct FrameStart(long Timestamp, GcCounts Gc)
{
    public static FrameStart Capture() => new(Stopwatch.GetTimestamp(), GcCounts.Capture());
}

internal sealed class BenchmarkRun(int seed, string? outputDirectory)
{
    private const string RouteVersion = "terrain-baseline-v1";
    private const int StationaryFrames = 120;
    private const int FlyingFrames = 240;
    private const int EditInterval = 20;
    private const int EditingFrames = 120;
    private const int RouteFrames = StationaryFrames + FlyingFrames + EditingFrames;
    private const int WarmupFrames = RouteFrames;
    private const int MeasuredRouteRepetitions = 8;
    private const int MeasuredFrames = RouteFrames * MeasuredRouteRepetitions;
    private static readonly RouteFrame Stationary = new("stationary", new(48, 42, 88), new(48, 20, 45));

    private readonly Sample[] samples = new Sample[MeasuredFrames];
    private RouteEdit[] editTargets = [];
    private double generationMs;
    private double initialMeshingMs;
    private double initialUploadMs;
    private long warmupStart;
    private long measurementStart;
    private long allocationStart;
    private GcCounts gcStart;
    private int frames;

    private readonly record struct Sample(FrameStart Start, RouteFrame Frame, double ApplyMs, double MeshingMs,
        double BeforeDrawMs, int RebuiltMeshes, long ManagedBytes, DrawTiming Draw,
        double FrameMs = 0, double? GpuMs = null, GcCounts Gc = default)
    {
        public double CpuWorkMs => BeforeDrawMs + Draw.UploadMs + Draw.RecordAndSubmitMs;
        public double CpuSyncCallsMs => Draw.FenceMs + Draw.AcquireMs + Draw.PresentMs;
        public double EditCpuMs => Frame.Edit.HasValue ? ApplyMs + MeshingMs + Draw.UploadMs : 0;
    }

    public bool IsMeasuring => frames >= WarmupFrames;
    public bool Complete => frames == WarmupFrames + MeasuredFrames;

    public void TerrainReady(Terrain world, double generation, double meshing)
    {
        generationMs = generation;
        initialMeshingMs = meshing;
        editTargets = [Pick(36, 37, 1), Pick(48, 37, 2), Pick(48, 48, 3)];

        RouteEdit Pick(int x, int z, int meshes)
        {
            var hit = world.Cast(new Vector3(x + .5f, world.WorldHeight + .5f, z + .5f),
                -Vector3.UnitY, world.WorldHeight + 1);
            if (hit is not { } result)
                throw new InvalidOperationException($"Benchmark terrain is missing at ({x}, {z}).");
            return new RouteEdit(result.Hit, world.Get(result.Hit), meshes);
        }
    }

    public FrameStart BeginFrame()
    {
        if (frames == WarmupFrames)
            allocationStart = GC.GetTotalAllocatedBytes(precise: true);
        var start = FrameStart.Capture();
        if (frames == 0)
            warmupStart = start.Timestamp;
        if (frames == WarmupFrames)
        {
            measurementStart = start.Timestamp;
            gcStart = start.Gc;
        }
        return start;
    }

    public RouteFrame GetFrame()
    {
        int index = frames % RouteFrames;
        if (index < StationaryFrames)
            return Stationary;

        index -= StationaryFrames;
        if (index < FlyingFrames)
        {
            float angle = MathF.Tau * index / FlyingFrames;
            var eye = new Vector3(48 + MathF.Sin(angle) * 34, 42 + MathF.Sin(angle * 2) * 6, 48 + MathF.Cos(angle) * 39);
            return new RouteFrame("flight", eye, new Vector3(48, 20, 48));
        }

        index -= FlyingFrames;
        var target = editTargets[index / (EditInterval * 2)];
        var center = target.Cell.Position + new Vector3(.5f);
        RouteEdit? edit = (index % (EditInterval * 2)) switch
        {
            0 => target with { Material = VoxelMaterial.Air },
            EditInterval => target,
            _ => null
        };
        return new RouteFrame("edits", center + new Vector3(8, 11, 10), center, edit);
    }

    public void Record(FrameStart start, RouteFrame frame, double applyMs, double meshingMs,
        double beforeDrawMs, int rebuiltMeshes, long managedBytes, DrawTiming draw)
    {
        if (frames == 0)
            initialUploadMs = draw.UploadMs;

        int index = frames - WarmupFrames;
        if (index > 0)
            CompleteSample(index - 1, start, draw.PreviousGpuMs);
        if (index >= 0)
            samples[index] = new Sample(start, frame, applyMs, meshingMs, beforeDrawMs, rebuiltMeshes, managedBytes, draw);

        frames++;
    }

    private void CompleteSample(int index, FrameStart nextStart, double? gpuMs)
    {
        var sample = samples[index];
        samples[index] = sample with
        {
            FrameMs = Stopwatch.GetElapsedTime(sample.Start.Timestamp, nextStart.Timestamp).TotalMilliseconds,
            GpuMs = gpuMs,
            Gc = nextStart.Gc - sample.Start.Gc
        };
    }

    public void Finish(VulkanRenderer renderer)
    {
        var end = FrameStart.Capture();
        long totalAllocated = GC.GetTotalAllocatedBytes(precise: true) - allocationStart;
        CompleteSample(samples.Length - 1, end, renderer.FinishGpuTiming());
        if (renderer.RenderWidth != 1920 || renderer.RenderHeight != 1080)
            throw new InvalidOperationException($"Benchmark expected 1920x1080, got {renderer.RenderWidth}x{renderer.RenderHeight}.");

        var assembly = typeof(BenchmarkRun).Assembly;
        using var binary = File.OpenRead(assembly.Location);
        string assemblyHash = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        string runId = $"{now:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}";
        string directory = Path.GetFullPath(outputDirectory ?? Path.Combine("artifacts", "benchmarks", runId));
        if (Directory.Exists(directory))
            throw new IOException($"Benchmark output directory already exists: {directory}");
        Directory.CreateDirectory(directory);
        string routeHash = WriteCsv(Path.Combine(directory, "frames.csv"));

        var overall = Summarize(samples);
        var editFrames = samples.Where(sample => sample.Frame.Edit.HasValue).ToArray();
        var summary = new
        {
            SchemaVersion = 2,
            RouteVersion,
            RouteSha256 = routeHash,
            RouteFrames,
            MeasuredRouteRepetitions,
            CapturedAtUtc = now,
            Seed = seed,
            BuildConfiguration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
            AssemblySha256 = assemblyHash,
            Runtime = RuntimeInformation.FrameworkDescription,
            Gpu = renderer.DeviceName,
            DriverInfo = renderer.DriverInfo,
            VulkanDriverVersionRaw = renderer.DriverVersion,
            Width = renderer.RenderWidth,
            Height = renderer.RenderHeight,
            PresentMode = "VK_PRESENT_MODE_IMMEDIATE_KHR",
            WindowVisible = false,
            ApplicationFpsLimit = 0,
            VSync = false,
            ApplicationUpdateLimit = 0,
            Validation = Environment.GetEnvironmentVariable("VOXELITH_VULKAN_VALIDATION") == "1",
            WarmupFrames,
            WarmupMs = Stopwatch.GetElapsedTime(warmupStart, measurementStart).TotalMilliseconds,
            MeasuredFrames,
            MeasuredMs = Stopwatch.GetElapsedTime(measurementStart, end.Timestamp).TotalMilliseconds,
            InitialGenerationMs = generationMs,
            InitialMeshingMs = initialMeshingMs,
            InitialMeshUploadCpuMs = initialUploadMs,
            ProcessManagedAllocationBytes = totalAllocated,
            Gc = end.Gc - gcStart,
            Overall = overall,
            Phases = samples.GroupBy(sample => sample.Frame.Phase)
                .ToDictionary(group => group.Key, group => Summarize(group.ToArray())),
            EditFrames = Summarize(editFrames),
            NonEditFrames = Summarize(samples.Where(sample => !sample.Frame.Edit.HasValue).ToArray()),
            EditsByKind = editFrames.GroupBy(sample => (sample.RebuiltMeshes, sample.Frame.Edit!.Value.Material))
                .Select(group => new { group.Key.RebuiltMeshes, Material = DemoMaterials.Registry.Name(group.Key.Material), Timing = Summarize(group.ToArray()) })
        };

        File.WriteAllText(Path.Combine(directory, "summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Console.WriteLine(FormattableString.Invariant(
            $"Benchmark {RouteVersion}: {samples.Length} frames, p50 {overall.FrameMs.P50:F2} ms, p99 {overall.FrameMs.P99:F2} ms, p99.9 {overall.FrameMs.P999:F2} ms."));
        Console.WriteLine(directory);
    }

    private string WriteCsv(string path)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var writer = new StreamWriter(path);
        writer.WriteLine("frame,phase,eye_x,eye_y,eye_z,target_x,target_y,target_z,edit_x,edit_y,edit_z,material,rebuilt_meshes,uploaded_meshes,frame_ms,cpu_work_ms,cpu_sync_calls_ms,gpu_commands_ms,edit_cpu_ms,edit_apply_cpu_ms,meshing_cpu_ms,upload_cpu_ms,fence_cpu_ms,acquire_cpu_ms,record_submit_cpu_ms,present_call_cpu_ms,gc_gen0,gc_gen1,gc_gen2,gc_pause_ms,render_thread_allocated_bytes");
        for (int i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            var (phase, eye, target, edit) = sample.Frame;
            string editColumns = edit is { } change ?
                FormattableString.Invariant($"{change.Cell.X},{change.Cell.Y},{change.Cell.Z},{change.Material}") : ",,,";
            var draw = sample.Draw;
            string gpu = sample.GpuMs?.ToString("F6", CultureInfo.InvariantCulture) ?? "";
            string route = FormattableString.Invariant(
                $"{i},{phase},{eye.X:R},{eye.Y:R},{eye.Z:R},{target.X:R},{target.Y:R},{target.Z:R},{editColumns},{sample.RebuiltMeshes},{draw.UploadedMeshes}");
            hash.AppendData(Encoding.UTF8.GetBytes(route + "\n"));
            writer.Write(route);
            writer.WriteLine(FormattableString.Invariant(
                $",{sample.FrameMs:F6},{sample.CpuWorkMs:F6},{sample.CpuSyncCallsMs:F6},{gpu},{sample.EditCpuMs:F6},{sample.ApplyMs:F6},{sample.MeshingMs:F6},{draw.UploadMs:F6},{draw.FenceMs:F6},{draw.AcquireMs:F6},{draw.RecordAndSubmitMs:F6},{draw.PresentMs:F6},{sample.Gc.Gen0},{sample.Gc.Gen1},{sample.Gc.Gen2},{sample.Gc.PauseMs:F6},{sample.ManagedBytes}"));
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static RunStats Summarize(Sample[] frames)
    {
        var gpu = frames.Where(sample => sample.GpuMs.HasValue).Select(sample => sample.GpuMs!.Value).ToArray();
        return new RunStats(
            frames.Length,
            Percentiles(frames.Select(sample => sample.FrameMs)),
            Percentiles(frames.Select(sample => sample.CpuWorkMs)),
            Percentiles(frames.Select(sample => sample.CpuSyncCallsMs)),
            gpu.Length > 0 ? Percentiles(gpu) : null,
            EditCosts(frames.Where(sample => sample.Frame.Edit.HasValue).ToArray()),
            frames.Count(sample => sample.FrameMs > 50),
            frames.Count(sample => sample.Frame.Edit.HasValue),
            frames.Count(sample => sample.Gc.HasActivity),
            frames.Sum(sample => sample.ManagedBytes));
    }

    private static EditTimings? EditCosts(Sample[] edits) => edits.Length == 0 ? null : new(
        Percentiles(edits.Select(sample => sample.EditCpuMs)),
        Percentiles(edits.Select(sample => sample.ApplyMs)),
        Percentiles(edits.Select(sample => sample.MeshingMs)),
        Percentiles(edits.Select(sample => sample.Draw.UploadMs)));

    internal static TimingPercentiles Percentiles(IEnumerable<double> timings)
    {
        double[] sorted = timings.Order().ToArray();
        double At(double percentile) => sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
        return new TimingPercentiles(At(.5), At(.95), At(.99), At(.999), sorted[^1]);
    }

    internal sealed record TimingPercentiles(double P50, double P95, double P99, double P999, double Max);
    private sealed record EditTimings(TimingPercentiles TotalCpuMs, TimingPercentiles ApplyCpuMs,
        TimingPercentiles MeshingCpuMs, TimingPercentiles UploadCpuMs);
    private sealed record RunStats(int Frames, TimingPercentiles FrameMs, TimingPercentiles CpuWorkMs,
        TimingPercentiles CpuSyncCallsMs, TimingPercentiles? GpuCommandsMs, EditTimings? EditCost,
        int FramesAbove50Ms, int Edits, int FramesWithGcActivity, long RenderThreadAllocatedBytes);
}
