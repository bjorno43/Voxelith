using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Fixed geometry and one camera pose per submitted frame, independent of streaming or frame rate.
internal static class TextureDrawStudy
{
    internal static void WritePreview(string path, VulkanRenderer renderer)
        => WritePreview(path, renderer.ReadFrameColor(), (int)renderer.RenderWidth, (int)renderer.RenderHeight);

    internal static void WritePreview(string path, byte[] rgba, int width, int height)
    {
        using var output = File.Create(path);
        output.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"));
        byte[] row = new byte[3 * width];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                rgba.AsSpan((y * width + x) * 4, 3).CopyTo(row.AsSpan(x * 3));
            output.Write(row);
        }
    }

    private const int Frames = 360, Warmup = 48;
    private static List<(VolumeMesh Key, Vertex[] Vertices)> Scene()
    {
        var registry = DemoMaterials.Registry;
        var terrain = new Terrain(DemoWorlds.Generators.CreateSections(new(1337, "alpine", 1)), sessionMaterials: registry);
        var bricks = new List<VolumeGrid>();
        var index = new Dictionary<SectionCoord, VolumeGrid>();
        var edits = new Dictionary<Cell, uint>();
        for (int x = -4; x < 4;)
        {
            int level = x < 0 ? 0 : 1, step = 1 << level;
            for (int z = -4; z < 4; z += step)
                for (int y = 0; y < 4; y += step)
                {
                    var grid = VolumeGrid.Generate(terrain, VolumeBrick.At(new(x, y, z), level), edits);
                    bricks.Add(grid);
                    for (int dz = 0; dz < step; dz++)
                        for (int dy = 0; dy < step; dy++)
                            for (int dx = 0; dx < step; dx++) index.Add(new(x + dx, y + dy, z + dz), grid);
                }
            x += step;
        }
        var scene = new List<(VolumeMesh, Vertex[])>();
        foreach (var grid in bricks)
        {
            int span = grid.Brick.Span;
            var sides = new VolumeGrid[6][];
            for (int side = 0; side < 6; side++)
            {
                var neighbors = new List<VolumeGrid>(4);
                for (int u = 0; u < span; u++)
                    for (int v = 0; v < span; v++)
                        if (index.TryGetValue(grid.Brick.First.Offset(VolumeSeams.Outside(side, span, u, v)), out var n) &&
                            !neighbors.Contains(n)) neighbors.Add(n);
                sides[side] = neighbors.ToArray();
            }
            var mesh = VolumeSeams.Build(grid, sides, registry);
            if (mesh.Length != 0) scene.Add((new(grid.Brick, scene.Count + 1), mesh));
        }
        return scene;
    }

    internal static int Run(TerrainRenderMode mode, string? previewPath = null)
    {
        var scene = Scene();
        ulong hash = 14695981039346656037;
        void Mix(uint value) => hash = unchecked((hash ^ value) * 1099511628211);
        foreach (var (key, vertices) in scene)
        {
            var origin = key.Brick.Origin;
            Mix((uint)origin.X); Mix((uint)origin.Y); Mix((uint)origin.Z); Mix((uint)key.Brick.Level);
            foreach (var vertex in vertices)
            {
                Mix(BitConverter.SingleToUInt32Bits(vertex.Position.X)); Mix(BitConverter.SingleToUInt32Bits(vertex.Position.Y));
                Mix(BitConverter.SingleToUInt32Bits(vertex.Position.Z)); Mix(vertex.Surface);
            }
        }
        var cut = new LodDrawList([], []) { Volumes = scene.Select(p => p.Key).ToArray() };
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false; options.Size = new Vector2D<int>(1920, 1080);
        options.VSync = false; options.UpdatesPerSecond = options.FramesPerSecond = 0;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        var gpu = new List<double>(Frames); var cpu = new List<double>(Frames); var intervals = new List<double>(Frames);
        int frame = 0; long previous = 0;
        bool previewWritten = false;
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, 64, [], measure: true, terrainMode: mode, enableColorProbe: previewPath != null);
            foreach (var (key, vertices) in scene) renderer.SetVolumeMesh(key, vertices);
        };
        window.Render += elapsed =>
        {
            var g = renderer!;
            if (g.PendingMeshCount != 0 && frame > 0) throw new InvalidOperationException("Unsettled fixed scene.");
            int pose = (frame - Warmup + Frames) % Frames;
            float t = 2 * MathF.PI * pose / Frames;
            var eye = new Vector3(74 * MathF.Cos(t), 41 + 16 * MathF.Sin(2 * t), 74 * MathF.Sin(t));
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, 600f);
            projection.M22 = -projection.M22;
            var view = Matrix4x4.CreateLookAt(eye, new(0, 22, 0), Vector3.UnitY) * projection;
            if (previewPath != null)
            {
                var column = new AlpineTerrain(1337).SampleColumn(-24, 16);
                var camera = new Vector3(-23.5f, 66 - BitOperations.LeadingZeroCount(column.Solid), 16.5f);
                view = Matrix4x4.CreateLookAt(camera, camera + new Vector3(.65f, -.19f, -.74f), Vector3.UnitY) * projection;
                g.ProbeColor = true;
                if (!g.Draw(view, out _, cut)) return;
                WritePreview(previewPath, g);
                previewWritten = true;
                window.Close();
                return;
            }
            long start = Stopwatch.GetTimestamp();
            if (!g.Draw(view, out var timing, cut)) return;
            if (frame >= Warmup)
            {
                gpu.Add(timing.PreviousGpuMs ?? throw new InvalidOperationException("GPU timestamps unavailable."));
                cpu.Add(timing.RecordAndSubmitMs);
                intervals.Add(Stopwatch.GetElapsedTime(previous, start).TotalMilliseconds);
            }
            previous = start;
            if (++frame == Warmup + Frames) window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            if (previewPath != null) return previewWritten ? 0 : 1;
            var g = renderer!;
            if (gpu.Count != Frames || g.TerrainMode != mode) throw new InvalidDataException("Incomplete GPU fixture.");
            static double P(List<double> a, double q) => a.Order().ElementAt((int)Math.Ceiling(q * a.Count) - 1);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                g.DeviceName,
                g.DriverInfo,
                g.RenderWidth,
                g.RenderHeight,
                Frames,
                Mode = mode.ToString(),
                GeometryHash = hash.ToString("x16"),
                VertexBytes = scene.Sum(s => (long)s.Vertices.Length * 16),
                g.TextureMetrics,
                g.MaterialTableBytes,
                g.TerrainArenaBytes,
                GpuMs = gpu.Average(),
                GpuP95Ms = P(gpu, .95),
                CpuRecordSubmitMs = cpu.Average(),
                FrameP50Ms = P(intervals, .5),
                FrameP95Ms = P(intervals, .95),
                FrameP99Ms = P(intervals, .99),
                MaxFrameMs = intervals.Max()
            }));
            return 0;
        }
        finally { renderer?.Dispose(); }
    }
}
