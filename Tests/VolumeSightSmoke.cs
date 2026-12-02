using System.Diagnostics;
using System.Numerics;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumeSightSmoke
{
    public static int Run(int seed, VolumeLodSettings settings, int horizontalRadius, int verticalRadius)
    {
        var world = new Terrain(new VerticalTerrain(seed));
        var eye = new Vector3(.5f, 512f, -.5f);
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(960, 540);
        options.UpdatesPerSecond = 240;
        options.FramesPerSecond = 0;
        using var window = Window.Create(options);
        using var sections = new SectionStreamer(world, null);
        sections.SetRadii(horizontalRadius, verticalRadius);
        VulkanRenderer? renderer = null;
        using var lod = new VolumeLodStreamer(world, (mesh, vertices) => renderer!.SetVolumeMesh(mesh, vertices), settings);
        var pump = new StreamingPump();
        var clock = Stopwatch.StartNew();
        int view = 0;
        float[]? fullDepth = null;
        window.Load += () =>
        {
            renderer = new VulkanRenderer(window, DemoMaterials.Registry, world.WorldHeight, [],
                terrainMode: TerrainRenderMode.Gpu, enableDepthProbe: true);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
        };
        window.Update += _ =>
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(90))
                throw new TimeoutException("The volumetric sight test did not settle.");
            pump.Update(eye, sections, renderer!, trace: false, profile: false, lod);
        };
        window.Render += _ =>
        {
            var graphics = renderer!;
            var heading = view == 0 ? new Vector3(0, -.16f, -1) : new Vector3(-.707107f, -.16f, -.707107f);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, graphics.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            var matrix = Matrix4x4.CreateLookAt(eye, eye + heading, Vector3.UnitY) * projection;
            bool probe = lod.IsSettled(sections.Focus, sections.RefinementBox) && graphics.PendingMeshCount == 0;
            if (probe)
                graphics.ProbeNextFrameDepth();
            var phases = pump.Take(trace: false).Phases;
            var draw = lod.DrawList;
            if (probe && fullDepth != null)
                draw = draw with { Volumes = draw.Volumes!.Where(mesh => mesh.Brick.Level == 6).ToArray() };
            if (!graphics.Draw(matrix, out DrawTiming _, draw, null, false, ref phases) || !probe)
                return;
            if (fullDepth == null)
            {
                fullDepth = graphics.ReadFrameDepth();
                return;
            }
            ProveDepth(graphics, eye, matrix, fullDepth, view == 0 ? "axial" : "diagonal");
            fullDepth = null;
            if (++view == 2)
                window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            return view == 2 ? 0 : 1;
        }
        finally
        {
            renderer?.Dispose();
        }
    }

    private static void ProveDepth(VulkanRenderer graphics, Vector3 eye, Matrix4x4 projection, float[] fullDepth, string view)
    {
        if (!Matrix4x4.Invert(projection, out var inverse))
            throw new InvalidOperationException("The sight test projection is singular.");
        var depths = graphics.ReadFrameDepth();
        int width = (int)graphics.RenderWidth, height = (int)graphics.RenderHeight;
        int hits = 0, sampleX = 0, sampleY = 0;
        float distance = 0;
        Vector3 terrain = default;
        for (int y = 0; y < height; y++)
        for (int x = 3 * width / 8; x < 5 * width / 8; x++)
        {
            int index = y * width + x;
            float depth = depths[index];
            // A depth drawn by LOD 6 must also be visible in the unfiltered scene.
            if (!(depth is > 0 and < 1) || depth != fullDepth[index])
                continue;
            float ndcX = 2 * (x + .5f) / width - 1, ndcY = 2 * (y + .5f) / height - 1;
            var point = Vector4.Transform(new Vector4(ndcX, ndcY, depth, 1), inverse);
            float dx = point.X / point.W - eye.X, dz = point.Z / point.W - eye.Z;
            float horizontal = MathF.Sqrt(dx * dx + dz * dz);
            // A small margin above 2048 avoids counting depth quantization near the threshold.
            if (horizontal is < 2056 or > 2096)
                continue;
            hits++;
            distance = horizontal;
            sampleX = x;
            sampleY = y;
            terrain = new(point.X / point.W, point.Y / point.W, point.Z / point.W);
        }
        if (hits == 0)
            throw new InvalidOperationException($"No visible terrain near two kilometres in the {view} view.");
        Console.WriteLine(FormattableString.Invariant(
            $"GPU depth, {view}: {hits} visible LOD 6 pixels at 2056–2096 horizontal voxels. Pixel ({sampleX},{sampleY}) at {distance:F1} voxels; world ({terrain.X:F1},{terrain.Y:F1},{terrain.Z:F1})."));
    }
}
