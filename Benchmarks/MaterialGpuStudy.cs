using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class MaterialGpuStudy
{
    private const int Side = 64, Pixels = 1024, Warmup = 48, Frames = 240;
    private static Vector3 Color(int i) => new((1 + (i & 15)) / 18f, (1 + (i >> 4 & 15)) / 18f, (1 + (i >> 8 & 15)) / 18f);

    public static int Run(int count, TerrainRenderMode mode, bool high)
    {
        string Key(int id) => $"study:surface/{id:D4}";
        var definitions = Demo.DemoMaterials.Registry.InteractiveEntries.Select(e => KeyValuePair.Create(e.Key, e.Definition))
            .Concat(Enumerable.Range(0, count).Select(i => KeyValuePair.Create(Key(i),
                new MaterialDefinition(Key(i), Color(i), Color(i) * .75f, Color(i) * .5f, i % 5 == 3))));
        if (high)
            definitions = definitions.Concat(Enumerable.Range(0, 65535).Select(i =>
                KeyValuePair.Create($"padding:m{i:D5}", new MaterialDefinition("Padding", Vector3.Zero))));
        var registry = new MaterialRegistry(definitions);
        if (high) registry = registry.ForWorld(["absent:a", "absent:b"]);
        var ids = Enumerable.Range(0, count).Select(i => registry.HandleOf(Key(i))).ToArray();
        if (high)
        {
            ids[1] = ids[0];
            ids[0] = registry.HandleOf("absent:a");
            ids[2] = registry.HandleOf("absent:b");
            if (ids[2] == ids[0] || registry[ids[0]].GpuSlot != registry[ids[2]].GpuSlot ||
                (registry[ids[0]].GpuSlot ^ registry[ids[1]].GpuSlot) != 65536)
                throw new InvalidDataException("High-bit / shared placeholder fixture.");
        }
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(Pixels, Pixels);
        options.FramesPerSecond = 0;
        options.UpdatesPerSecond = 0;
        options.VSync = false;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        var cut = new LodDrawList([], []) { Sections = [] };
        var gpu = new List<double>();
        var cpu = new List<double>();
        int frame = 0, hits = 0, identities = 0;
        var matrix = new Matrix4x4 { M11 = 2f / Side, M32 = 2f / Side, M23 = -.01f, M41 = -1, M42 = -1, M43 = .5f, M44 = 1 };
        window.Load += () =>
        {
            renderer = new(window, registry, 64, [], measure: true, terrainMode: mode, enableColorProbe: true);
            for (int z = 0; z < 4; z++)
            for (int x = 0; x < 4; x++)
            {
                var coord = new SectionCoord(x, 0, z);
                var vertices = new List<Vertex>(16 * 16 * 6);
                var sink = new VertexQuads(vertices, registry);
                for (int v = 0; v < 16; v++)
                for (int u = 0; u < 16; u++)
                {
                    var a = new Vector3(u, 1, v);
                    uint id = ids[((16 * z + v) * Side + 16 * x + u) % count];
                    sink.Quad(id, (z * 16 + v + x * 16 + u) % 6, a, a + Vector3.UnitZ, a + Vector3.UnitZ + Vector3.UnitX, a + Vector3.UnitX);
                }
                renderer.SetSectionMesh(coord, vertices.ToArray());
                cut.Sections.Add(coord);
            }
        };
        window.Render += _ =>
        {
            var g = renderer!;
            if (frame == 2 && high && mode != TerrainRenderMode.Legacy)
                g.SetSectionMesh(new(128, 0, 0), new Vertex[262146]); // Force a live prefix migration, outside the cut.
            if (frame == Warmup - 2) g.ProbeColor = true;
            if (!g.Draw(matrix, out var timing, cut)) return;
            if (frame == Warmup - 2)
            {
                var colors = g.ReadFrameColor();
                var seen = new HashSet<uint>();
                for (int z = 0; z < Side; z++)
                for (int x = 0; x < Side; x++)
                {
                    int px = (int)((x + .5f) * g.RenderWidth / Side), py = (int)((z + .5f) * g.RenderHeight / Side);
                    int offset = 4 * (py * (int)g.RenderWidth + px);
                    uint id = ids[(z * Side + x) % count];
                    int side = (x + z) % 6;
                    var material = registry[id].Definition;
                    var expected = side == 2 ? material.Top : side == 3 ? material.Bottom : material.Side;
                    if (material.LandscapeTint)
                    {
                        float t = Landscape((px + .5f) * Side / g.RenderWidth, (py + .5f) * Side / g.RenderHeight);
                        expected *= Vector3.Lerp(new(.85f, .94f, .91f), new(1.14f, 1.06f, .83f), t);
                    }
                    float light = side switch { 0 => .76f, 1 => .65f, 2 => 1f, 3 => .53f, 4 => .86f, _ => .70f };
                    expected *= light * (1f + .08f * (2 * Noise(x + (side == 1 ? 1 : 0), side == 2 ? 0 : 1,
                        z + (side == 5 ? 1 : 0)) - 1));
                    for (int c = 0; c < 3; c++)
                        if (Math.Abs(colors[offset + c] - Srgb(expected[c])) > 2)
                            throw new InvalidDataException($"Material {id} at {x},{z}, channel {c}: expected {Srgb(expected[c])}, read {colors[offset + c]}.");
                    hits++;
                    seen.Add(id);
                }
                identities = seen.Count;
            }
            if (frame >= Warmup)
            {
                gpu.Add(timing.PreviousGpuMs ?? throw new InvalidOperationException("GPU timestamps unavailable."));
                cpu.Add(timing.RecordAndSubmitMs);
            }
            if (++frame == Warmup + Frames) window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            if (frame != Frames + Warmup || identities != count) throw new InvalidDataException("Visible material count.");
            var g = renderer!;
            g.FinishGpuTiming();
            if (g.TerrainMode != mode) throw new InvalidDataException($"Requested {mode}, ran {g.TerrainMode}.");
            if (high && mode == TerrainRenderMode.Verify && g.VerifiedArenaCopies == 0) throw new InvalidDataException("Missing live arena copy.");
            double P95(List<double> samples) => samples.Order().ElementAt((int)Math.Ceiling(samples.Count * .95) - 1);
            Console.WriteLine(JsonSerializer.Serialize(new { Materials = count, Mode = g.TerrainMode.ToString(), High = high,
                g.DeviceName, g.RenderWidth, g.RenderHeight, Frames, VisibleIdentities = identities, PixelChecks = hits,
                GpuMeanMs = gpu.Average(), GpuP95Ms = P95(gpu), CpuRecordSubmitMeanMs = cpu.Average(), CpuP95Ms = P95(cpu),
                g.FragmentShaderBytes, g.MaterialTableBytes, g.HasMemoryBudget, VisibleVertexBytes = Side * Side * 6 * 16, g.VerifiedArenaCopies }));
            return 0;
        }
        finally { renderer?.Dispose(); }
    }

    private static float Landscape(float x, float z)
    {
        x /= 56; z /= 56;
        int i = (int)x, j = (int)z;
        static float Smooth(float t) => t * t * (3 - 2 * t);
        return float.Lerp(float.Lerp(Noise(i, 0, j), Noise(i + 1, 0, j), Smooth(x - i)),
            float.Lerp(Noise(i, 0, j + 1), Noise(i + 1, 0, j + 1), Smooth(x - i)), Smooth(z - j));
    }

    private static float Noise(int x, int y, int z)
    {
        uint hash = unchecked((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu);
        hash = (hash ^ (hash >> 16)) * 0x7feb352du;
        hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
        return ((hash ^ (hash >> 16)) >> 8) / 16777215f;
    }

    private static int Srgb(float v) => (int)MathF.Round(255 * Math.Clamp(v <= .0031308f ? 12.92f * v :
        1.055f * MathF.Pow(v, 1f / 2.4f) - .055f, 0, 1));
}
