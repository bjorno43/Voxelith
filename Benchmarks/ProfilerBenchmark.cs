using Voxelith.Demo;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class ProfilerBenchmark(string mode, string? pacing, bool streamingStudy, StreamingStage stage, bool alpine)
{
    private const int FrameCount = 1500;
    private const int StationaryFrames = 32;
    private static readonly Vector3 Spawn = new(48, 42, 88);
    private static readonly Vector3 FlightOffset = new(12, 0, -440);
    private const double StillSeconds = 2, FlightSeconds = 6;
    private readonly Sample[] samples = new Sample[pacing == null ? FrameCount : 128 * 1024];
    private EngineProfiler? overlay;
    private ProfilerCapture? capture;
    private readonly Stopwatch wall = Stopwatch.StartNew();
    private bool ready;
    private int index;
    private long previousStart;
    private long routeStart;
    private double warmupSeconds;
    private int initialResidents;
    private SectionStorageMetrics initialStorage;
    private PhaseMeasurement setup;
    private StreamingLoadStudy.LoadPhase? initialLoad, recovery;
    private object? initialLoadReport;
    private readonly StreamingPump pump = new();
    private readonly AlpineBenchmarkRoute? alpineRoute = alpine ? new() : null;
    public bool IsAlpine => alpine;
    private Vector3 Start => alpine ? AlpineBenchmarkRoute.Start : Spawn;
    private Vector3 End => alpine ? AlpineBenchmarkRoute.End : Spawn + FlightOffset;
    public StreamingLoadStudy? Study { get; } = streamingStudy ? new() : null;

    private readonly record struct Sample(double IntervalMs, double CpuMs, long MainThreadBytes,
        double ProfilerMs, long ProfilerBytes, long NearScheduleBytes, long LodScheduleBytes, bool Stationary, int Residents,
        double MainCpuMs, double? PreviousGpuMs, ulong Triangles, ulong MeshBytes);

    public void ObserveMesh(ChunkCoord coord, Vertex[] vertices) => alpineRoute?.ObserveMesh(coord, vertices);

    public void Update(Terrain terrain, TerrainStreamer near, LodStreamer lod, VulkanRenderer renderer)
    {
        if (stage != StreamingStage.Batched)
            return;
        if (!ready && Study != null)
            initialLoad ??= Study.Begin(terrain.LoadedCount);
        double elapsed = routeStart == 0 ? 0 : Stopwatch.GetElapsedTime(routeStart).TotalSeconds;
        var eye = recovery != null ? End : Eye(elapsed);
        pump.Update(eye, near, lod, renderer, capture != null || initialLoad != null || recovery != null, true);
    }

    public bool Draw(Terrain terrain, TerrainStreamer near, LodStreamer lod, VulkanRenderer renderer)
    {
        if (wall.Elapsed > TimeSpan.FromMinutes(15))
            throw new TimeoutException($"Profiler benchmark timed out with {terrain.LoadedCount}/{near.ResidentLimit} detail chunks and {lod.TileCount} LOD tiles resident.");
        if (recovery != null)
            return AdvanceLoad(End, terrain, near, lod, renderer, recovery) && Finish(terrain, near, renderer);
        if (!ready)
        {
            if (Study != null)
                initialLoad ??= Study.Begin(terrain.LoadedCount);
            if (AdvanceLoad(Start, terrain, near, lod, renderer, initialLoad))
            {
                if (initialLoad != null)
                    initialLoadReport = initialLoad.Read(Study!);
                initialResidents = terrain.LoadedCount;
                warmupSeconds = wall.Elapsed.TotalSeconds;
                initialStorage = terrain.MeasureSectionStorage();
                var start = FramePhases.StartMeasured();
                if (mode is "overlay" or "both")
                    overlay = new EngineProfiler();
                if (mode is "capture" or "both")
                {
                    capture = new ProfilerCapture();
                    capture.Start();
                }
                setup.End(start);
                ready = true;
            }
            return false;
        }

        long startTicks = Stopwatch.GetTimestamp();
        if (index == 0)
            routeStart = startTicks;
        double elapsed = Stopwatch.GetElapsedTime(routeStart, startTicks).TotalSeconds;
        bool stationary = pacing == null ? index < StationaryFrames : elapsed < StillSeconds;
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        double interval = previousStart == 0 ? 0 : Stopwatch.GetElapsedTime(previousStart, startTicks).TotalMilliseconds;
        previousStart = startTicks;
        Vector3 eye = Eye(elapsed);
        alpineRoute?.TryEdit(terrain, near, elapsed);
        var batch = UpdateStreaming(eye, near, lod, capture != null);
        var phases = batch.Phases;
        if (stage == StreamingStage.Batched)
            lod.RefreshCut(ref phases);
        Matrix4x4 view = View(eye, renderer.AspectRatio);
        double sceneCpu = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds + batch.Workload.Ms;
        bool profile = overlay != null || capture != null;
        if (!renderer.Draw(view, out var timing, lod.DrawList, overlay?.Canvas, profile, ref phases))
            throw new InvalidOperationException("Profiler benchmark lost the swapchain.");
        alpineRoute?.Presented(lod);

        var sampling = new PhaseMeasurement();
        if (profile)
        {
            var started = FramePhases.StartMeasured();
            var state = ProfilerState.Read(terrain, near, lod, renderer, timing);
            phases.StateSample.End(started);
            double mainCpu = sceneCpu + timing.UploadMs + timing.RecordAndSubmitMs;
            if (overlay != null)
            {
                var sample = phases.Start();
                overlay.Sample(interval / 1000, mainCpu, timing, state);
                phases.OverlaySample.End(sample);
            }
            capture?.Sample(interval / 1000, eye, mainCpu, timing, state, renderer.PresentMode, in phases,
                GC.GetAllocatedBytesForCurrentThread() - startBytes + batch.Workload.Bytes);
            sampling.End(started);
        }

        samples[index++] = new(interval, Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds + batch.Workload.Ms,
            GC.GetAllocatedBytesForCurrentThread() - startBytes + batch.Workload.Bytes, sampling.Ms, sampling.Bytes,
            phases.NearSchedule.Bytes, phases.LodSchedule.Bytes, stationary, terrain.LoadedCount,
            sceneCpu + timing.UploadMs + timing.RecordAndSubmitMs, timing.PreviousGpuMs, renderer.ProfileSubmission.Triangles,
            renderer.MeshMemoryBytes);
        if (pacing == null ? index < FrameCount : elapsed < StillSeconds + FlightSeconds)
        {
            if (index == samples.Length)
                throw new InvalidOperationException("Profiler benchmark exceeded its sample storage.");
            return false;
        }

        if (Study != null)
        {
            recovery = Study.Begin(terrain.LoadedCount);
            Console.WriteLine($"Flight complete. Measuring recovery from {terrain.LoadedCount}/{near.ResidentLimit} detail chunks.");
            return false;
        }
        return Finish(terrain, near, renderer);
    }

    private Vector3 Eye(double elapsed)
    {
        float progress = pacing == null ? Math.Max(0, index - StationaryFrames) / (FrameCount - 1f - StationaryFrames) :
            (float)Math.Clamp((elapsed - StillSeconds) / FlightSeconds, 0, 1);
        return alpine ? AlpineBenchmarkRoute.Eye(progress) : Spawn + FlightOffset * progress;
    }

    private StreamingBatch UpdateStreaming(Vector3 eye, TerrainStreamer near, LodStreamer lod, bool trace)
    {
        if (stage == StreamingStage.Batched)
            return pump.Take(trace);
        var phases = new FramePhases(trace);
        int uploaded = near.Tick(eye, ref phases);
        int lodUploaded = lod.Tick(eye, TerrainStreamer.UploadLimit - uploaded, near.DetailRadius, ref phases);
        return new StreamingBatch(phases, uploaded, lodUploaded, default);
    }

    private bool AdvanceLoad(Vector3 eye, Terrain terrain, TerrainStreamer near, LodStreamer lod,
        VulkanRenderer renderer, StreamingLoadStudy.LoadPhase? observation)
    {
        var batch = UpdateStreaming(eye, near, lod, observation != null);
        var phases = batch.Phases;
        if (stage == StreamingStage.Batched)
            lod.RefreshCut(ref phases);
        if (!renderer.Draw(View(eye, renderer.AspectRatio), out var draw, lod.DrawList, null, observation != null, ref phases))
            return false;
        return observation?.Observe(terrain.LoadedCount, near, lod, batch.NearUpdates, batch.LodUpdates, draw, in phases) ??
            (near.IsSettled && lod.IsSettled);
    }

    private bool Finish(Terrain terrain, TerrainStreamer near, VulkanRenderer renderer)
    {
        if (alpineRoute != null && alpineRoute.EditLatencyMs.Count != 4)
            throw new InvalidOperationException($"Only {alpineRoute.EditLatencyMs.Count} of four alpine edits reached a presented frame.");
        if (renderer.TerrainMode == TerrainRenderMode.Verify)
        {
            renderer.FinishGpuTiming();
            if (renderer.VerifiedCandidates == 0 || renderer.VerifiedArenaCopies == 0)
                throw new InvalidOperationException("Profiler verification did not check any terrain commands or arena copies.");
        }
        int width = near.DetailRadius * 2 + 1;
        string studySuffix = Study == null ? "" : "-study";
        string directory = Path.GetFullPath(Path.Combine("artifacts", "benchmarks",
            $"{(alpine ? "alpine" : "profiler")}-{mode}-{pacing ?? "fixed"}-{width}x{width}-{renderer.TerrainMode.ToString().ToLowerInvariant()}{studySuffix}-{stage.ToString().ToLowerInvariant()}-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}"));
        Directory.CreateDirectory(directory);
        capture?.Save(directory);
        var measured = samples[..index];
        var warm = measured[Math.Min(100, measured.Length - 1)..];
        var still = measured.Skip(2).Where(s => s.Stationary).ToArray();
        var content = new
        {
            Mode = mode, Pacing = pacing ?? "fixed", Frames = index, renderer.RenderWidth, renderer.RenderHeight,
            Stage = stage.ToString(),
            Generator = alpine ? DemoWorlds.Alpine : DemoWorlds.Reference, EditToPresentedMs = alpineRoute?.EditLatencyMs,
            DetailWidth = width, DetailTarget = near.ResidentLimit, InitialResidents = initialResidents, WarmupSeconds = warmupSeconds,
            InitialSectionStorage = initialStorage, EndSectionStorage = terrain.MeasureSectionStorage(),
            InitialLoad = initialLoadReport, Recovery = recovery?.Read(Study!),
            Renderer = renderer.TerrainMode.ToString(), renderer.TerrainArenaBytes, renderer.VerifiedCandidates, renderer.VerifiedArenaCopies,
            SetupMs = setup.Ms, SetupBytes = setup.Bytes,
            FirstFrame = new { samples[0].CpuMs, samples[0].MainThreadBytes },
            MeanIntervalMs = warm.Average(s => s.IntervalMs),
            MeanTurnMs = warm.Average(s => s.CpuMs),
            MedianTurnMs = warm.OrderBy(s => s.CpuMs).ElementAt(warm.Length / 2).CpuMs,
            MeanMainThreadBytes = warm.Average(s => s.MainThreadBytes),
            MeanSamplingMs = warm.Average(s => s.ProfilerMs),
            MeanSamplingBytes = warm.Average(s => s.ProfilerBytes),
            StationaryMainThreadBytes = still.Select(s => s.MainThreadBytes).Distinct().Order(),
            StationaryNearScheduleBytes = still.Select(s => s.NearScheduleBytes).Distinct().Order(),
            StationaryLodScheduleBytes = still.Select(s => s.LodScheduleBytes).Distinct().Order(),
            Still = Summarize(still), Flight = Summarize(measured.Where(s => !s.Stationary).ToArray())
        };
        string json = JsonSerializer.Serialize(content, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(directory, "summary.json"), json);
        Console.WriteLine(json);
        Console.WriteLine(directory);
        return true;
    }

    private static object Summarize(Sample[] data)
    {
        double[] intervals = data.Select(s => s.IntervalMs).Order().ToArray();
        return new { Frames = data.Length, Fps = 1000 / intervals.Average(), P99Ms = intervals[(int)Math.Ceiling(.99 * intervals.Length) - 1],
            P50Ms = intervals[(int)Math.Ceiling(.50 * intervals.Length) - 1], P95Ms = intervals[(int)Math.Ceiling(.95 * intervals.Length) - 1],
            P999Ms = intervals[(int)Math.Ceiling(.999 * intervals.Length) - 1], MaxMs = intervals[^1],
            MeanMainThreadBytes = data.Average(s => s.MainThreadBytes), MaxTurnMs = data.Max(s => s.CpuMs),
            MinResidents = data.Min(s => s.Residents), EndResidents = data[^1].Residents,
            MeanTriangles = data.Average(s => (double)s.Triangles), PeakTriangles = data.Max(s => s.Triangles),
            PeakMeshPayloadBytes = data.Max(s => s.MeshBytes), MeanMainCpuMs = data.Average(s => s.MainCpuMs),
            MeanGpuMs = data.Average(s => s.PreviousGpuMs) };
    }

    private Matrix4x4 View(Vector3 eye, float aspect)
    {
        var view = Matrix4x4.CreateLookAt(eye, eye + (alpine ? AlpineBenchmarkRoute.Direction : new Vector3(.025f, -.46f, -.886f)), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, aspect, .1f, LodStreamer.FarClip);
        projection.M22 = -projection.M22;
        return view * projection;
    }
}
