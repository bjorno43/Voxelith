using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class VerticalBenchmark(int seed, int horizontalRadius, int verticalRadius, bool tall, bool verify)
{
    private static readonly Cell EditCell = new(0, 320, -3);
    private static readonly SectionCoord EditSection = SectionCoord.FromCell(EditCell);
    private static readonly Vector3 EditFace = new(.5f, 320.5f, -2);
    private static readonly Vector3 Start = new(.5f, 322, -.5f);
    private static readonly Vector3[] Route = [Start, new(-143, 322, -.5f), new(-143, -125, -.5f), Start];
    private const float LegSeconds = 3;
    private const float RouteSeconds = (4 - 1) * LegSeconds;
    private const string RouteId = "vertical-xyz-v1";

    private readonly Terrain terrain = new(new VerticalTerrain(seed, tall), retainUnloadedEdits: true);
    private readonly StreamingPump pump = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<Sample> samples = [];
    private readonly List<double> editsMs = [];
    private VulkanRenderer? renderer;
    private long initialStart;
    private long editStarted;
    private long lastFrame;
    private double? settledAt;
    private double? flightAt;
    private double? finishedAt;
    private Material editMaterial;
    private bool matchingFacePublished;
    private Vector3 eye = Start;

    private readonly record struct Sample(string Phase, double Seconds, Vector3 Eye, double FrameMs, double MainCpuMs,
        double? GpuMs, int Resident, int Target, int Published, int RenderMeshes, long VoxelBytes, long KeyValueBytes,
        ulong MeshBytes, ulong ArenaBytes, long Loaded, long Evicted, long MeshPublications, long DiscardedMeshes,
        int Jobs);

    public static int Run(int seed, int horizontalRadius, int verticalRadius, bool tall, bool verify) =>
        new VerticalBenchmark(seed, horizontalRadius, verticalRadius, tall, verify).Execute();

    private int Execute()
    {
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(1920, 1080);
        options.UpdatesPerSecond = 240;
        options.FramesPerSecond = 0;
        options.VSync = false;

        using var window = Window.Create(options);
        using var streamer = new SectionStreamer(terrain, PublishMesh);
        streamer.SetRadii(horizontalRadius, verticalRadius);
        window.Load += () =>
        {
            renderer = new VulkanRenderer(window, DemoMaterials.Registry, terrain.WorldHeight, [], measure: true,
                terrainMode: verify ? TerrainRenderMode.Verify : TerrainRenderMode.Gpu);
            initialStart = Stopwatch.GetTimestamp();
        };
        window.Update += _ => Update(streamer);
        window.Render += _ =>
        {
            if (Render(streamer))
                window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            if (finishedAt == null || renderer == null)
                throw new InvalidOperationException("The vertical benchmark closed before it finished.");
            renderer.FinishGpuTiming();
            if (verify && renderer.VerifiedCandidates == 0)
                throw new InvalidOperationException("The GPU verification did not exercise the terrain candidates.");
            Save(renderer);
            return 0;
        }
        finally
        {
            renderer?.Dispose();
        }
    }

    private void Update(SectionStreamer streamer)
    {
        if (clock.Elapsed > TimeSpan.FromSeconds(120))
            throw new TimeoutException("Vertical benchmark did not complete.");
        double elapsed = Stopwatch.GetElapsedTime(initialStart).TotalSeconds;
        if (flightAt is double start)
        {
            double flightTime = elapsed - start;
            int leg = Math.Clamp((int)(flightTime / LegSeconds), 0, Route.Length - 2);
            eye = Vector3.Lerp(Route[leg], Route[leg + 1], Math.Clamp((float)(flightTime / LegSeconds - leg), 0, 1));
        }
        else if (settledAt is double loaded && editsMs.Count < 4 && editStarted == 0 &&
                 elapsed >= loaded + .25 + .35 * editsMs.Count)
        {
            editMaterial = editsMs.Count % 2 == 0 ? DemoMaterials.Marker : DemoMaterials.Slate;
            matchingFacePublished = false;
            editStarted = Stopwatch.GetTimestamp();
            if (editsMs.Count == 0 &&
                terrain.Cast(eye, Vector3.Normalize(EditFace - eye), 24, stopAtUnknown: true)?.Hit != EditCell)
                throw new InvalidOperationException("The vertical edit fixture is outside the visible loaded window.");
            if (!streamer.Edit(EditCell, editMaterial))
                throw new InvalidOperationException("The vertical benchmark edit did not apply.");
        }
        pump.Update(eye, streamer, renderer!, trace: false, profile: true);
    }

    private bool Render(SectionStreamer streamer)
    {
        var graphics = renderer!;
        long start = Stopwatch.GetTimestamp();
        var batch = pump.Take(trace: false);
        var phases = batch.Phases;
        var view = Matrix4x4.CreateLookAt(eye, eye + (flightAt.HasValue ? new Vector3(.13f, -.34f, -1) :
            Vector3.Normalize(EditFace - eye)), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, graphics.AspectRatio, .1f, 512f);
        projection.M22 = -projection.M22;
        if (!graphics.Draw(view * projection, out var timing, streamer.DrawList, null, true, ref phases))
            return false;

        bool ready = streamer.IsSettled && graphics.PendingMeshCount == 0;
        if (terrain.ResidentSections > streamer.TargetCount || streamer.PublishedCount > terrain.ResidentSections ||
            graphics.MeshCount > streamer.TargetCount || streamer.InFlight > SectionStreamer.JobLimit)
            throw new InvalidOperationException("Vertical streaming exceeded the runtime residency or work budget.");
        double elapsed = Stopwatch.GetElapsedTime(initialStart, start).TotalSeconds;
        string phase = flightAt is double flight ? elapsed - flight < RouteSeconds ? "flight" : "recover" :
            settledAt.HasValue ? "edits" : "load";
        var storage = terrain.MeasureSectionStorage();
        samples.Add(new(phase, elapsed, eye, lastFrame == 0 ? 0 : Stopwatch.GetElapsedTime(lastFrame, start).TotalMilliseconds,
            batch.Workload.Ms + timing.UploadMs + timing.RecordAndSubmitMs, timing.PreviousGpuMs,
            terrain.ResidentSections, streamer.TargetCount, streamer.PublishedCount, graphics.MeshCount,
            storage.VoxelPayloadBytes, storage.ResidentKeyValueBytes, graphics.MeshMemoryBytes,
            graphics.TerrainArenaBytes, streamer.Loaded, streamer.Evicted, streamer.MeshPublications, streamer.DiscardedMeshes,
            streamer.InFlight));
        lastFrame = start;

        if (ready && settledAt == null)
            settledAt = elapsed;
        if (editStarted != 0 && matchingFacePublished && streamer.IsCurrent(EditSection) && graphics.HasSectionMesh(EditSection))
        {
            editsMs.Add(Stopwatch.GetElapsedTime(editStarted).TotalMilliseconds);
            editStarted = 0;
            if (editsMs.Count == 4)
                flightAt = elapsed;
        }
        if (phase != "recover" || !ready || eye != Route[^1])
            return false;
        finishedAt = elapsed;
        return true;
    }

    private void PublishMesh(SectionCoord section, Vertex[] vertices)
    {
        renderer!.SetSectionMesh(section, vertices);
        if (editStarted == 0 || section != EditSection)
            return;
        matchingFacePublished = false;
        uint surface = (uint)(editMaterial << 3 | 4);
        Vector3 point = EditFace - section.Origin.Position;
        for (int i = 0; i < vertices.Length; i += 6)
        {
            if (vertices[i].Surface != surface)
                continue;
            var a = vertices[i].Position;
            var c = vertices[i + 2].Position;
            if (Vector3.Clamp(point, Vector3.Min(a, c), Vector3.Max(a, c)) == point)
            {
                matchingFacePublished = true;
                return;
            }
        }
    }

    private void Save(VulkanRenderer graphics)
    {
        string run = tall ? "tall" : verify ? "verify" : "standard";
        string path = Path.GetFullPath(Path.Combine("artifacts", "benchmarks",
            $"vertical-{run}-{horizontalRadius}-{verticalRadius}-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}"));
        Directory.CreateDirectory(path);
        var flight = samples.Where(sample => sample.Phase == "flight").ToArray();
        var before = samples.Last(sample => sample.Phase == "edits");
        var after = samples[^1];
        var frames = flight.Select(sample => sample.FrameMs).Order().ToArray();
        double Percentile(double p) => frames[(int)Math.Ceiling(p * frames.Length) - 1];
        var summary = new
        {
            Route = RouteId, Seed = seed, WorldBounds = terrain.Bounds, HorizontalRadius = horizontalRadius,
            VerticalRadius = verticalRadius, graphics.DeviceName, graphics.DriverInfo, graphics.RenderWidth,
            graphics.RenderHeight, Renderer = graphics.TerrainMode.ToString(), PresentMode = graphics.PresentMode.ToString(),
            InitialLoadSeconds = settledAt, RecoverySeconds = Math.Max(0, finishedAt!.Value - flightAt!.Value - RouteSeconds),
            FlightFrames = flight.Length, FrameP50Ms = Percentile(.5), FrameP95Ms = Percentile(.95),
            FrameP99Ms = Percentile(.99), FrameP999Ms = Percentile(.999), LongestFrameMs = frames[^1],
            MeanMainCpuMs = flight.Average(sample => sample.MainCpuMs),
            MeanGpuMs = flight.Average(sample => sample.GpuMs),
            PeakResidentSections = samples.Max(sample => sample.Resident), PeakJobs = samples.Max(sample => sample.Jobs),
            PeakVoxelPayloadBytes = samples.Max(sample => sample.VoxelBytes),
            PeakSectionKeyValueBytes = samples.Max(sample => sample.KeyValueBytes),
            PeakMeshPayloadBytes = samples.Max(sample => sample.MeshBytes), PeakArenaBytes = samples.Max(sample => sample.ArenaBytes),
            InitialLoadedSectionsPerSecond = before.Loaded / settledAt!.Value,
            FlightLoadedSectionsPerSecond = (flight[^1].Loaded - before.Loaded) / RouteSeconds,
            FlightPublicationsPerSecond = (flight[^1].MeshPublications - before.MeshPublications) / RouteSeconds,
            after.Loaded, after.Evicted, after.MeshPublications, after.DiscardedMeshes, EditToPresentMs = editsMs,
            graphics.VerifiedCandidates, graphics.VerifiedArenaCopies
        };
        File.WriteAllText(Path.Combine(path, "summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        using var csv = new StreamWriter(Path.Combine(path, "frames.csv"));
        csv.WriteLine("phase,seconds,x,y,z,frame_ms,main_cpu_ms,previous_gpu_ms,resident,target,published,render_meshes," +
            "voxel_payload_bytes,section_key_value_bytes,mesh_payload_bytes,arena_bytes,loaded,evicted,publications,discarded_meshes,jobs");
        foreach (var s in samples)
            csv.WriteLine(FormattableString.Invariant($"{s.Phase},{s.Seconds:F6},{s.Eye.X:F3},{s.Eye.Y:F3},{s.Eye.Z:F3},{s.FrameMs:F6},{s.MainCpuMs:F6},{s.GpuMs:F6},{s.Resident},{s.Target},{s.Published},{s.RenderMeshes},{s.VoxelBytes},{s.KeyValueBytes},{s.MeshBytes},{s.ArenaBytes},{s.Loaded},{s.Evicted},{s.MeshPublications},{s.DiscardedMeshes},{s.Jobs}"));
        Console.WriteLine($"Vertical benchmark complete. Results: {path}");
    }
}
