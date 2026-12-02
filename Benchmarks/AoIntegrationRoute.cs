using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class AoIntegrationRoute
{
    internal static int Run(string world, int width, int height, string directory, string mode,
        VolumeLodSettings settings, int detail, int vertical)
    {
        Directory.CreateDirectory(directory);
        var terrain = new Terrain(DemoWorlds.Generators.CreateSections(new(1337, world, 1)),
            retainUnloadedEdits: true, sessionMaterials: DemoMaterials.Registry);
        var edit = world == "vertical" ? new Cell(0, 320, -3) :
            new Cell(0, 63 - BitOperations.LeadingZeroCount(new AlpineTerrain(1337).SampleColumn(0, 0).Solid), 0);
        var start = edit.Position + new Vector3(3.5f, 9.5f, 6.5f);
        var direction = Vector3.Normalize(edit.Position + new Vector3(.5f, 1, .5f) - start);
        var east = start + new Vector3(33, 0, 0);
        var far = start + new Vector3(81, 16, -24);
        var remote = world == "vertical" ? new Vector3(414, -117, -372) : start + new Vector3(600, 60, -500);
        Vector3[] stops = [start, east, far, remote, start];

        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.WindowBorder = WindowBorder.Hidden;
        options.VSync = false;
        options.Size = new Vector2D<int>(width, height);
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        using var window = Window.Create(options);
        using var near = new SectionStreamer(terrain, null);
        near.SetRadii(detail, vertical);
        VulkanRenderer? renderer = null;
        using var lod = new VolumeLodStreamer(terrain, (mesh, v) => renderer!.SetVolumeMesh(mesh, v), settings,
            (mesh, v) => renderer!.SetAoMesh(mesh, v))
        { MeasureMeshWork = true };
        if (mode == "pilot")
        {
#if VOXEL_AO_PILOT
            lod.ReferenceAoMesher = true;
#else
            throw new ArgumentException("The archived reference requires the AoPilot configuration.");
#endif
        }
        var pump = new StreamingPump();
        var frames = new List<double>();
        var flightFrames = new List<double>();
        var gpu = new List<double>();
        var editTimes = new List<double>();
        var checkpoints = new List<object>();
        var captures = new List<object>();
        var clock = Stopwatch.StartNew();
        int stop = 0, steadyFrames = 0, flightFrame = 0, editNumber = 0;
        long last = 0, arrival = 0, editStart = 0;
        uint original = 0;
        VolumeMesh? preEditMesh = null;
        byte[]? originalImage = null;
        ulong peakBytes = 0, peakArena = 0, peakResidentBytes = 0, peakStagedBytes = 0;
        int peakMasks = 0;
        long peakPayload = 0;
        double measuredSeconds = 0;
        var eye = start;
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, terrain.WorldHeight, TerrainDemo.CreateCrosshair(), measure: true,
                terrainMode: mode == "pilot" ? TerrainRenderMode.Gpu : Enum.Parse<TerrainRenderMode>(mode, true),
                enableColorProbe: true, enableDepthProbe: true, defaultTextures: true, voxelAo: settings.Ao);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            arrival = Stopwatch.GetTimestamp();
        };
        Matrix4x4 Matrix(Vector3 camera)
        {
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, renderer!.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            return Matrix4x4.CreateLookAt(camera, camera + direction, Vector3.UnitY) * projection;
        }
        void Capture(int index)
        {
            var g = renderer!;
            // Lock the view, vary the AO observer separately from the actually published topology.
            byte[] Image(Vector3 observer, float strength, bool depth)
            {
                g.AoEye = observer;
                g.AoStrength = strength;
                g.ProbeColor = true;
                if (depth) g.ProbeNextFrameDepth();
                if (!g.Draw(Matrix(start), out _, lod.DrawList)) throw new InvalidOperationException("Capture failed.");
                return g.ReadFrameColor();
            }
            float strength = settings.Ao?.Strength ?? 0;
            var baseline = Image(start, 0, true);
            var depths = g.ReadFrameDepth();
            var common = Image(start, strength, false);
            var moving = Image(eye, strength, false);
            if (index == 0 && mode == "verify")
            {
                File.WriteAllBytes(Path.Combine(directory, "shading-off.rgba"), baseline);
                File.WriteAllBytes(Path.Combine(directory, "shading-on.rgba"), common);
                // Keep topology, projection, surface and exposure fixed. Only move the AO observer.
                using var rangeFile = File.Create(Path.Combine(directory, "range.gz"));
                using var range = new GZipStream(rangeFile, CompressionLevel.Fastest);
                using var samples = new BinaryWriter(range);
                int steps = g.AoRadius + 24;
                samples.Write(steps);
                for (int step = 0; step <= steps; step++)
                {
                    var color = step == 0 ? common : Image(start + Vector3.UnitX * step, strength, false);
                    for (int y = 2; y < height; y += 8)
                        for (int x = 2; x < width; x += 8)
                            samples.Write(color, (y * width + x) * 4, 3);
                }
            }
            int center = (height / 2) * width + width / 2;
            if (Math.Abs(depths[center] - .0001f) > 1e-7f || Math.Abs(depths[center + 8] - .0002f) > 1e-7f)
                throw new InvalidDataException("Reticle depth changed.");
            using var file = File.Create(Path.Combine(directory, $"view-{index}.gz"));
            using var gz = new GZipStream(file, CompressionLevel.Fastest);
            using var writer = new BinaryWriter(gz);
            for (int y = 2; y < height; y += 8)
                for (int x = 2; x < width; x += 8)
                {
                    int i = y * width + x;
                    writer.Write(depths[i]);
                    writer.Write(baseline, 4 * i, 3);
                    writer.Write(common, 4 * i, 3);
                    writer.Write(moving, 4 * i, 3);
                }
            g.AoEye = eye;
            g.AoStrength = strength;
            if (index == 0) originalImage = common;
            captures.Add(new { Stop = index, Samples = ((height + 5) / 8) * ((width + 5) / 8) });
        }
        window.Render += elapsed =>
        {
            if (clock.Elapsed.TotalSeconds > 180) throw new TimeoutException($"AO route stalled at stop {stop}, jobs {lod.InFlight}.");
            var g = renderer!;
            long begin = Stopwatch.GetTimestamp();
            if (stop > 0 && flightFrame < 16)
            {
                // Short reversal while earlier work is still in flight, then teleport on legs 3 and 4.
                float t = ++flightFrame / 16f;
                if (stop >= 3) { t = 1; flightFrame = 16; }
                else if (flightFrame <= 8) t = flightFrame <= 4 ? t : (8 - flightFrame) / 16f;
                eye = Vector3.Lerp(stops[stop - 1], stops[stop], t);
                if (flightFrame == 16) arrival = begin;
            }
            pump.Update(eye, near, g, false, false, lod);
            pump.Take(false);
            g.AoEye = eye;
            g.AoRadius = lod.ActiveAoRadius;
            bool settled = (stop == 0 || flightFrame >= 16) && near.IsSettled &&
                lod.IsSettled(near.Focus, near.RefinementBox) && g.PendingMeshCount == 0;
            bool presentEdit = editStart != 0 && lod.ActiveMeshAt(SectionCoord.FromCell(edit)) is { } current &&
                current != preEditMesh && g.HasVolumeMesh(current);
            if (presentEdit) g.ProbeColor = true;
            if (!g.Draw(Matrix(eye), out var timing, lod.DrawList)) return;
            if (g.RenderWidth != width || g.RenderHeight != height) throw new InvalidDataException($"Framebuffer {g.RenderWidth}x{g.RenderHeight}.");
            if (last != 0)
            {
                double ms = Stopwatch.GetElapsedTime(last, begin).TotalMilliseconds;
                frames.Add(ms);
                if (stop > 0) flightFrames.Add(ms);
                measuredSeconds += ms / 1000;
                if (timing.PreviousGpuMs.HasValue) gpu.Add(timing.PreviousGpuMs.Value);
            }
            last = begin;
            peakArena = Math.Max(peakArena, g.TerrainArenaBytes);
            peakResidentBytes = Math.Max(peakResidentBytes, g.MeshMemoryBytes);
            peakStagedBytes = Math.Max(peakStagedBytes, checked(g.MeshMemoryBytes - (ulong)lod.ActiveMeshBytes));
            peakMasks = Math.Max(peakMasks, lod.Sources?.Count ?? 0);
            if (presentEdit)
            {
                editTimes.Add(Stopwatch.GetElapsedTime(editStart).TotalMilliseconds);
                var pixels = g.ReadFrameColor();
                if (pixels.AsSpan().SequenceEqual(originalImage) != (editNumber % 2 == 0))
                    throw new InvalidDataException("Submitted edit or undo has the wrong image.");
                editStart = 0;
                last = 0;
            }
            if (!settled) return;
            if (steadyFrames == 0)
            {
                var bytes = g.MeasureSelectedMeshBytes(lod.DrawList);
                peakBytes = Math.Max(bytes, peakBytes);
                peakPayload = Math.Max(peakPayload, lod.Sources?.Payload ?? 0);
                if (!lod.ActiveSeamsMatch() || bytes > (ulong)VolumeLodStreamer.MeshBytesLimit ||
                    peakArena > (ulong)VolumeLodStreamer.ArenaBytesLimit || peakMasks > (settings.Ao?.MaskLimit ?? 0))
                    throw new InvalidDataException("Invalid seams or residency budget.");
                checkpoints.Add(new
                {
                    Stop = stop,
                    lod.AoFallbacks,
                    lod.AoRadiusClamps,
                    lod.BudgetFallbacks,
                    RecoveryMs = Stopwatch.GetElapsedTime(arrival).TotalMilliseconds,
                    VertexBytes = bytes,
                    Triangles = bytes / 48,
                    lod.ActiveAoRadius,
                    lod.Generated,
                    lod.Published,
                    MaskCount = lod.Sources?.Count ?? 0,
                    MaskPayload = lod.Sources?.Payload ?? 0
                });
                if (stop <= 2 || stop == 4) Capture(stop);
                last = 0;
            }
            steadyFrames++;
            if (stop == 0 && steadyFrames >= 24 && editNumber < 4 && editStart == 0)
            {
                if (editNumber == 0) original = terrain.Get(edit);
                uint replacement = editNumber++ % 2 == 0 ? (original != 0 ? 0u : DemoMaterials.Marker) : original;
                preEditMesh = lod.ActiveMeshAt(SectionCoord.FromCell(edit));
                editStart = Stopwatch.GetTimestamp();
                if (!near.Edit(edit, replacement)) throw new InvalidOperationException("Route edit rejected.");
                lod.Invalidate(edit);
                return;
            }
            if (steadyFrames == 64)
            {
                steadyFrames = flightFrame = 0;
                if (++stop == stops.Length) window.Close();
            }
        };
        try
        {
            VulkanWindow.Run(window);
            if (stop != stops.Length || editTimes.Count != 4) throw new InvalidDataException("Incomplete route.");
            frames.Sort(); gpu.Sort(); flightFrames.Sort();
            static double P(List<double> values, double q) => values[(int)Math.Ceiling(q * values.Count) - 1];
            var result = new
            {
                World = world,
                Mode = mode,
                width,
                height,
                detail,
                vertical,
                settings.HorizontalDistance,
                settings.VerticalDistance,
                Planner = settings.Planner.ToString(),
                settings.AsyncPlanning,
                Publication = settings.LocalPublication ? "local" : "full",
                Culling = renderer!.TerrainMode.ToString(),
                settings.Ao,
                renderer!.DeviceName,
                renderer.DriverInfo,
                renderer.TextureMetrics,
                renderer.VerifiedArenaCopies,
                renderer.VerifiedCandidates,
                Frames = frames.Count,
                FrameP50 = P(frames, .5),
                FrameP95 = P(frames, .95),
                FrameP99 = P(frames, .99),
                FrameMax = frames[^1],
                FlightP50 = P(flightFrames, .5),
                FlightP95 = P(flightFrames, .95),
                FlightP99 = P(flightFrames, .99),
                FlightP999 = P(flightFrames, .999),
                FlightMax = flightFrames[^1],
                FlightCount = flightFrames.Count,
                FlightOver1667 = flightFrames.Count(t => t > 1000d / 60),
                GpuMean = gpu.Average(),
                GpuP95 = P(gpu, .95),
                EditMs = editTimes,
                lod.Generated,
                lod.Published,
                PublishedPerSecond = lod.Published / measuredSeconds,
                lod.MeshJobs,
                lod.MeshWorkMs,
                lod.MeshAllocations,
                MeshTemporaryBytes = lod.MeshAllocations - lod.MeshReturnedBytes,
                WorkerPoolPeakBytes = SectionMeshWork.Memory.PeakBytes,
                lod.AoMeshJobs,
                lod.AoUploadBytes,
                MaskBuilds = lod.Sources?.Builds ?? 0,
                MaskBuildMs = lod.Sources?.BuildMs ?? 0,
                peakMasks,
                peakPayload,
                peakBytes,
                lod.PeakActiveMeshBytes,
                peakStagedBytes,
                peakResidentBytes,
                peakArena,
                lod.AoFallbacks,
                lod.AoRadiusClamps,
                lod.BudgetFallbacks,
                Checkpoints = checkpoints,
                Captures = captures
            };
            File.WriteAllText(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        finally { renderer?.Dispose(); }
    }
}
