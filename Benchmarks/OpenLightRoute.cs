using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class OpenLightRoute
{
    internal static int Run(string world, int width, int height, int count, int budget, string mode, string output, VoxelAo? ao, TileLightGrid? tiles = null, bool extended = false, string fixture = "mixed")
    {
        bool quality = mode is "quality" or "quality-cpu" or "receivers", reference = mode == "reference";
        Directory.CreateDirectory(output);
        ISectionGenerator generator = world == "settlement" ? new TorchVillage() : DemoWorlds.Generators.CreateSections(new(1337, world, 1));
        var terrain = new Terrain(generator, sessionMaterials: DemoMaterials.Registry);
        var settings = new VolumeLodSettings(!extended && world == "settlement" ? 256 : 2048, !extended && world == "settlement" ? 128 : 512, VolumeLodStreamer.JobLimit) { Ao = ao };
        var registry = new PointLights();
        var sources = OpenLightScene.Sources(generator, count, scatteredOnly: fixture == "sparse");
        if (fixture != "mixed")
            sources = TileLightChecks.Fixture(sources, fixture);
        foreach (var source in sources) registry.Add(source);
        var frame = new PointLightFrame(registry) { Tiles = tiles, UseTiles = tiles != null, Limit = quality ? 32 : budget, Ambient = .18f, Stabilize = mode is "stable" or "verify" or "fragment" };
        var audit = quality ? new OpenLightQuality(registry, sources, output) { ReceiverCapture = mode == "receivers" ? new(output) : null, TileAudit = tiles == null ? null : new(tiles, sources.Length) } : null;
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = options.VSync = false;
        options.WindowBorder = WindowBorder.Hidden;
        options.Size = new Vector2D<int>(width, height);
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(3, 3);
        var lod = new VolumeLodStreamer(terrain, (mesh, v) => renderer!.SetVolumeMesh(mesh, v), settings, (mesh, v) => renderer!.SetAoMesh(mesh, v))
            { MeasureMeshWork = true };
        var pump = new StreamingPump();
        var gpu = new List<double>();
        var stationaryGpu = new List<double>();
        var interval = new List<double>();
        var selection = new List<double>();
        var candidates = new List<int>();
        var selected = new List<int>();
        long[] histogram = tiles == null ? [] : new long[PointLights.Capacity + 1];
        var rejected = new List<(int Tiles, int Pairs)>();
        long drops = 0, overflow = 0, uploadBytes = 0;
        int overflowFrames = 0, maxUpload = 0;
        long poolDrops = 0;
        double buildMs = 0, uploadMs = 0;
        int step = 0, warm = 0, isolate = 0, changingId = 0, isolatedUploads = 0, flightUploads = 0;
        long initialBytes = 0, isolatedJobs = 0, last = 0, initialJobs = 0, initialRevision = 0, initialOccupancy = 0;
        ulong peakArena = 0;
        var clock = Stopwatch.StartNew();
        int steps = quality ? 141 : 192;
        bool complete = false;
        int pairFrame = 0;
        var litTimes = new List<double>();
        var unlitTimes = new List<double>();
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, terrain.WorldHeight, TerrainDemo.CreateCrosshair(), measure: true,
                terrainMode: mode switch { "verify" => TerrainRenderMode.Verify, "cpu" or "quality-cpu" => TerrainRenderMode.Cpu, _ => TerrainRenderMode.Gpu },
                defaultTextures: true, lighting: reference ? null : frame, voxelAo: ao, enableColorProbe: quality, enableDepthProbe: quality);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
        };
        window.Render += elapsed =>
        {
            if (clock.Elapsed.TotalSeconds > 240) throw new TimeoutException($"Open light route stalled at {step}.");
            var g = renderer!;
            long begin = Stopwatch.GetTimestamp();
            var (eye, direction) = OpenLightScene.Camera(world, Math.Min(step, steps - 1), quality);
            pump.Update(eye, sections, g, false, false, lod);
            pump.Take(false);
            g.AoEye = eye;
            g.AoRadius = lod.ActiveAoRadius;
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            frame.SetCamera(eye, direction, projection);
            var view = Matrix4x4.CreateLookAt(eye, eye + direction, Vector3.UnitY) * projection;
            bool settled = sections.IsSettled && lod.IsSettled(sections.Focus, sections.RefinementBox) && g.PendingMeshCount == 0;
            if (warm < 40)
            {
                if (settled && ++warm == 40)
                {
                    initialBytes = lod.ActiveMeshBytes;
                    initialJobs = lod.MeshJobs;
                    initialRevision = terrain.EditRevision;
                    initialOccupancy = terrain.OccupancyRevision;
                }
                g.Draw(view, out _, lod.DrawList);
                return;
            }
            if (isolate < 48)
            {
                var lamp = sources[0] with { Position = new(eye.X + .05 * isolate, eye.Y - 1, eye.Z - 2) };
                switch (isolate % 4)
                {
                    case 0: changingId = registry.Add(lamp); break;
                    case 1: registry.Update(changingId, lamp); break;
                    case 2: registry.Update(changingId, lamp with { Color = Vector3.UnitZ, Range = 28, Intensity = 70 }); break;
                    case 3: if (!registry.Remove(changingId)) throw new InvalidDataException("Stale lamp ID."); break;
                }
                if (!g.Draw(view, out var idle, lod.DrawList)) throw new InvalidDataException("Stationary draw failed.");
                if (isolate >= 16) stationaryGpu.Add(idle.PreviousGpuMs!.Value);
                isolatedJobs = lod.MeshJobs - initialJobs;
                isolatedUploads += idle.UploadedMeshes;
                if (!settled || isolatedUploads != 0 || terrain.EditRevision != initialRevision ||
                    terrain.OccupancyRevision != initialOccupancy || isolatedJobs != 0)
                    throw new InvalidDataException("Changing only lights triggered terrain work.");
                isolate++;
                return;
            }
            if (mode == "fragment")
            {
                static bool Lit(int index) => index % 4 is 0 or 3;
                frame.Enabled = Lit(pairFrame);
                if (!g.Draw(view, out var pairTiming, lod.DrawList)) return;
                if (!settled || pairTiming.UploadedMeshes != 0 || lod.MeshJobs != initialJobs)
                    throw new InvalidDataException("Paired fragment measurement requires identical settled geometry.");
                // The fence and timestamp belong to the previous submitted frame.
                if (pairFrame > 16)
                    (Lit(pairFrame - 1) ? litTimes : unlitTimes).Add(pairTiming.PreviousGpuMs!.Value);
                if (pairFrame++ == 112)
                {
                    if (litTimes.Count != 48 || unlitTimes.Count != 48) throw new InvalidDataException("Incomplete GPU pairs.");
                    File.WriteAllText(Path.Combine(output, "fragment.json"), JsonSerializer.Serialize(new
                    {
                        world,width,height,count,budget,fixture,g.DeviceName,g.DriverInfo, settings.HorizontalDistance,
                        settings.VerticalDistance, InitialMeshBytes = initialBytes, LitMs = litTimes, UnlitMs = unlitTimes,
                        DeltaMs = litTimes.Average() - unlitTimes.Average()
                    }));
                    complete = true;
                    window.Close();
                }
                return;
            }
            if (quality && !settled)
            {
                g.Draw(view, out _, lod.DrawList);
                return;
            }
            if (!g.Draw(view, out var timing, lod.DrawList)) return;
            if (g.RenderWidth != width || g.RenderHeight != height)
                throw new InvalidDataException("Invalid framebuffer or texture settings.");
            peakArena = Math.Max(peakArena, g.TerrainArenaBytes);
            if (last != 0 && step <= steps)
            {
                interval.Add(Stopwatch.GetElapsedTime(last, begin).TotalMilliseconds);
                gpu.Add(timing.PreviousGpuMs ?? throw new InvalidDataException("No GPU timestamps."));
                last = 0;
            }
            if (step < steps)
            {
                if (quality) audit!.Measure(step, g, frame, eye, direction, projection, view, lod.DrawList);
                else last = begin;
                if (extended)
                {
                    if (tiles != null)
                    {
                        for (int n = 0; n <= tiles.Count; n++) histogram[n] += tiles.Counts[n];
                        rejected.Add((tiles.Overflow, tiles.Dropped));
                        drops += tiles.Dropped;
                        poolDrops += tiles.Clusters?.PoolDrops ?? 0;
                        overflow += tiles.Overflow;
                        if (tiles.Overflow > 0) overflowFrames++;
                        buildMs += tiles.BuildMs;
                    }
                    uploadMs += tiles == null ? Math.Max(0, g.LightUploadMs - g.LightSelectionMs) : g.LightUploadMs;
                    uploadBytes += g.LightUploadBytes;
                    maxUpload = Math.Max(maxUpload, g.LightUploadBytes);
                }
                selection.Add(g.LightSelectionMs);
                candidates.Add(reference ? 0 : tiles?.Count ?? frame.Relevant);
                selected.Add(g.SelectedLights);
                flightUploads += timing.UploadedMeshes;
                step++;
                return;
            }
            if (!settled) return;
            if (!lod.ActiveSeamsMatch() || lod.PeakActiveMeshBytes > VolumeLodStreamer.MeshBytesLimit ||
                peakArena > VolumeLodStreamer.ArenaBytesLimit || terrain.EditRevision != initialRevision ||
                terrain.OccupancyRevision != initialOccupancy) throw new InvalidDataException("Final terrain state mismatch.");
            object? timings = null;
            if (!quality)
            {
                if (interval.Count != steps || gpu.Count != steps) throw new InvalidDataException("Incomplete timings.");
                interval.Sort(); gpu.Sort();
                double P(List<double> samples, double q) => samples[(int)Math.Ceiling(q * samples.Count) - 1];
                timings = new { Frames = steps, GpuMs = gpu.Average(), GpuP95 = P(gpu, .95), SelectionMs = selection.Average(),
                    P50 = P(interval, .5), P95 = P(interval, .95), P99 = P(interval, .99), Max = interval[^1] };
            }
            var bricks = lod.DrawList.Volumes!.Select(v => (v.Brick.Level, v.Brick.Tile.X, v.Brick.BrickY, v.Brick.Tile.Z)).Order();
            using var keys = new MemoryStream();
            using (var writer = new BinaryWriter(keys, System.Text.Encoding.UTF8, leaveOpen: true))
                foreach (var (level, x, y, z) in bricks)
                {
                    writer.Write(level); writer.Write(x); writer.Write(y); writer.Write(z);
                }
            string drawHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(keys.ToArray()));
            object? tileResult = extended ? new { Size = tiles?.Size, Budget = budget, fixture, TileFrames = step,
                CpuArrayBytes = tiles?.CpuArrayBytes, Rejected = rejected.Select(r => new { r.Tiles, r.Pairs }),
                Columns = tiles?.Columns, Rows = tiles?.Rows, ClusterConfig = tiles?.Clusters?.Config, poolDrops, g.TileGpuBytes, MeanBuildMs = buildMs / steps, MeanUploadMs = uploadMs / steps,
                MeanUploadBytes = uploadBytes / (double)steps, maxUpload, drops, overflow, overflowFrames,
                Histogram = histogram[..(Array.FindLastIndex(histogram, n => n != 0) + 1)], Quality = audit?.TileAudit?.Poses } : null;
            var result = new { world, width, height, count, budget, mode, Ao = ao != null, g.DeviceName, g.DriverInfo,
                settings.HorizontalDistance, settings.VerticalDistance, Planner = settings.Planner.ToString(), settings.LocalPublication,
                Culling = g.TerrainMode.ToString(), g.TextureMetrics, g.LightBufferBytes, g.EmissionBytes,
                Candidates = candidates.Average(), Selected = selected.Average(), StationaryMutations = isolate,
                InitialMeshBytes = initialBytes, StationaryGpuMs = stationaryGpu.Average(), FinalDrawKeys = drawHash, IsolatedMeshJobs = isolatedJobs, IsolatedMeshUploads = isolatedUploads, EditRevisionDelta = terrain.EditRevision - initialRevision,
                OccupancyRevisionDelta = terrain.OccupancyRevision - initialOccupancy, FlightUploads = flightUploads,
                RouteMeshJobs = lod.MeshJobs - initialJobs, FinalMeshBytes = lod.ActiveMeshBytes, peakArena, lod.PeakActiveMeshBytes,
                lod.BudgetFallbacks, lod.AoFallbacks, g.VerifiedCandidates, timings, TileExperiment = tileResult, Quality = audit?.Results };
            File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result));
            complete = true;
            window.Close();
        };
        try { VulkanWindow.Run(window); return complete ? 0 : 1; }
        finally { lod.Dispose(); sections.Dispose(); renderer?.Dispose(); }
    }
}
