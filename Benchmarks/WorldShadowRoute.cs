using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class WorldShadowRoute
{
    internal static int Run(string[] args, VoxelAo? ao)
    {
        if (args is not ["alpine" or "vertical", "1080" or "1420", "8" or "32", "reference" or "off" or "128" or "256" or "512", var output, .. var options]
            || options is not ([] or ["verify"])) return 2;
        bool on = args[3] is not ("reference" or "off"), verify = options.Length == 1;
        int budget = int.Parse(args[2]);
        var (width, height) = args[1] == "1080" ? (1920, 1080) : (3440, 1420);
        var generator = DemoWorlds.Generators.CreateSections(new(1337, args[0], 1));
        var terrain = new Terrain(generator, retainUnloadedEdits: true, sessionMaterials: DemoMaterials.Registry);
        var settings = new VolumeLodSettings(2048, 512, VolumeLodStreamer.JobLimit) { Ao = ao };
        var edit = new Cell(2, ShadowScene.Top(generator, 2, -8) + 1, -8);
        var target = edit.Position + new Vector3(.5f);
        var home = target + new Vector3(7, 11, 16);
        var registry = new PointLights();
        var primary = new PointLight(new(target.X - 3, target.Y + 6, target.Z), new(1, .6f, .32f), 85, 30) { CastsShadow = true };
        int id = registry.Add(primary);
        for (int i = 1; i < 32; i++)
        {
            double angle = i * Math.Tau / 31;
            var p = primary.Position;
            p.X += (4 + i % 8) * Math.Cos(angle);
            p.Z += (4 + i % 8) * Math.Sin(angle);
            p.Y += i % 3;
            registry.Add(new(p, i % 2 == 0 ? new(.32f, .48f, 1) : new(1, .38f, .16f), 6 + i % 8, 24));
        }

        var opt = WindowOptions.DefaultVulkan;
        opt.WindowBorder = WindowBorder.Hidden;
        opt.IsVisible = opt.VSync = false;
        opt.Size = new Vector2D<int>(width, height);
        opt.UpdatesPerSecond = opt.FramesPerSecond = 0;
        using var window = Window.Create(opt);
        VulkanRenderer? renderer = null;
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(3, 3);
        var lod = new VolumeLodStreamer(terrain, (key, vertices) => renderer!.SetVolumeMesh(key, vertices), settings,
            (key, vertices) => renderer!.SetAoMesh(key, vertices));
        var maps = new PointShadowMaps(lod, terrain.Bounds, registry, on ? int.Parse(args[3]) : 256) { Enabled = on };
        var lights = new PointLightFrame(registry) { Shadows = args[3] == "reference" ? null : maps, Limit = budget, Stabilize = true, Ambient = .18f };
        var pump = new StreamingPump();
        const int Frames = 144;
        var samples = new List<object>(3 * Frames);
        var transitions = new List<object>();
        var edits = new List<object>();
        var clock = Stopwatch.StartNew();
        int warm = 0, step = 0, transition = 0, transientFrames = 0, missing = 0, partial = 0, updates = 0;
        int isolatedUploads = 0;
        long isolatedJobs = 0, baselineJobs = 0, baselineRevision = 0, baselineOccupancy = 0, baselineBytes = 0;
        long previous = 0, started = 0;
        object? previousSample = null;
        bool complete = false;
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, terrain.WorldHeight, [], measure: true,
                terrainMode: verify ? TerrainRenderMode.Verify : TerrainRenderMode.Gpu, lighting: lights, voxelAo: ao, defaultTextures: true);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
        };
        window.Render += elapsed =>
        {
            if (clock.Elapsed.TotalSeconds > 240) throw new TimeoutException($"World shadow route stalled at {warm}/{step}/{transition}.");
            var g = renderer!;
            long begin = Stopwatch.GetTimestamp();
            var eye = home;
            var look = target;
            if (step >= Frames && step < 2 * Frames)
            {
                var p = primary.Position;
                if (step != 2 * Frames - 1) p.X += 2.5 * Math.Sin((step - Frames + 1) * .075);
                registry.Update(id, primary with { Position = p });
            }
            if (step >= 2 * Frames && step < 3 * Frames)
            {
                float t = (step - 2 * Frames + 1) * MathF.Tau / Frames;
                eye.X += 30 * MathF.Sin(t);
                eye.Z += 7 * MathF.Sin(2 * t);
            }
            if (step > 3 * Frames && transition == 1)
            {
                var travel = new Vector3(4608, 0, -4096);
                eye += travel;
                look += travel;
                var p = primary.Position;
                p.X += travel.X;
                p.Z += travel.Z;
                registry.Update(id, primary with { Position = p });
            }
            pump.Update(eye, sections, g, false, false, lod);
            pump.Take(false);
            g.AoEye = eye;
            g.AoRadius = lod.ActiveAoRadius;
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            lights.SetCamera(eye, Vector3.Normalize(look - eye), projection);
            var view = Matrix4x4.CreateLookAt(eye, look, Vector3.UnitY) * projection;
            bool settled = sections.IsSettled && lod.IsSettled(sections.Focus, sections.RefinementBox) && g.PendingMeshCount == 0;
            double prep = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            if (!g.Draw(view, out var timing, lod.DrawList)) return;
            if (g.RenderWidth != width || g.RenderHeight != height || maps.DeviceError != null)
                throw new InvalidDataException("Incorrect framebuffer or unsupported shadow configuration.");
            bool ready = !on || maps.ActiveId == id && maps.Missing == 0 && maps.Pending == 0;
            if (warm < 32)
            {
                if (settled && ready && ++warm == 32)
                {
                    baselineJobs = lod.MeshJobs;
                    baselineRevision = terrain.EditRevision;
                    baselineOccupancy = terrain.OccupancyRevision;
                    baselineBytes = lod.ActiveMeshBytes;
                }
                return;
            }
            if (previousSample != null)
            {
                samples.Add(new { frame = previousSample, gpu = timing.PreviousGpuMs!.Value, depth = g.LastShadowGpuMs,
                    interval = Stopwatch.GetElapsedTime(previous, begin).TotalMilliseconds });
                previousSample = null;
            }
            if (step < 3 * Frames)
            {
                if (g.SelectedLights != budget || !ready) throw new InvalidDataException($"Route light selection {g.SelectedLights}/{budget}.");
                if (step < 2 * Frames)
                {
                    isolatedJobs = lod.MeshJobs - baselineJobs;
                    isolatedUploads += timing.UploadedMeshes;
                    if (!settled || isolatedJobs != 0 || isolatedUploads != 0 || terrain.EditRevision != baselineRevision ||
                        terrain.OccupancyRevision != baselineOccupancy || baselineBytes != lod.ActiveMeshBytes)
                        throw new InvalidDataException("An isolated light change affected terrain.");
                    if (on && (maps.Updates != (step < Frames ? 0 : 1) || maps.Hits + maps.Updates != 1))
                        throw new InvalidDataException("Unexpected fixed-camera cache behaviour.");
                }
                previousSample = new { phase = step < Frames ? "static" : step < 2 * Frames ? "lamp" : "camera",
                    cpu = prep + timing.UploadMs + timing.RecordAndSubmitMs, maps.Updates, maps.Hits, maps.SectionChecks,
                    maps.Missing, g.ShadowDrawCalls, g.ShadowVertices, g.ShadowRecordMs, g.LightSelectionMs,
                    timing.UploadedMeshes, jobs = lod.MeshJobs - baselineJobs, g.SelectedLights };
                previous = begin;
                step++;
                return;
            }
            if (step == 3 * Frames) { step++; started = begin; return; }
            transientFrames++;
            missing += maps.Missing;
            partial += maps.Partial ? 1 : 0;
            updates += maps.Updates;
            if (!settled || !ready || maps.Updates != 0) return;
            if (!lod.ActiveSeamsMatch()) throw new InvalidDataException("Invalid streamed seams.");
            var trace = new { ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds, transientFrames, missing, partial, updates };
            if (transition < 3) transitions.Add(trace);
            else
            {
                if (on && updates == 0) throw new InvalidDataException("An edit failed to invalidate the caster.");
                edits.Add(trace);
            }
            if (++transition == 2) registry.Update(id, primary);
            if (transition is 3 or 4)
            {
                if (!sections.Edit(edit, transition == 3 ? DemoMaterials.Stone : 0u)) throw new InvalidDataException("Edit rejected.");
                lod.Invalidate(edit);
            }
            if (transition == 5)
            {
                if (lod.ActiveMeshBytes != baselineBytes || (g.ShadowBytes != 0) != on || samples.Count != Frames * 3)
                    throw new InvalidDataException("Incomplete route, atlas allocation or unrestored geometry.");
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { world = args[0], width, height,
                    budget, size = on ? maps.Resolution : 0, ao = ao != null, g.DeviceName, g.DriverInfo, g.ShadowBytes,
                    lod.ActiveMeshBytes, g.TerrainArenaBytes, g.VerifiedArenaCopies, g.VerifiedCandidates,
                    isolatedJobs, isolatedUploads, samples, transitions, edits }));
                complete = true;
                window.Close();
            }
            started = Stopwatch.GetTimestamp();
            transientFrames = missing = partial = updates = 0;
        };
        try { VulkanWindow.Run(window); return complete ? 0 : 1; }
        finally { lod.Dispose(); sections.Dispose(); renderer?.Dispose(); }
    }
}
