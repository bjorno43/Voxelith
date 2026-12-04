using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class SunExperiment
{
    internal static int Run(string[] args, VoxelAo? ao)
    {
        var filter = SunShadowFilter.Nearest;
        int filterAt = Array.IndexOf(args, "--sun-filter");
        if (filterAt >= 0)
        {
            if (filterAt + 1 >= args.Length) return Usage();
            try { filter = SunShadowMaps.ParseFilter(args[filterAt + 1]); }
            catch (ArgumentException) { return Usage(); }
            args = [.. args[..filterAt], .. args[(filterAt + 2)..]];
        }
        if (SunStudyOptions.Parse(args) is not { } config) return Usage();
        var (play, hut, count, side, distance, width, height, quality, verify, combo, reference, output, clock) = config;
        bool temporal = args[^1] is "temporal" or "temporal-lit" or "wave" or "wave-late";
        var materials = LightGallery.Materials();
        ISectionGenerator generator = hut ? new SolarHut(checked((byte)materials.HandleOf("demo:ember")), interactiveWindow: play) :
            DemoWorlds.Generators.CreateSections(new(1337, args[1], 1));
        var terrain = new Terrain(generator, retainUnloadedEdits: true, sessionMaterials: materials);
        var settings = new VolumeLodSettings(2048, 512, VolumeLodStreamer.JobLimit) { Ao = ao };
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(3, 3);
        VulkanRenderer? renderer = null;
        var lod = new VolumeLodStreamer(terrain, (k, v) => renderer!.SetVolumeMesh(k, v), settings, (k, v) => renderer!.SetAoMesh(k, v));
        var sun = new SunShadowMaps(lod, count, side, distance, filter) { ProbeVisibility = args[^1] == "temporal" };
        var registry = new PointLights();
        var pointMaps = combo ? new PointShadowMaps(lod, terrain.Bounds, registry, 256) : null;
        var frame = new PointLightFrame(registry) { Sun = reference ? null : sun, Shadows = pointMaps, Limit = 32 };
        var target = hut ? new Vector3(1, 4, 0) : new Vector3(28, ShadowScene.Top(generator, 28, 53) + 1, 53);
        var home = hut ? target + new Vector3(21, 14, 24) : new Vector3(42, 76, 79);
        if (args[1] == "flat") home = target + new Vector3(6, 12, 14);
        if (play && hut) home = SolarHut.OutsideEye;
        var edit = hut ? SolarHut.Shutter : new Cell((int)target.X, (int)target.Y, (int)target.Z);
        var primary = new PointLight(new(target.X + 1, target.Y + 2, target.Z + 2), new(1, .40f, .15f), 35, 30) { CastsShadow = true };
        int lamp = combo ? registry.Add(primary) : 0;
        if (combo && !play)
            for (int i = 1; i < 32; i++)
            {
                double a = i * Math.Tau / 31;
                registry.Add(new(new(target.X + 6 * Math.Cos(a), target.Y + 3, target.Z + 6 * Math.Sin(a)), new(.25f, .40f, 1), 2, 30));
            }

        var opt = WindowOptions.DefaultVulkan;
        opt.Size = new(width, height);
        opt.IsVisible = play;
        opt.VSync = false;
        if (!play) opt.WindowBorder = WindowBorder.Hidden;
        opt.UpdatesPerSecond = opt.FramesPerSecond = 0;
        using var window = Window.Create(opt);
        IInputContext? input = null;
        var pump = new StreamingPump();
        var eye = home;
        var forward = Vector3.Normalize((play && hut ? SolarHut.PanelCenter : target) - eye);
        var fly = new SunFlyCamera(eye, forward, play && hut ? terrain : null);
        bool complete = false;
        var elapsedTime = Stopwatch.StartNew();
        void Edit(Cell p, uint handle)
        {
            if (sections.Edit(p, handle)) lod.Invalidate(p);
            else if (!play) throw new InvalidDataException("Sun fixture edit was rejected.");
        }
        void ApplyDay()
        {
            var day = SolarDay.At(clock.Hours, fly.Azimuth);
            sun.Light = day.Sun;
            sun.Sky = day.Sky;
            frame.Ambient = reference ? .18f : day.Ambient;
        }
        window.Load += () =>
        {
            renderer = new(window, materials, terrain.WorldHeight, play ? TerrainDemo.CreateCrosshair() : [], measure: !play,
                terrainMode: verify ? TerrainRenderMode.Verify : TerrainRenderMode.Gpu, lighting: reference && !combo ? null : frame,
                enableDepthProbe: quality, enableColorProbe: quality, defaultTextures: true, voxelAo: ao, interactivePresentation: play);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            if (!play) return;
            input = window.CreateInput();
            fly.Bind(window, input, clock, sun, frame, terrain, Edit);
        };

        const int Frames = 128, Phases = 5;
        int warm = 0, index = 0, stage = 0, editUpdates = 0;
        long isolatedJobs = 0, isolatedUploads = 0;
        long baselineJobs = 0, baselineRevision = 0, baselineOccupancy = 0, started = 0, previous = 0;
        var samples = new List<object>(Frames * Phases);
        var edits = new List<object>();
        object? lastSample = null;
        byte[]? open = null;
        var checks = new List<object>();
        object? horizon = null;
        window.Render += elapsed =>
        {
            var g = renderer!;
            long begin = Stopwatch.GetTimestamp();
            if (!play && elapsedTime.Elapsed.TotalSeconds > 180) throw new TimeoutException($"Sun study stalled at {index}/{stage}.");
            int phase = Math.Min(Phases - 1, index / Frames);
            float t = (index % Frames) / (Frames - 1f);
            if (input != null)
            {
                fly.Move(window, input, clock, elapsed, elapsedTime.Elapsed.TotalSeconds);
                eye = fly.Eye;
                forward = fly.Forward;
                if (fly.Follow) registry.Update(lamp, primary with { Position = new(eye.X, eye.Y, eye.Z) });
            }
            else
            {
                eye = quality && hut ? new(3.5f, 6.6f, 3.8f) : home;
                if (!quality && phase == 4 && index < Phases * Frames)
                    eye += new Vector3(48 * MathF.Sin(t * MathF.Tau), 9 * MathF.Sin(t * MathF.PI), 10 * MathF.Sin(2 * t * MathF.Tau));
                forward = Vector3.Normalize((quality && hut ? new Vector3(.35f, 2, -1.6f) : target) - eye);
                clock.Hours = index >= Phases * Frames || quality ? 8 : phase switch
                { 1 => 5.75 + 2 * t, 2 => 10 + 3 * t, 3 => 16.25 + 2 * t, _ => 8 };
                if (combo && index < Phases * Frames && phase is >= 1 and <= 3)
                {
                    var p = primary.Position;
                    p.Z += 1.5 * Math.Sin(t * Math.Tau);
                    registry.Update(lamp, primary with { Position = p });
                }
            }
            ApplyDay();
            pump.Update(eye, sections, g, false, false, lod);
            pump.Take(false);
            g.AoEye = eye;
            g.AoRadius = lod.ActiveAoRadius;
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            frame.SetCamera(eye, forward, projection);
            var view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY) * projection;
            bool settled = sections.IsSettled && lod.IsSettled(sections.Focus, sections.RefinementBox) && g.PendingMeshCount == 0;
            double prep = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            if (!g.Draw(view, out var timing, lod.DrawList) || play) return;
            if (g.RenderWidth != width || g.RenderHeight != height) throw new InvalidDataException("Unexpected sun framebuffer.");
            if (warm < 24)
            {
                if (settled && ++warm == 24)
                {
                    baselineJobs = lod.MeshJobs; baselineRevision = terrain.EditRevision; baselineOccupancy = terrain.OccupancyRevision;
                }
                return;
            }
            if (temporal)
            {
                if (!settled) throw new InvalidDataException("Temporal scene changed after warmup.");
                SunTemporal.Measure(terrain, lod, g, frame, view, eye, width, height, output!, args[1], args[^1]);
                if (lod.MeshJobs != baselineJobs || terrain.EditRevision != baselineRevision)
                    throw new InvalidDataException("Temporal capture changed the terrain.");
                complete = true;
                window.Close();
                return;
            }
            if (quality)
            {
                if (!settled) return;
                byte[] Capture(string label, bool depth = false)
                {
                    g.ProbeColor = true;
                    if (depth) g.ProbeNextFrameDepth();
                    if (!g.Draw(view, out _, lod.DrawList)) throw new InvalidDataException("Sun capture failed.");
                    var result = g.ReadFrameColor();
                    TextureDrawStudy.WritePreview(Path.Combine(output!, label + ".ppm"), result, width, height);
                    return result;
                }
                string label = stage switch { 0 => "open", 1 => "closed", _ => "restored" };
                var actual = Capture(label, true);
                var depths = g.ReadFrameDepth();
                sun.Cast = false;
                var lit = Capture(label + "-direct");
                var sunlight = sun.Light;
                sun.Light = new(sunlight.TowardSource, sunlight.Color, 0);
                var ambient = Capture(label + "-ambient");
                sun.Cast = true; sun.Light = sunlight;
                checks.Add(SunQuality.Receivers(terrain, lod, view, eye, sun, depths, ambient, lit, actual, width, height, stage, hut));
                if (stage == 0) { open = actual; Edit(edit, DemoMaterials.Bark); }
                else if (stage == 1) Edit(edit, 0);
                else
                {
                    if (!actual.AsSpan().SequenceEqual(open)) throw new InvalidDataException("Restoring voxel did not restore sun image.");
                    clock.Hours = 0; ApplyDay(); var night = Capture("night");
                    sun.Cast = false;
                    if (!night.AsSpan().SequenceEqual(Capture("night-direct"))) throw new InvalidDataException("A sun map attenuated night emission or ambient.");
                    clock.Hours = 12; ApplyDay(); sun.Cast = true; Capture("noon");
                    if (hut)
                    {
                        clock.Hours = 0; ApplyDay();
                        int at = registry.Add(primary);
                        var nightLamp = Capture("night-lamp");
                        registry.Remove(at);
                        SunQuality.CheckNight(view, night, nightLamp, width, height);
                    }
                    // A second view measures long, shallow shadows and the blend bands outside the hut.
                    eye = hut ? new(-43, 12, 17) : home;
                    var aim = hut ? new Vector3(-23, 1, 7) : target;
                    forward = Vector3.Normalize(aim - eye);
                    frame.SetCamera(eye, forward, projection);
                    view = Matrix4x4.CreateLookAt(eye, aim, Vector3.UnitY) * projection;
                    foreach (var (hour, name) in new[] { (6.85, "dawn"), (12.0, "midday"), (17.15, "dusk"), (0.0, "midnight") })
                    {
                        clock.Hours = hour; ApplyDay(); sun.Cast = true;
                        var image = Capture(name, true);
                        var z = g.ReadFrameDepth();
                        if (hour == 0) continue;
                        sun.Cast = false;
                        var free = Capture(name + "-direct");
                        sun.Light = new(sun.Light.TowardSource, sun.Light.Color, 0);
                        var indirect = Capture(name + "-ambient");
                        ApplyDay(); sun.Cast = true;
                        checks.Add(SunQuality.Receivers(terrain, lod, view, eye, sun, z, indirect, free, image, width, height,
                            name == "dawn" ? 3 : name == "midday" ? 4 : 5, false));
                    }
                    eye = hut ? new(2, 36, 23) : new(42, 92, 79);
                    forward = Vector3.Normalize(new Vector3(-.2f, -.065f, -1));
                    frame.SetCamera(eye, forward, projection);
                    view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY) * projection;
                    clock.Hours = 12; ApplyDay();
                    var horizonDay = Capture("horizon-day", true);
                    var horizonDepth = g.ReadFrameDepth();
                    // A pure view rotation at this position cannot change any snapped map.
                    var originalView = view;
                    var turned = Vector3.Normalize(forward + new Vector3(.21f, 0, 0));
                    frame.SetCamera(eye, turned, projection);
                    view = Matrix4x4.CreateLookAt(eye, eye + turned, Vector3.UnitY) * projection;
                    Capture("rotation");
                    if (sun.Updates != 0 || sun.Hits != count) throw new InvalidDataException("A camera rotation rebuilt sun maps.");
                    frame.SetCamera(eye, forward, projection); view = originalView;
                    clock.Hours = 0; ApplyDay();
                    horizon = SunQuality.Horizon(view, eye, horizonDepth, horizonDay, Capture("horizon-night"), width, height);
                    Finish();
                }
                stage++;
                return;
            }
            if (lastSample != null)
            {
                samples.Add(new
                {
                    frame = lastSample,
                    gpu = timing.PreviousGpuMs!.Value,
                    sunGpu = g.LastSunGpuMs,
                    pointGpu = g.LastShadowGpuMs,
                    interval = Stopwatch.GetElapsedTime(previous, begin).TotalMilliseconds
                });
                lastSample = null;
            }
            if (index < Phases * Frames)
            {
                if (phase < 4)
                {
                    isolatedJobs = lod.MeshJobs - baselineJobs;
                    isolatedUploads += timing.UploadedMeshes;
                }
                if (phase < 4 && (lod.MeshJobs != baselineJobs || timing.UploadedMeshes != 0 || terrain.EditRevision != baselineRevision ||
                    terrain.OccupancyRevision != baselineOccupancy)) throw new InvalidDataException("Time or lamp mutation changed terrain.");
                if (phase == 0 && sun.Updates != 0 || combo && phase < 4 && g.SelectedLights != 32)
                    throw new InvalidDataException("Unexpected stationary cache or direct light selection.");
                lastSample = new
                {
                    phase,
                    cpu = prep + timing.UploadMs + timing.RecordAndSubmitMs,
                    sun.Hits,
                    sun.Updates,
                    sun.Overflows,
                    sun.Candidates,
                    g.SunDraws,
                    g.SunVertices,
                    g.SunPrepareMs,
                    g.SunRecordMs,
                    pointUpdates = pointMaps?.Updates ?? 0,
                    g.ShadowDrawCalls,
                    timing.UploadedMeshes
                };
                previous = begin; index++; return;
            }
            editUpdates += sun.Updates;
            if (!settled || sun.Updates != 0) return;
            if (!lod.ActiveSeamsMatch()) throw new InvalidDataException("Invalid seams after streaming.");
            if (stage > 0)
            {
                if (count > 0 && editUpdates == 0) throw new InvalidDataException("Edit failed to refresh sun map.");
                edits.Add(new { ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds, updates = editUpdates });
            }
            if (stage == 2) { Finish(); return; }
            Edit(edit, stage++ == 0 ? DemoMaterials.Bark : 0u);
            started = Stopwatch.GetTimestamp(); editUpdates = 0;
        };
        void Finish()
        {
            var g = renderer!;
            File.WriteAllText(Path.Combine(output!, "result.json"), JsonSerializer.Serialize(new
            {
                scene = args[1],
                width,
                height,
                count,
                side,
                distance,
                reference,
                combo,
                ao = ao != null,
                g.DeviceName,
                g.DriverInfo,
                g.SunAtlasBytes,
                g.ShadowBytes,
                g.VerifiedCandidates,
                lod.ActiveMeshBytes,
                isolatedMeshJobs = isolatedJobs,
                isolatedUploads,
                samples,
                edits,
                checks,
                horizon
            }));
            complete = true; window.Close();
        }
        try { VulkanWindow.Run(window); return play || complete ? 0 : 1; }
        finally { input?.Dispose(); lod.Dispose(); sections.Dispose(); renderer?.Dispose(); }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("--sun-demo hut|alpine [--hour H] [--day-seconds N] [--cascades 0..4] [--sun-size 256|512|1024] [--sun-distance 32..256]");
        Console.Error.WriteLine("--sun-study hut|alpine 1080|1420|probe reference|direct|1|2|3|4 256|512|1024 32..256 <directory> timing|combo|quality|verify [--sun-filter nearest|pcf2|pcf3|voxel]");
        Console.Error.WriteLine("--sun-study alpine|flat probe 2 512|1024 128 <directory> temporal | --sun-study alpine 1420 2 512|1024 128 <directory> temporal-lit|wave|wave-late");
        return 2;
    }
}
