using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

internal sealed partial class TerrainDemo
{
    // Drive the normal session update, controls, renderer and autosave with a fixed input timeline.
    internal static int WorldSunRoute(string[] args, VoxelAo? ao)
    {
        string filter = "nearest", size = "512"; // Historical route uses the original sampler.
        if (args is [.., "--sun-filter", var f, "--sun-size", var s])
        {
            filter = f; size = s;
            args = args[..^4];
        }
        if (args is not ["alpine" or "vertical", "1080" or "1420" or "probe", "original" or "direct" or "sun" or "points" or "combined",
            "gpu" or "cpu" or "verify", var output]) return 2;
        var (width, height) = args[1] switch { "1080" => (1920, 1080), "1420" => (3440, 1420), _ => (640, 360) };
        bool capture = args[1] == "probe", points = args[2] is "points" or "combined";
        string[] options = args[2] is "original" or "points" ? [] : ["--sun", "--time-paused", "--cascades", args[2] == "direct" ? "0" : "2", "--sun-filter", filter, "--sun-size", size];
        var day = WorldDaylight.Parse(ref options);
        var mode = Enum.Parse<TerrainRenderMode>(args[3], true);
        Directory.CreateDirectory(output);
        string path = Path.Combine(output, $"world-{Guid.NewGuid():N}.json");
        bool v3 = capture && args[3] == "verify";
        var savedCell = new Cell(50001, 1, 50001);
        static void LoadCell(Terrain terrain, Cell cell)
        {
            var section = SectionCoord.FromCell(cell);
            terrain.LoadSection(section, terrain.GenerateSection(section));
        }
        using (var seed = WorldSession.Open(path, new(1337, args[0], 1), args[0], DemoWorlds.Generators, DemoMaterials.Registry, createV3: v3))
        {
            if (capture)
            {
                LoadCell(seed.Terrain, savedCell);
                if (seed.Terrain.SetSection(savedCell, DemoMaterials.Marker, stackalloc SectionCoord[4]) == 0)
                    throw new InvalidDataException("Could not seed an existing save edit.");
            }
            if (!seed.Flush()) throw new IOException("Fixture save failed.");
        }
        var saved = File.ReadAllBytes(path);
        using var session = DemoWorlds.Open(path, 1337);
        if (capture)
        {
            LoadCell(session.Terrain, savedCell);
            if (session.Terrain.Get(savedCell) != DemoMaterials.Marker) throw new InvalidDataException("Existing save edit lost.");
            session.Terrain.UnloadSection(SectionCoord.FromCell(savedCell));
        }
        var generator = session.Terrain.SectionGenerator;
        int x = args[0] == "alpine" ? 28 : 2, z = args[0] == "alpine" ? 53 : -8;
        var edit = new Cell(x, ShadowScene.Top(generator, x, z) + 1, z);
        var target = edit.Position;
        var home = args[0] == "alpine" ? new Vector3(42, 76, 79) : target + new Vector3(7, 11, 16);
        var travel = new Vector3(4608, 0, -4096);
        var opt = WindowOptions.DefaultVulkan;
        opt.WindowBorder = WindowBorder.Hidden;
        opt.IsVisible = opt.VSync = false;
        opt.Size = new(width, height);
        opt.FramesPerSecond = opt.UpdatesPerSecond = 0;
        using var window = Window.Create(opt);
        using var game = new TerrainDemo(window, 1337, false, false, null, null, session, null, mode, 3, null,
            StreamingStage.Batched, 3, new VolumeLodSettings(2048, 512, VolumeLodStreamer.JobLimit) { Ao = ao },
            lightStart: points, shadowStart: points, enableColorProbe: capture, daylight: day, measureWorld: true);
        window.Update -= game.Update;
        window.Render -= game.Render;
        void Aim(Vector3 eye, Vector3 at)
        {
            game.position = eye;
            var dir = Vector3.Normalize(at - eye);
            game.yaw = MathF.Atan2(dir.X, -dir.Z); game.pitch = MathF.Asin(dir.Y);
        }
        void Press(Key key) => game.OnKeyDown(game.keyboard!, key, 0);
        const int Frames = 128;
        int index = 0, warm = 0, phase = -1;
        string[] names = ["static", "cycle", "noon", "flight", "teleport", "return", "place", "remove"];
        var samples = new List<object>();
        object? previous = null;
        long before = 0, baselineJobs = 0, revision = 0, occupancy = 0, mesh = 0;
        bool done = false;
        var elapsed = Stopwatch.StartNew();
        var lamp = target + new Vector3(1, 3, 2);
        window.Load += () =>
        {
            Aim(home, target);
            game.renderer!.SetVSync(false);
            if (!points) return;
            Press(Key.X);
            var lights = game.worldLights!;
            for (int i = 0; i < 32; i++)
            {
                double a = Math.Tau * i / 31;
                var p = i == 31 ? lamp : lamp + new Vector3(4 * (float)Math.Cos(a), 0, 4 * (float)Math.Sin(a));
                lights.Handle(Key.T, p, Vector3.Zero);
            }
            Press(Key.J);
        };
        window.Render += realDelta =>
        {
            if (elapsed.Elapsed.TotalSeconds > 180) throw new TimeoutException($"World sunlight route stalled at {phase}/{index}.");
            var g = game.renderer!;
            var terrain = session.Terrain;
            var lod = game.volumeLod!;
            var lights = game.worldLights!;
            var sun = lights.Frame.Sun;
            var maps = lights.Frame.Shadows!;
            long begin = Stopwatch.GetTimestamp();
            double dt = 0;
            Vector3 eye = home, aim = target;
            if (phase == 1 || phase == 2)
            {
                if (day != null && index == 0)
                {
                    day.Clock.Hours = phase == 1 ? 8 : 10 - 3.0 / (Frames - 1);
                    day.Clock.Paused = false;
                }
                dt = (day?.Clock.DaySeconds ?? 120) * (phase == 1 ? 1.0 / Frames : 3.0 / (24 * (Frames - 1)));
                if (points) lights.Handle(Key.G, lamp + new Vector3(0, 0, 1.5f * MathF.Sin((index + 1) * MathF.Tau / Frames)), Vector3.Zero);
            }
            else if (phase == 3)
            {
                float a = index * MathF.Tau / (Frames - 1);
                eye += new Vector3(48 * MathF.Sin(a), 9 * MathF.Sin(a / 2), 10 * MathF.Sin(2 * a));
            }
            else if (phase == 4) { eye += travel; aim += travel; }
            Aim(eye, aim);
            if (phase is 4 or 5 && index == 0 && points)
                lights.Handle(Key.G, lamp + (phase == 4 ? travel : Vector3.Zero), Vector3.Zero);
            if (phase is 6 or 7 && index == 0) game.Edit(edit, phase == 6 ? DemoMaterials.Stone : 0u);
            game.Update(dt);
            bool shot = capture && (phase == 0 && index == 0 || phase == 1 && index == 85); // 8 + 86 * 24/128, just after midnight
            g.ProbeColor = shot;
            game.Render(realDelta, out var timing);
            if (timing.PreviousGpuMs == null && phase >= 0) throw new InvalidDataException("A route frame was not submitted or timed.");
            if (previous != null)
            {
                samples.Add(new { frame = previous, gpu = timing.PreviousGpuMs, sunGpu = g.LastSunGpuMs, pointGpu = g.LastShadowGpuMs,
                    interval = Stopwatch.GetElapsedTime(before, begin).TotalMilliseconds });
                previous = null;
            }
            if (phase == names.Length)
            {
                if (!session.Flush() || lod.ActiveMeshBytes != mesh || terrain.Get(edit) != 0 ||
                    g.RenderWidth != width || g.RenderHeight != height || g.TerrainMode != mode ||
                    maps.DeviceError != null || sun?.DeviceError != null) throw new InvalidDataException("Invalid route end state.");
                if (capture && !saved.AsSpan().SequenceEqual(File.ReadAllBytes(path))) throw new InvalidDataException("Save failed exact round trip.");
                if (capture && day is { Cascades: > 0 }) game.CheckSunControls(output);
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { scene = args[0], width, height,
                    filter, size, profile = args[2], culling = args[3], ao = ao != null, v3, g.DeviceName, g.DriverInfo, g.PresentMode,
                    g.SunAtlasBytes, g.ShadowBytes, g.TerrainArenaBytes, g.DeviceLocalBytes, lod.ActiveMeshBytes,
                    g.VerifiedCandidates, g.VerifiedArenaCopies, samples }));
                done = true; window.Close(); return;
            }
            bool settled = game.sections!.IsSettled && lod.IsSettled(game.sections.Focus, game.sections.RefinementBox) && g.PendingMeshCount == 0;
            if (phase < 0)
            {
                if (!settled || ++warm < 32) return;
                mesh = lod.ActiveMeshBytes; baselineJobs = lod.MeshJobs; revision = terrain.EditRevision; occupancy = terrain.OccupancyRevision;
                phase = 0; return;
            }
            if (phase < 3 && (!settled || lod.MeshJobs != baselineJobs || timing.UploadedMeshes != 0 ||
                terrain.EditRevision != revision || terrain.OccupancyRevision != occupancy || g.SelectedLights != (points ? 32 : 0)))
                throw new InvalidDataException("Lighting changed terrain or unexpected selected light count.");
            if ((phase == 0 || sun?.Light.Intensity == 0) && sun?.Updates > 0) throw new InvalidDataException("Static/night cache updated.");
            if (points && phase < 3 && maps.ActiveId == 0) throw new InvalidDataException("Moving lamp lost its shadow.");
            double cpu = Stopwatch.GetElapsedTime(begin).TotalMilliseconds - timing.FenceMs - timing.AcquireMs - timing.PresentMs;
            previous = new { phase = names[phase], cpu, hour = day?.Clock.Hours, night = sun?.Light.Intensity == 0,
                updates = sun?.Updates ?? 0, hits = sun?.Hits ?? 0, overflow = sun?.Overflows ?? 0,
                g.SunDraws, g.SunVertices, pointUpdates = maps.Updates, pointHits = maps.Hits, g.SelectedLights,
                timing.UploadedMeshes, mesh = lod.ActiveMeshBytes, arena = g.TerrainArenaBytes, device = g.DeviceLocalBytes };
            before = begin;
            if (shot) TextureDrawStudy.WritePreview(Path.Combine(output, phase == 0 ? "day.ppm" : "night.ppm"), g);
            index++;
            if (phase < 4 ? index < Frames : !settled || (sun?.Updates ?? 0) != 0 || maps.Updates != 0) return;
            if (phase >= 4 && (!lod.ActiveSeamsMatch() || phase >= 6 && terrain.Get(edit) != (phase == 6 ? DemoMaterials.Stone : 0u)))
                throw new InvalidDataException("Incorrect published edit or seam.");
            if (phase == 1 && day != null && Math.Abs(day.Clock.Hours - 8) > 1e-8) throw new InvalidDataException("Clock did not complete one full day.");
            if (phase == 2)
            {
                if (!saved.AsSpan().SequenceEqual(File.ReadAllBytes(path))) throw new InvalidDataException("Time mutated a save.");
                if (day != null) { day.Clock.Paused = true; day.Clock.Hours = 8; }
            }
            phase++; index = 0;
        };
        VulkanWindow.Run(window);
        return done ? 0 : 1;
    }

    private void CheckSunControls(string output)
    {
        var clock = daylight!.Clock;
        var sun = worldLights!.Frame.Sun!;
        long jobs = volumeLod!.MeshJobs, revision = terrain!.EditRevision;
        void Press(Key key) => OnKeyDown(keyboard!, key, 0);
        byte[] Capture(string name)
        {
            Update(0);
            renderer!.ProbeColor = true;
            Render(0, out var timing);
            if (timing.UploadedMeshes != 0) throw new InvalidDataException("A light key uploaded terrain.");
            var image = renderer.ReadFrameColor();
            TextureDrawStudy.WritePreview(Path.Combine(output, name + ".ppm"), image, (int)renderer.RenderWidth, (int)renderer.RenderHeight);
            return image;
        }
        var original = Capture("restored");
        Press(Key.Y);
        var direct = Capture("direct");
        if (sun.Updates != 0 || sun.Cast || original.AsSpan().SequenceEqual(direct))
            throw new InvalidDataException("Solar shadow switch did not change occlusion.");
        Press(Key.Y);
        Press(Key.U); Press(Key.I);
        if (!Capture("enabled").AsSpan().SequenceEqual(original)) throw new InvalidDataException("Solar controls failed to restore image.");
        Press(Key.L);
        var reference = Capture("reference");
        Press(Key.Comma); Press(Key.Minus); Press(Key.P); Update(10); Press(Key.P); Press(Key.Equal);
        if (Math.Abs(clock.Hours - 8) > .00001 || !clock.Paused || clock.Rate != 1)
            throw new InvalidDataException("World clock controls failed.");
        Press(Key.Period);
        if (!Capture("reference-later").AsSpan().SequenceEqual(reference))
            throw new InvalidDataException("World time influenced the original renderer.");
        Press(Key.L);
        if (jobs != volumeLod.MeshJobs || revision != terrain.EditRevision)
            throw new InvalidDataException("Time controls invalidated terrain.");
    }
}
