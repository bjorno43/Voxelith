using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class LegacyVolumeBenchmark(int seed, string generator, bool volumetric, int horizontalRadius,
    int verticalRadius, bool verify, bool localPublication, bool asyncPlanning, VolumePlannerVariant planner,
    VolumeErrorSamples? errorSamples)
{
    private const float LegSeconds = 3;
    private const int HorizontalDistance = 2048;
    private static readonly VolumeLodSettings Coverage = new(HorizontalDistance, 512, VolumeLodStreamer.JobLimit);
    private static readonly Vector3 FlightHeading = Vector3.Normalize(new(.18f, -.11f, -1));
    private readonly Terrain terrain = new(DemoWorlds.Generators.CreateSections(new(seed, generator, 1)), retainUnloadedEdits: true, sessionMaterials: DemoMaterials.Registry);
    private readonly StreamingPump pump = new();
    private readonly PublicationTrace publicationTrace = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<Sample> samples = [];
    private readonly List<double> editsMs = [];
    private readonly List<double> publicationWaits = [];
    private readonly Dictionary<Geometry, long> uploaded = [];
    private readonly int[] activePeak = new int[7], residentPeak = new int[7];
    private VulkanRenderer? renderer;
    private TerrainStreamer? columns;
    private LodStreamer? columnLod;
    private SectionStreamer? sections;
    private VolumeLodStreamer? volumeLod;
    private Cell editCell;
    private Material original, replacement;
    private Vector3 start, editFace, eye;
    private Geometry? editMesh;
    private long editStarted, lastFrame;
    private double? settledAt, firstCoverage, flightAt, finishedAt;
    private double? firstDetail;

    private readonly record struct Geometry(ChunkCoord Column, int Level, long VolumeId = 0)
    {
        public static Geometry Near(ChunkCoord coord) => new(coord, -1);
        public static Geometry Lod(LodTile tile) => new(tile.OriginChunk, tile.Level);
        public static Geometry Volume(long id) => new(default, -2, id);
    }

    private readonly record struct Sample(string Phase, double Seconds, Vector3 Eye, double FrameMs, double CpuMs,
        double? GpuMs, int Active, int Resident, long VoxelBytes, long GridBytes, ulong ActiveMeshBytes, ulong OtherMeshBytes,
        ulong ArenaBytes, ulong Triangles, long NearLoaded, long Grids, long Uploads);

    private long uploads;

    public static int Run(int seed, string generator, bool volumetric, int horizontalRadius, int verticalRadius,
        bool verify = false, bool localPublication = false, bool asyncPlanning = true,
        VolumePlannerVariant planner = VolumePlannerVariant.Incremental, VolumeErrorSamples? errorSamples = null) =>
        new LegacyVolumeBenchmark(seed, generator, volumetric, horizontalRadius, verticalRadius, verify, localPublication,
            asyncPlanning, planner, errorSamples).Execute();

    private int Execute()
    {
        SectionWorkStudy.Begin();
        // A shared, immutable edit fixture for the two render paths. The XZ coordinate lies on a chunk corner.
        for (int y = terrain.Bounds.MaxYExclusive - 1; y >= 0; y--)
        {
            editCell = new(0, y, 0);
            original = terrain.SectionGenerator.Sample(editCell);
            if (original != VoxelMaterial.Air)
                break;
        }
        if (original == VoxelMaterial.Air)
            throw new InvalidOperationException("The shared benchmark edit has no terrain.");
        editFace = editCell.Position + new Vector3(.5f, 1, .5f);
        eye = start = new(3.5f, Math.Max(47, editCell.Y + 8), 6.5f);

        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(1920, 1080);
        options.UpdatesPerSecond = 240;
        options.FramesPerSecond = 0;
        options.VSync = false;
        using var window = Window.Create(options);
        using var oldLod = volumetric ? null : new LodStreamer(terrain, PublishColumnLod, incremental: true, batched: true);
        using var oldNear = volumetric ? null : new TerrainStreamer(terrain, PublishColumn, oldLod!.Invalidate,
            incremental: true, batched: true);
        using var newLod = volumetric ? new VolumeLodStreamer(terrain, PublishVolume,
            Coverage with { LocalPublication = localPublication, AsyncPlanning = asyncPlanning, Planner = planner,
#if VOLUME_QUALITY_PILOT
                ErrorSamples = errorSamples,
#endif
            }) : null;
        if (newLod != null) newLod.OnAsyncPlan = publicationTrace.RecordAsyncPlan;
        using var newNear = volumetric ? new SectionStreamer(terrain, null) : null;
        oldNear?.SetDetailRadius(horizontalRadius);
        newNear?.SetRadii(horizontalRadius, verticalRadius);
        (columnLod, columns, volumeLod, sections) = (oldLod, oldNear, newLod, newNear);
        window.Load += () =>
        {
            renderer = new VulkanRenderer(window, DemoMaterials.Registry, terrain.WorldHeight, [], measure: true,
                terrainMode: verify ? TerrainRenderMode.Verify : TerrainRenderMode.Gpu);
            if (volumetric)
                renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            renderer.OnColumnMeshUploaded = coord => MarkUpload(Geometry.Near(coord));
            renderer.OnLodMeshUploaded = tile => MarkUpload(Geometry.Lod(tile));
            renderer.OnVolumeMeshUploaded = id => MarkUpload(Geometry.Volume(id));
            clock.Restart();
        };
        window.Update += _ => Update();
        window.Render += _ =>
        {
            if (Render())
                window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            if (renderer == null || finishedAt == null || editsMs.Count != 4)
                throw new InvalidOperationException("The compatibility benchmark ended early.");
            renderer.FinishGpuTiming();
            if (verify && renderer.VerifiedCandidates == 0)
                throw new InvalidOperationException("No GPU candidates were checked.");
            Save(renderer);
            return 0;
        }
        finally
        {
            renderer?.Dispose();
        }
    }

    private void Update()
    {
        double elapsed = clock.Elapsed.TotalSeconds;
        if (elapsed > 120)
            throw new TimeoutException("The compatibility benchmark did not complete.");
        if (flightAt is double begin)
        {
            double time = elapsed - begin;
            var east = start + new Vector3(205, 0, 0);
            var ridge = start + new Vector3(-178, 18, -302);
            eye = time switch
            {
                < LegSeconds => Vector3.Lerp(start, east, (float)time / LegSeconds),
                < 2 * LegSeconds => Vector3.Lerp(east, ridge, ((float)time - LegSeconds) / LegSeconds),
                < 3 * LegSeconds => Vector3.Lerp(ridge, start, ((float)time - 2 * LegSeconds) / LegSeconds),
                _ => start
            };
        }
        else if (settledAt is double settled && editsMs.Count < 4 && editStarted == 0 &&
                 elapsed >= settled + .25 + .35 * editsMs.Count)
        {
            replacement = editsMs.Count % 2 == 0 ? DemoMaterials.Marker : original;
            editMesh = null;
            editStarted = Stopwatch.GetTimestamp();
            EditChain.Begin(editStarted, editCell);
            if (editsMs.Count == 0 && terrain.Cast(eye, Vector3.Normalize(editFace - eye), 64)?.Hit != editCell)
                throw new InvalidOperationException("The shared benchmark edit is occluded.");
            if (!(sections?.Edit(editCell, replacement) ?? columns!.Edit(editCell, replacement)))
                throw new InvalidOperationException("Could not edit the shared benchmark voxel.");
            volumeLod?.Invalidate(editCell);
        }

        if (sections != null)
            pump.Update(eye, sections, renderer!, trace: true, profile: true, volumeLod);
        else
            pump.Update(eye, columns!, columnLod!, renderer!, trace: true, profile: true);
    }

    private bool Render()
    {
        var graphics = renderer!;
        long began = Stopwatch.GetTimestamp();
        var frame = pump.Take(trace: true);
        var phases = frame.Phases;
        columnLod?.RefreshCut(ref phases);
        var cut = volumeLod?.DrawList ?? columnLod!.DrawList;
        var direction = flightAt.HasValue ? FlightHeading : Vector3.Normalize(editFace - eye);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, graphics.AspectRatio, .1f, Coverage.FarClip);
        projection.M22 = -projection.M22;
        var matrix = Matrix4x4.CreateLookAt(eye, eye + direction, Vector3.UnitY) * projection;
        long drawStart = Stopwatch.GetTimestamp();
        if (!graphics.Draw(matrix, out var timing, cut, null, true, ref phases))
            return false;
        double drawMs = Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;

        Span<int> active = stackalloc int[7], resident = stackalloc int[7];
        active.Clear();
        resident.Clear();
        long now = Stopwatch.GetTimestamp();
        bool editedVisible = false;
        if (volumeLod != null)
        {
            foreach (var brick in volumeLod.ResidentBricks)
                resident[brick.Level]++;
            if (volumeLod.Coverage != null)
                foreach (var brick in volumeLod.Coverage)
                    active[brick.Level]++;
            foreach (var mesh in cut.Volumes!)
            {
                if (!graphics.HasVolumeMesh(mesh))
                    throw new InvalidOperationException("The active volumetric cut contains an unuploaded mesh.");
                editedVisible |= See(Geometry.Volume(mesh.Id), now);
            }
        }
        else
        {
            resident[0] = terrain.LoadedCount;
            active[0] = cut.Chunks.Count;
            foreach (var tile in columnLod!.ResidentTiles)
                resident[tile.SamplingLevel]++;
            foreach (var tile in cut.Tiles)
            {
                active[tile.SamplingLevel]++;
                See(Geometry.Lod(tile), now);
            }
            foreach (var coord in cut.Chunks)
                editedVisible |= See(Geometry.Near(coord), now);
        }
        int activeCount = 0, residentCount = 0;
        for (int i = 0; i < active.Length; i++)
        {
            activeCount += active[i];
            residentCount += resident[i];
            activePeak[i] = Math.Max(activePeak[i], active[i]);
            residentPeak[i] = Math.Max(residentPeak[i], resident[i]);
        }
        ulong meshBytes = graphics.MeasureSelectedMeshBytes(cut);
        double elapsed = clock.Elapsed.TotalSeconds;
        string phase = flightAt is double launch ? elapsed - launch < 3 * LegSeconds ? "flight" : "recover" :
            settledAt.HasValue ? "edits" : "load";
        var storage = terrain.MeasureSectionStorage();
        double frameMs = lastFrame == 0 ? 0 : Stopwatch.GetElapsedTime(lastFrame, began).TotalMilliseconds;
        publicationTrace.Add(phase, elapsed, frameMs, graphics, volumeLod, meshBytes, frame.Workload.Ms, timing, phases, drawMs);
        samples.Add(new(phase, elapsed, eye, frameMs,
            frame.Workload.Ms + timing.UploadMs + timing.RecordAndSubmitMs, timing.PreviousGpuMs, activeCount, residentCount,
            storage.VoxelPayloadBytes, volumeLod?.GridPayload ?? 0, meshBytes, graphics.MeshMemoryBytes - meshBytes,
            graphics.TerrainArenaBytes, graphics.ProfileSubmission.Triangles, sections?.Loaded ?? columns!.Loaded,
            volumeLod?.Generated ?? 0, uploads));
        lastFrame = began;
        if (meshBytes != 0 && firstCoverage == null)
            firstCoverage = elapsed;
        if (volumeLod?.ActiveMeshAt(SectionCoord.FromCell(editCell)) is { Brick.Level: 0 } && firstDetail == null)
            firstDetail = elapsed;
        bool ready = graphics.PendingMeshCount == 0 && (sections != null ?
            sections.IsSettled && volumeLod!.IsSettled(sections.Focus, sections.RefinementBox) :
            columns!.IsSettled && columnLod!.IsSettled);
        if (ready && settledAt == null)
            settledAt = elapsed;
        if (editStarted != 0 && editedVisible)
        {
            EditChain.End();
            editsMs.Add(Stopwatch.GetElapsedTime(editStarted, now).TotalMilliseconds);
            editStarted = 0;
            if (editsMs.Count == 4)
                flightAt = elapsed;
        }
        if (phase != "recover" || !ready || eye != start)
            return false;
        if (!terrain.TryGet(editCell, out var restored) || restored != original)
            throw new InvalidOperationException("The shared edit did not survive the route and reload.");
        finishedAt = elapsed;
        return true;
    }

    private void MarkUpload(Geometry key)
    {
        uploaded[key] = Stopwatch.GetTimestamp();
        uploads++;
    }

    private bool See(Geometry key, long now)
    {
        if (!uploaded.Remove(key, out long time))
            return false;
        publicationWaits.Add(Stopwatch.GetElapsedTime(time, now).TotalMilliseconds);
        return key == editMesh && time >= editStarted;
    }

    private void PublishColumn(ChunkCoord coord, Vertex[] vertices)
    {
        renderer!.SetMesh(coord, vertices);
        bool loaded = terrain.IsLoaded(coord);
        columnLod!.FineChanged(coord, loaded);
        var key = Geometry.Near(coord);
        if (vertices.Length == 0) uploaded.Remove(key);
        if (editStarted != 0 && coord == ChunkCoord.FromCell(editCell) && ContainsEditFace(coord.Origin, vertices))
            editMesh = key;
    }

    private void PublishColumnLod(LodTile tile, Vertex[] vertices)
    {
        renderer!.SetLodMesh(tile, vertices);
        if (vertices.Length == 0) uploaded.Remove(Geometry.Lod(tile));
    }

    private void PublishVolume(VolumeMesh mesh, Vertex[] vertices)
    {
        renderer!.SetVolumeMesh(mesh, vertices);
        var key = Geometry.Volume(mesh.Id);
        if (vertices.Length == 0) uploaded.Remove(key);
        if (editStarted != 0 && mesh.Brick.Level == 0 && mesh.Brick.First == SectionCoord.FromCell(editCell) &&
            ContainsEditFace(mesh.Brick.Origin, vertices))
            editMesh = key;
    }

    private bool ContainsEditFace(Cell origin, Vertex[] vertices)
    {
        var point = editFace - origin.Position;
        uint surface = (uint)(replacement << 3 | 2);
        for (int i = 0; i < vertices.Length; i += 6)
            if (vertices[i].Surface == surface && Vector3.Clamp(point, Vector3.Min(vertices[i].Position,
                vertices[i + 2].Position), Vector3.Max(vertices[i].Position, vertices[i + 2].Position)) == point)
                return true;
        return false;
    }

    private void Save(VulkanRenderer graphics)
    {
        string mode = volumetric ? localPublication ? "volume-local" : "volume" : "legacy";
        if (volumetric && asyncPlanning) mode += planner == VolumePlannerVariant.Full ? "-async" : $"-{planner.ToString().ToLowerInvariant()}";
        if (errorSamples != null) mode += $"-error{errorSamples.Threshold}";
        string path = Path.GetFullPath(Path.Combine("artifacts", "benchmarks",
            $"compat-{generator}-{mode}-{(verify ? "verify-" : "")}{horizontalRadius}-{verticalRadius}-{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}"));
        Directory.CreateDirectory(path);
        var flight = samples.Where(sample => sample.Phase == "flight").ToArray();
        var frameMs = flight.Select(sample => sample.FrameMs).Order().ToArray();
        var waits = publicationWaits.Order().ToArray();
        double Pct(double[] values, double percentile) => values[(int)Math.Ceiling(values.Length * percentile) - 1];
        var summary = new
        {
            EditChainEvents = EditChain.Completed, SectionWork = SectionWorkStudy.Report(terrain, volumeLod),
            Route = "legacy-volume-match-v1", Generator = generator, Seed = seed, Mode = mode, Verify = verify,
            HorizontalDistance, Coverage.VerticalDistance, Coverage.FarClip, HorizontalDetailRadius = horizontalRadius,
            VerticalDetailRadius = volumetric ? verticalRadius : (int?)null, terrain.Bounds,
            graphics.TextureMetrics, graphics.DeviceName, graphics.DriverInfo, graphics.RenderWidth, graphics.RenderHeight,
            Culling = graphics.TerrainMode.ToString(), PresentMode = graphics.PresentMode.ToString(),
            EditCell = editCell, EditToPresentMs = editsMs, FirstCoverageSeconds = firstCoverage,
            FirstDetailSeconds = firstDetail, InitialLoadSeconds = settledAt,
            RecoverySeconds = Math.Max(0, finishedAt!.Value - flightAt!.Value - 3 * LegSeconds),
            FlightFrames = flight.Length, P50Ms = Pct(frameMs, .5), P95Ms = Pct(frameMs, .95),
            P99Ms = Pct(frameMs, .99), P999Ms = Pct(frameMs, .999), LongestMs = frameMs[^1],
            MeanMainCpuMs = flight.Average(sample => sample.CpuMs), MeanGpuMs = flight.Average(sample => sample.GpuMs),
            ActivePeakByLevel = activePeak, ResidentPeakByLevel = residentPeak,
            PeakActive = samples.Max(sample => sample.Active), PeakResident = samples.Max(sample => sample.Resident),
            PeakTriangles = flight.Max(sample => sample.Triangles), PeakVoxelBytes = samples.Max(sample => sample.VoxelBytes),
            PeakGridBytes = samples.Max(sample => sample.GridBytes), PeakActiveMeshBytes = samples.Max(sample => sample.ActiveMeshBytes),
            PeakOtherUploadedMeshBytes = samples.Max(sample => sample.OtherMeshBytes),
            PeakLiveMeshBytes = samples.Max(sample => sample.ActiveMeshBytes + sample.OtherMeshBytes),
            PeakArenaBytes = samples.Max(sample => sample.ArenaBytes),
            NearLoadUnit = volumetric ? "sections" : "columns",
            FlightNearLoadsPerSecond = (flight[^1].NearLoaded - flight[0].NearLoaded) / (3 * LegSeconds),
            FlightGridsPerSecond = (flight[^1].Grids - flight[0].Grids) / (3 * LegSeconds),
            FlightUploadsPerSecond = (flight[^1].Uploads - flight[0].Uploads) / (3 * LegSeconds),
            PublicationSamples = waits.Length, UploadToPresentP50Ms = Pct(waits, .5), UploadToPresentP95Ms = Pct(waits, .95),
            UploadToPresentP99Ms = Pct(waits, .99), Publication = publicationTrace.Save(path, volumeLod),
            PeakBalanceAddedBricks = volumeLod?.PeakBalanceAddedBricks, BudgetFallbacks = volumeLod?.BudgetFallbacks,
            graphics.VerifiedCandidates, graphics.VerifiedArenaCopies
        };
        File.WriteAllText(Path.Combine(path, "summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        using var csv = new StreamWriter(Path.Combine(path, "frames.csv"));
        csv.WriteLine("phase,seconds,x,y,z,frame_ms,main_cpu_ms,previous_gpu_ms,active,resident,voxel_bytes,grid_bytes," +
            "active_mesh_bytes,other_uploaded_mesh_bytes,arena_bytes,triangles,near_loaded,grids,uploads");
        foreach (var s in samples)
            csv.WriteLine(FormattableString.Invariant($"{s.Phase},{s.Seconds:F6},{s.Eye.X:F3},{s.Eye.Y:F3},{s.Eye.Z:F3},{s.FrameMs:F6},{s.CpuMs:F6},{s.GpuMs:F6},{s.Active},{s.Resident},{s.VoxelBytes},{s.GridBytes},{s.ActiveMeshBytes},{s.OtherMeshBytes},{s.ArenaBytes},{s.Triangles},{s.NearLoaded},{s.Grids},{s.Uploads}"));
        Console.WriteLine($"Compatibility benchmark complete. Results: {path}");
    }
}
