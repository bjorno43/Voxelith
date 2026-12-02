using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// One world voxel per rendered step. Hold at the listed heights for a comparable published cut.
internal static class AlpineAltitudeFlight
{
    private static readonly int[] Stops = [55, 97, 112, 113, 114, 115, 145, 146, 178, 242, 370, 626,
        114, 110, 63, 0, -49, -50, -51, -83, -115, -179, -307, -499, 55];

    internal static int Run(string output)
    {
        const int seed = 1337;
        var generator = new AlpineTerrain(seed);
        var terrain = new Terrain(new LegacySectionGenerator(generator), sessionMaterials: DemoMaterials.Registry);
        var settings = new VolumeLodSettings(2048, 512, VolumeLodStreamer.JobLimit);
        var eye = DemoWorlds.AlpineSpawn with { Y = Stops[0] };
        int surface = 63 - BitOperations.LeadingZeroCount(generator.SampleColumn((int)eye.X, (int)eye.Z).Solid);
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(640, 360);
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        options.VSync = false;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        using var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(16, 3);
        using var lod = new VolumeLodStreamer(terrain, (mesh, verts) => renderer!.SetVolumeMesh(mesh, verts), settings);
        int plannerFallbacks = 0;
        lod.OnAsyncPlan = plan => { if (plan.Fallback) plannerFallbacks++; };
        var pump = new StreamingPump();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var log = new StreamWriter(output);
        log.WriteLine("phase,stop,y,focus_section_y,resident_min,resident_max,planner_min,planner_max,resident_sections," +
            "lod0,lod1,lod2,lod3,lod4,lod5,lod6,central_lod,budget_fallbacks,planner_fallbacks,mesh_bytes,arena_bytes,depth_pixels,depth_hash");
        var sinceProgress = Stopwatch.StartNew();
        int stop = 0;
        long lastCommit = -1;
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, terrain.WorldHeight, [], terrainMode: TerrainRenderMode.Gpu,
                enableDepthProbe: true, defaultTextures: true);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(renderer.TextureMetrics));
        };
        window.Render += elapsed =>
        {
            var g = renderer!;
            if (sinceProgress.Elapsed.TotalMinutes > 3) throw new TimeoutException($"Flight stalled at Y={eye.Y}.");
            eye.Y += Math.Sign(Stops[stop] - eye.Y);
            pump.Update(eye, sections, g, false, false, lod);
            var frame = pump.Take(false);
            var request = sections.RefinementBox;
            bool settled = eye.Y == Stops[stop] && sections.IsSettled && lod.IsSettled(sections.Focus, request) &&
                g.PendingMeshCount == 0;
            var direction = new Vector3(.25f, eye.Y < 0 ? 1f : -1f, -.4f);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            var matrix = Matrix4x4.CreateLookAt(eye, eye + direction, Vector3.UnitY) * projection;
            if (settled) g.ProbeNextFrameDepth();
            var phases = frame.Phases;
            if (!g.Draw(matrix, out _, lod.DrawList, null, false, ref phases)) return;
            if (!settled && lastCommit == lod.Commits) return;
            lastCommit = lod.Commits;
            int[] counts = new int[7];
            int central = -1;
            var sample = sections.Focus with { Y = (eye.Y < 0 ? 0 : surface) >> Terrain.ChunkShift };
            if (lod.Coverage != null)
                foreach (var brick in lod.Coverage)
                {
                    counts[brick.Level]++;
                    if (VolumeBrick.At(sample, brick.Level) == brick) central = brick.Level;
                }

            int hits = 0;
            ulong hash = 14695981039346656037;
            if (settled)
            {
                var reference = new VolumeCut(sections.Focus, request, terrain.Bounds, false, settings);
                if (lod.Coverage == null || !reference.Leaves.SetEquals(lod.Coverage) ||
                    lod.BudgetFallbacks != 0 || terrain.ResidentSections != sections.TargetCount ||
                    g.MeasureSelectedMeshBytes(lod.DrawList) > (ulong)VolumeLodStreamer.MeshBytesLimit ||
                    g.TerrainArenaBytes > (ulong)VolumeLodStreamer.ArenaBytesLimit)
                    throw new InvalidOperationException($"Published cut, residency or budget mismatch at Y={eye.Y}.");
                foreach (float depth in g.ReadFrameDepth())
                {
                    if (depth < 1) hits++;
                    hash = unchecked((hash ^ BitConverter.SingleToUInt32Bits(depth)) * 1099511628211);
                }
                if (lod.DrawList.Volumes!.Any(mesh => !g.HasVolumeMesh(mesh)) ||
                    (eye.Y < 0 || eye.Y >= terrain.Bounds.MaxYExclusive) && hits == 0)
                    throw new InvalidOperationException($"Missing published terrain at Y={eye.Y}.");
            }
            var resident = sections.ResidentBox;
            log.WriteLine(string.Join(",", settled ? "settled" : "publication", stop, (int)eye.Y, sections.Focus.Y,
                resident.MinY, resident.MaxY, request.MinY, request.MaxY, terrain.ResidentSections, string.Join(",", counts),
                central, lod.BudgetFallbacks, plannerFallbacks, g.MeasureSelectedMeshBytes(lod.DrawList), g.TerrainArenaBytes,
                settled ? hits.ToString(CultureInfo.InvariantCulture) : "", settled ? hash.ToString("x16") : ""));
            if (!settled) return;
            log.Flush();
            sinceProgress.Restart();
            if (++stop == Stops.Length) window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            return stop == Stops.Length ? 0 : 1;
        }
        finally { renderer?.Dispose(); }
    }
}
