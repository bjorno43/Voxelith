using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class ShadowBoundary
{
    // Eight-voxel slabs survive the reference L3 representation. Two staggered walls straddle the cut at X=0.
    private sealed class Walls : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 32);
        public byte Sample(Cell p)
        {
            if (p.X is < -96 or >= 96 || p.Z is < -96 or >= 96 || p.Y is < 0 or >= 24) return 0;
            if (p.Y < 8) return DemoMaterials.Slate;
            return p.X is >= 0 and < 16 && p.Z is >= 0 and < 8 ||
                p.X is >= -8 and < 0 && p.Z is >= 8 and < 16 ? DemoMaterials.Stone : (byte)0;
        }
    }

    private sealed record Image(byte[] Ambient, byte[] Direct, byte[] Shadow, float[] Depth);
    internal static int Run(int size, string output)
    {
        const int width = 640, height = 360;
        Directory.CreateDirectory(output);
        var terrain = new Terrain(new Walls(), sessionMaterials: DemoMaterials.Registry);
        var opt = WindowOptions.DefaultVulkan;
        opt.WindowBorder = WindowBorder.Hidden;
        opt.IsVisible = opt.VSync = false;
        opt.Size = new Vector2D<int>(width, height);
        opt.UpdatesPerSecond = opt.FramesPerSecond = 0;
        using var window = Window.Create(opt);
        VulkanRenderer? renderer = null;
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(2, 2);
        var lod = new VolumeLodStreamer(terrain, (mesh, v) => renderer!.SetVolumeMesh(mesh, v));
        var registry = new PointLights();
        var lamp = new PointLight(new(-3.5, 18.5, -4.5), Vector3.One, 110, 32) { CastsShadow = true };
        int id = registry.Add(lamp);
        var maps = new PointShadowMaps(lod, terrain.Bounds, registry, size);
        var lights = new PointLightFrame(registry) { Shadows = maps, Ambient = .04f };
        var pump = new StreamingPump();
        var eye = new Vector3(17, 22, 24);
        var direction = Vector3.Normalize(new Vector3(9, 8, 12) - eye);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, width/(float)height, .1f, 600);
        projection.M22 = -projection.M22;
        var view = Matrix4x4.CreateLookAt(eye, eye + direction, Vector3.UnitY) * projection;
        lights.SetCamera(eye, direction, projection);
        Image? partial = null;
        var clock = Stopwatch.StartNew();
        bool complete = false;
        int transitionFrames = 0, unshadowedFrames = 0, partialFrames = 0;
        window.Load += () => renderer = new(window, DemoMaterials.Registry, terrain.WorldHeight, [], measure: true,
            terrainMode: TerrainRenderMode.Verify, enableDepthProbe: true, enableColorProbe: true, lighting: lights, defaultTextures: true);
        window.Render += elapsed =>
        {
            if (clock.Elapsed.TotalSeconds > 120) throw new TimeoutException("Shadow streaming boundary stalled.");
            var g = renderer!;
            var focus = partial == null ? new Vector3(145, 22, 24) : eye;
            pump.Update(focus, sections, g, false, false, lod);
            pump.Take(false);
            if (!g.Draw(view, out _, lod.DrawList)) return;
            if (partial != null)
            {
                transitionFrames++;
                if (maps.Partial) partialFrames++;
                else if (maps.Missing > 0) unshadowedFrames++;
            }
            if (!sections.IsSettled || !lod.IsSettled(sections.Focus, sections.RefinementBox) || g.PendingMeshCount != 0) return;
            if ((partial == null) != maps.Partial || !lod.ActiveSeamsMatch())
                throw new InvalidDataException("Expected a published cut through the light footprint and then complete coverage.");
            byte[] Capture(bool depth = false)
            {
                if (depth) g.ProbeNextFrameDepth();
                g.ProbeColor = true;
                if (!g.Draw(view, out _, lod.DrawList)) throw new InvalidDataException("Boundary capture failed.");
                return g.ReadFrameColor();
            }
            registry.Update(id, lamp with { Intensity = 0 });
            var ambient = Capture();
            registry.Update(id, lamp);
            maps.Enabled = false;
            var direct = Capture();
            maps.Enabled = true;
            var image = new Image(ambient, direct, Capture(true), g.ReadFrameDepth());
            TextureDrawStudy.WritePreview(Path.Combine(output, partial == null ? "edge.ppm" : "full.ppm"), image.Shadow, width, height);
            if (partial == null) { partial = image; return; }
            int matched = 0, lit = 0, dark = 0, leaks = 0, extra = 0, maxDifference = 0;
            for (int i = 0; i < width * height; i++)
            {
                int k = i * 4;
                int a = partial.Direct[k] - partial.Ambient[k], b = image.Direct[k] - image.Ambient[k];
                if (a < 8 || b < 8 || image.Depth[i] >= 1 || Math.Abs(partial.Depth[i] - image.Depth[i]) > .000002f) continue;
                matched++;
                bool edgeLit = (partial.Shadow[k] - partial.Ambient[k]) * 2 >= a;
                bool fullLit = (image.Shadow[k] - image.Ambient[k]) * 2 >= b;
                if (edgeLit) lit++; else dark++;
                if (edgeLit && !fullLit) leaks++;
                if (!edgeLit && fullLit) extra++;
                maxDifference = Math.Max(maxDifference, Math.Abs((partial.Shadow[k]-partial.Ambient[k]) - (image.Shadow[k]-image.Ambient[k])));
            }
            // The missing wall admits light only on the incomplete side. The known wall must
            // keep casting throughout the transition, including the frame that publishes the full cut.
            if (lit < 100 || dark < 100 || leaks == 0 || leaks >= lit || extra != 0 || unshadowedFrames != 0)
                throw new InvalidDataException($"Unexpected boundary shadow: lit {lit}, dark {dark}, leaks {leaks}, extra {extra}, unshadowed frames {unshadowedFrames}.");
            File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { size, matched, lit, dark, leaks, extra,
                maxDifference, transitionFrames, partialFrames, unshadowedFrames, g.ShadowBytes }));
            complete = true;
            window.Close();
        };
        try { VulkanWindow.Run(window); return complete ? 0 : 1; }
        finally { lod.Dispose(); sections.Dispose(); renderer?.Dispose(); }
    }
}
