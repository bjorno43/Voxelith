using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class VerticalBenchmark(int seed, int horizontalRadius, int verticalRadius, bool tall, bool verify,
    bool volumetric, bool stress, VolumeLodSettings? volumeSettings, bool longStress)
{
    private static readonly Cell EditCell = new(0, 320, -3);
    private static readonly SectionCoord EditSection = SectionCoord.FromCell(EditCell);
    private static readonly Vector3 EditFace = new(.5f, 320.5f, -2);
    private static readonly Vector3 Start = new(.5f, 322, -.5f);
    private static readonly Vector3[] Route = [Start, new(-143, 322, -.5f), new(-143, -125, -.5f), Start];
    private const float LegSeconds = 3;
    private const float ShortRouteSeconds = (4 - 1) * LegSeconds;
    private float RouteSeconds => longStress ? 7 * ShortRouteSeconds : ShortRouteSeconds;
    private static readonly Vector3 Teleport = new(414, -117, -372);

    private readonly Terrain terrain = new(new VerticalTerrain(seed, tall), retainUnloadedEdits: true, sessionMaterials: DemoMaterials.Registry);
    private readonly StreamingPump pump = new();
    private readonly PublicationTrace publicationTrace = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<Sample> samples = [];
    private readonly List<double> editsMs = [];
    private readonly Dictionary<long, long> stagedUploads = [];
    private readonly List<double> publicationWaits = [];
    private long observedCommits;
    private ulong peakFlightTriangles;
    private VulkanRenderer? renderer;
    private VolumeLodStreamer? volumeLod;
    private long initialStart;
    private long editStarted;
    private long lastFrame;
    private double? settledAt;
    private double? firstCoverage, firstDetail;
    private double? flightAt;
    private double? finishedAt;
    private Material editMaterial;
    private bool matchingFacePublished;
    private VolumeMesh? matchingVolume;
    private Vector3 eye = Start;

    private readonly record struct Sample(string Phase, double Seconds, Vector3 Eye, double FrameMs, double MainCpuMs,
        double? GpuMs, int Resident, int Target, int Published, int RenderMeshes, long VoxelBytes, long KeyValueBytes,
        ulong MeshBytes, ulong ArenaBytes, long Loaded, long Evicted, long MeshPublications, long DiscardedMeshes,
        int Jobs, int LodResident, int LodActive, int LodStaged, long LodPayload, long LodGenerated,
        long LodPublished, long LodCommits, bool CameraCovered);

    public static int Run(int seed, int horizontalRadius, int verticalRadius, bool tall, bool verify, bool volumetric,
        bool stress, VolumeLodSettings? volumeSettings = null, bool longStress = false) =>
        new VerticalBenchmark(seed, horizontalRadius, verticalRadius, tall, verify, volumetric, stress, volumeSettings, longStress).Execute();

    private int Execute()
    {
        SectionWorkStudy.Begin();
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(1920, 1080);
        options.UpdatesPerSecond = 240;
        options.FramesPerSecond = 0;
        options.VSync = false;

        using var window = Window.Create(options);
        using var streamer = new SectionStreamer(terrain, volumetric ? null : PublishMesh);
        using var lodLifetime = volumetric ? new VolumeLodStreamer(terrain, PublishVolume, volumeSettings) : null;
        if (lodLifetime != null) lodLifetime.OnAsyncPlan = publicationTrace.RecordAsyncPlan;
        volumeLod = lodLifetime;
        streamer.SetRadii(horizontalRadius, verticalRadius);
        window.Load += () =>
        {
            renderer = new VulkanRenderer(window, DemoMaterials.Registry, terrain.WorldHeight, [], measure: true,
                terrainMode: verify ? TerrainRenderMode.Verify : TerrainRenderMode.Gpu);
            if (volumetric)
                renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            if (volumeSettings.HasValue)
                renderer.OnVolumeMeshUploaded = id => stagedUploads.Add(id, Stopwatch.GetTimestamp());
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
            eye = stress ? StressEye((float)(longStress && flightTime < RouteSeconds ? flightTime % ShortRouteSeconds : flightTime)) :
                Vector3.Lerp(Route[leg], Route[leg + 1], Math.Clamp((float)(flightTime / LegSeconds - leg), 0, 1));
        }
        else if (settledAt is double loaded && editsMs.Count < 4 && editStarted == 0 &&
                 elapsed >= loaded + .25 + .35 * editsMs.Count)
        {
            editMaterial = editsMs.Count % 2 == 0 ? DemoMaterials.Marker : DemoMaterials.Slate;
            matchingFacePublished = false;
            matchingVolume = null;
            editStarted = Stopwatch.GetTimestamp();
            EditChain.Begin(editStarted, EditCell);
            if (editsMs.Count == 0 &&
                terrain.Cast(eye, Vector3.Normalize(EditFace - eye), 24, stopAtUnknown: true)?.Hit != EditCell)
                throw new InvalidOperationException("The vertical edit fixture is outside the visible loaded window.");
            if (!streamer.Edit(EditCell, editMaterial))
                throw new InvalidOperationException("The vertical benchmark edit did not apply.");
            volumeLod?.Invalidate(EditCell);
        }
        pump.Update(eye, streamer, renderer!, trace: true, profile: true, volumeLod);
    }

    private static Vector3 StressEye(float time) => time switch
    {
        < 1.5f => Vector3.Lerp(Start, new(94, 322, -.5f), time / 1.5f),
        < 3 => Vector3.Lerp(new(94, 322, -.5f), new(-72, 299, 64), (time - 1.5f) / 1.5f),
        < 4.5f => Teleport,
        < 6.5f => Vector3.Lerp(Teleport, Teleport + new Vector3(80, 260, 28), (time - 4.5f) / 2),
        _ => Start
    };

    private bool Render(SectionStreamer streamer)
    {
        var graphics = renderer!;
        long start = Stopwatch.GetTimestamp();
        var batch = pump.Take(trace: true);
        var phases = batch.Phases;
        var view = Matrix4x4.CreateLookAt(eye, eye + (flightAt.HasValue ? new Vector3(.13f, -.34f, -1) :
            Vector3.Normalize(EditFace - eye)), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, graphics.AspectRatio, .1f,
            volumeSettings?.FarClip ?? 512f);
        projection.M22 = -projection.M22;
        var cut = volumeLod?.DrawList ?? streamer.DrawList;
        long drawStart = Stopwatch.GetTimestamp();
        if (!graphics.Draw(view * projection, out var timing, cut, null, true, ref phases))
            return false;
        double drawMs = Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;

        bool ready = streamer.IsSettled && graphics.PendingMeshCount == 0 &&
            (volumeLod?.IsSettled(streamer.Focus, streamer.RefinementBox) ?? true);
        if (terrain.ResidentSections > streamer.TargetCount || streamer.PublishedCount > terrain.ResidentSections ||
            (!volumetric && graphics.MeshCount > streamer.TargetCount) || streamer.InFlight > SectionStreamer.JobLimit ||
            (volumeLod != null && (volumeLod.InFlight > VolumeLodStreamer.JobLimit ||
            volumeLod.ResidentGrids > 2 * VolumeCut.MaxBricks)))
            throw new InvalidOperationException("Vertical streaming exceeded the runtime residency or work budget.");
        if (volumeLod?.DrawList.Volumes is { } draw && draw.Any(mesh => !graphics.HasVolumeMesh(mesh)))
            throw new InvalidOperationException("The active volumetric draw list references an unuploaded mesh.");
        double elapsed = Stopwatch.GetElapsedTime(initialStart, start).TotalSeconds;
        string phase = flightAt is double flight ? elapsed - flight < RouteSeconds ? "flight" : "recover" :
            settledAt.HasValue ? "edits" : "load";
        if (volumeSettings.HasValue && volumeLod is { } lod)
        {
            if (phase == "flight")
                peakFlightTriangles = Math.Max(peakFlightTriangles, graphics.ProfileSubmission.Triangles);
            if (observedCommits != lod.GroupPublications)
            {
                observedCommits = lod.GroupPublications;
                long presented = Stopwatch.GetTimestamp();
                foreach (var mesh in lod.DrawList.Volumes!)
                    if (stagedUploads.Remove(mesh.Id, out long uploaded))
                        publicationWaits.Add(Stopwatch.GetElapsedTime(uploaded, presented).TotalMilliseconds);
            }
        }
        ulong activeBytes = volumeLod == null ? graphics.MeshMemoryBytes : graphics.MeasureSelectedMeshBytes(cut);
        if (firstCoverage == null && activeBytes > 0) firstCoverage = elapsed;
        if (firstDetail == null && volumeLod?.ActiveMeshAt(EditSection) is { Brick.Level: 0 }) firstDetail = elapsed;
        double frameMs = lastFrame == 0 ? 0 : Stopwatch.GetElapsedTime(lastFrame, start).TotalMilliseconds;
        publicationTrace.Add(phase, elapsed, frameMs, graphics, volumeLod, activeBytes, batch.Workload.Ms, timing, phases, drawMs);
        var storage = terrain.MeasureSectionStorage();
        samples.Add(new(phase, elapsed, eye, frameMs,
            batch.Workload.Ms + timing.UploadMs + timing.RecordAndSubmitMs, timing.PreviousGpuMs,
            terrain.ResidentSections, streamer.TargetCount, streamer.PublishedCount, graphics.MeshCount,
            storage.VoxelPayloadBytes, storage.ResidentKeyValueBytes, graphics.MeshMemoryBytes,
            graphics.TerrainArenaBytes, streamer.Loaded, streamer.Evicted, streamer.MeshPublications, streamer.DiscardedMeshes,
            streamer.InFlight + (volumeLod?.InFlight ?? 0), volumeLod?.ResidentGrids ?? 0,
            volumeLod?.ActiveCount ?? 0, volumeLod?.StagedCount ?? 0, volumeLod?.GridPayload ?? 0,
            volumeLod?.Generated ?? 0, volumeLod?.Published ?? 0, volumeLod?.Commits ?? 0,
            volumeLod?.Covers(SectionCoord.FromCell(new((int)MathF.Floor(eye.X), (int)MathF.Floor(eye.Y),
                (int)MathF.Floor(eye.Z)))) ?? true));
        lastFrame = start;

        if (ready && settledAt == null)
            settledAt = elapsed;
        if (editStarted != 0 && matchingFacePublished && (volumeLod == null ?
            streamer.IsCurrent(EditSection) && graphics.HasSectionMesh(EditSection) :
            matchingVolume is VolumeMesh expected && volumeLod.ActiveMeshAt(EditSection) == expected &&
                graphics.HasVolumeMesh(expected)))
        {
            EditChain.End();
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
        if (editStarted != 0 && section == EditSection)
            matchingFacePublished = ContainsEditFace(section.Origin, vertices);
    }

    private void PublishVolume(VolumeMesh mesh, Vertex[] vertices)
    {
        renderer!.SetVolumeMesh(mesh, vertices);
        if (vertices.Length == 0)
            stagedUploads.Remove(mesh.Id);
        if (editStarted == 0 || mesh.Brick.Level != 0 || mesh.Brick.First != EditSection || vertices.Length == 0)
            return;
        if (ContainsEditFace(mesh.Brick.Origin, vertices))
        {
            matchingVolume = mesh;
            matchingFacePublished = true;
        }
    }

    private bool ContainsEditFace(Cell origin, Vertex[] vertices)
    {
        uint surface = (uint)(editMaterial << 3 | 4);
        Vector3 point = EditFace - origin.Position;
        for (int i = 0; i < vertices.Length; i += 6)
        {
            if (vertices[i].Surface != surface)
                continue;
            var a = vertices[i].Position;
            var c = vertices[i + 2].Position;
            if (Vector3.Clamp(point, Vector3.Min(a, c), Vector3.Max(a, c)) == point)
                return true;
        }
        return false;
    }

    private void Save(VulkanRenderer graphics)
    {
        string run = tall ? "tall" : verify ? "verify" : stress ? "stress" : "standard";
        string prefix = volumeSettings is { } config ? $"volume6-{config.HorizontalDistance}-{config.VerticalDistance}" :
            volumetric ? "volume" : "vertical";
        if (volumeSettings is { LocalPublication: true }) prefix += "-local";
        if (volumeSettings is { AsyncPlanning: true } planning)
            prefix += planning.Planner == VolumePlannerVariant.Full ? "-async" : $"-{planning.Planner.ToString().ToLowerInvariant()}";
        if (longStress) run = "stress-long";
#if VOLUME_QUALITY_PILOT
        if (volumeSettings?.ErrorSamples is { } errors) prefix += $"-error{errors.Threshold}";
#endif
        string path = Path.GetFullPath(Path.Combine("artifacts", "benchmarks",
            $"{prefix}-{run}-{horizontalRadius}-{verticalRadius}-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}"));
        Directory.CreateDirectory(path);
        var flight = samples.Where(sample => sample.Phase == "flight").ToArray();
        var before = samples.Last(sample => sample.Phase == "edits");
        var after = samples[^1];
        var frames = flight.Select(sample => sample.FrameMs).Order().ToArray();
        double Percentile(double p) => frames[(int)Math.Ceiling(p * frames.Length) - 1];
        var waits = publicationWaits.Order().ToArray();
        double? WaitPercentile(double p) => waits.Length == 0 ? null : waits[(int)Math.Ceiling(p * waits.Length) - 1];
        var summary = new
        {
            EditChainEvents = EditChain.Completed, SectionWork = SectionWorkStudy.Report(terrain, volumeLod),
            Route = longStress ? "volume-teleports-63s-v1" : stress ? "volume-teleports-v1" : "vertical-xyz-v1",
            VolumetricLod = volumetric,
            Seed = seed, WorldBounds = terrain.Bounds, HorizontalRadius = horizontalRadius, VolumeSettings = volumeSettings,
            VerticalRadius = verticalRadius, graphics.TextureMetrics, graphics.DeviceName, graphics.DriverInfo, graphics.RenderWidth,
            graphics.RenderHeight, Renderer = graphics.TerrainMode.ToString(), PresentMode = graphics.PresentMode.ToString(),
            FirstCoverageSeconds = firstCoverage, FirstDetailSeconds = firstDetail, InitialLoadSeconds = settledAt,
            RecoverySeconds = Math.Max(0, finishedAt!.Value - flightAt!.Value - RouteSeconds),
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
            PeakLodResident = samples.Max(sample => sample.LodResident), PeakLodActive = samples.Max(sample => sample.LodActive),
            PeakLodStaged = samples.Max(sample => sample.LodStaged), PeakLodGridPayloadBytes = samples.Max(sample => sample.LodPayload),
            FlightVolumeGridsPerSecond = (flight[^1].LodGenerated - before.LodGenerated) / RouteSeconds,
            FlightVolumePublicationsPerSecond = (flight[^1].LodPublished - before.LodPublished) / RouteSeconds,
            after.LodCommits, after.LodGenerated, after.LodPublished, LodDiscarded = volumeLod?.Discarded,
            LodBudgetFallbacks = volumeLod?.BudgetFallbacks,
            PeakBalanceAddedBricks = volumeLod?.PeakBalanceAddedBricks,
            PeakActiveByLevel = volumeLod?.PeakActiveByLevel,
            PeakActiveMeshBytes = volumeLod?.PeakActiveMeshBytes,
            PeakFlightTriangles = volumeSettings.HasValue ? peakFlightTriangles : (ulong?)null,
            UploadToFirstPresent = volumeSettings.HasValue ? new
            {
                Samples = waits.Length, P50Ms = WaitPercentile(.5), P95Ms = WaitPercentile(.95),
                P99Ms = WaitPercentile(.99), MaxMs = WaitPercentile(1)
            } : null,
            Publication = publicationTrace.Save(path, volumeLod),
            FlightFramesOutsideActiveCoverage = volumetric ? flight.Count(sample => !sample.CameraCovered) : (int?)null,
            FlightMsOutsideActiveCoverage = volumetric ? flight.Where(sample => !sample.CameraCovered)
                .Sum(sample => sample.FrameMs) : (double?)null,
            graphics.VerifiedCandidates, graphics.VerifiedArenaCopies
        };
        File.WriteAllText(Path.Combine(path, "summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        using var csv = new StreamWriter(Path.Combine(path, "frames.csv"));
        csv.WriteLine("phase,seconds,x,y,z,frame_ms,main_cpu_ms,previous_gpu_ms,resident,target,published,render_meshes," +
            "voxel_payload_bytes,section_key_value_bytes,mesh_payload_bytes,arena_bytes,loaded,evicted,publications,discarded_meshes,jobs," +
            "lod_resident,lod_active,lod_staged,lod_payload_bytes,lod_generated,lod_published,lod_commits,camera_covered");
        foreach (var s in samples)
            csv.WriteLine(FormattableString.Invariant($"{s.Phase},{s.Seconds:F6},{s.Eye.X:F3},{s.Eye.Y:F3},{s.Eye.Z:F3},{s.FrameMs:F6},{s.MainCpuMs:F6},{s.GpuMs:F6},{s.Resident},{s.Target},{s.Published},{s.RenderMeshes},{s.VoxelBytes},{s.KeyValueBytes},{s.MeshBytes},{s.ArenaBytes},{s.Loaded},{s.Evicted},{s.MeshPublications},{s.DiscardedMeshes},{s.Jobs},{s.LodResident},{s.LodActive},{s.LodStaged},{s.LodPayload},{s.LodGenerated},{s.LodPublished},{s.LodCommits},{s.CameraCovered}"));
        Console.WriteLine($"Vertical benchmark complete. Results: {path}");
    }
}
