using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class TextureSmoke
{
    private const string Diagnostic = "voxelith:block/diagnostic";
    private static readonly FaceTextures Distinct = new("voxelith:block/stone", "voxelith:block/grass",
        "voxelith:block/copper", "voxelith:block/snow", "absent:test", null);
    // Axes in which the observer sees the image moving right and down.
    private static readonly (Vector3 Right, Vector3 Down)[] Axes =
    [
        (-Vector3.UnitZ,-Vector3.UnitY), (Vector3.UnitZ,-Vector3.UnitY),
        (Vector3.UnitX,Vector3.UnitZ), (Vector3.UnitX,-Vector3.UnitZ),
        (Vector3.UnitX,-Vector3.UnitY), (-Vector3.UnitX,-Vector3.UnitY)
    ];
    private sealed class Solid(uint id) : ISectionGenerator
    {
        public WorldBounds Bounds => new(-2097152, 2097152);
        public byte Sample(Cell c) => checked((byte)id);
        public bool TryUniformSlabHandle(int low, int high, out uint handle) { handle = id; return true; }
    }

    public static int Run(TerrainRenderMode mode)
    {
        const int pixels = 512;
        var registry = new MaterialRegistry([
            new("test:direction", new MaterialDefinition("Direction", Vector3.One) with { Textures = FaceTextures.All(Diagnostic) }),
            new("test:faces", new MaterialDefinition("Faces", Vector3.One) with { Textures = Distinct })]);
        var atlas = new TextureArrayData(registry, 256, null);
        Check(atlas.Missing.SequenceEqual(["absent:test"]) && atlas.Layers.Count == 6, "texture deduplication / missing asset");
        var checker = new byte[32 * 32 * 3];
        for (int i = 0; i < 32 * 32; i++) checker.AsSpan(3 * i, 3).Fill((byte)(((i + i / 32) % 2) * 255));
        Check(TextureArrayData.Mips(checker)[^4] == 188, "sRGB mip must average in linear light");
        ExternalAssets();
        SaveAndReload();

        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false; options.Size = new Vector2D<int>(pixels, pixels); options.VSync = false;
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        var origin = new Vector3(-1048576, 262144, 1048576);
        var ids = new List<VolumeMesh>();
        var cut = new LodDrawList([], []) { Volumes = ids };
        int shot = 0, checks = 0, visibleVertices = 0;
        window.Load += () => renderer = new(window, registry, 4096, [], measure: true, terrainMode: mode,
            enableColorProbe: true, defaultTextures: true);
        window.Render += elapsed =>
        {
            var g = renderer!;
            int face = shot % 6, pass = shot / 6;
            bool far = pass >= 3;
            var (right, down) = Axes[face];
            var normal = Mesher.FaceNormal(face).Position;
            string key = pass == 1 ? "test:faces" : "test:direction";
            uint id = registry.HandleOf(key);
            foreach (var old in ids) g.SetVolumeMesh(old, []);
            ids.Clear();
            var world = new Terrain(new Solid(id), sessionMaterials: registry);
            VolumeGrid Grid(int level, float u)
            {
                int size = 16 << level;
                var min = origin + right * u + Vector3.Min(Vector3.Zero, right * size) +
                    Vector3.Min(Vector3.Zero, down * size) + Vector3.Min(Vector3.Zero, -normal * size);
                var brick = VolumeBrick.At(SectionCoord.FromCell(new((int)min.X, (int)min.Y, (int)min.Z)), level);
                return VolumeGrid.Generate(world, brick, new Dictionary<Cell, uint>());
            }
            void Add(VolumeGrid grid, VolumeGrid? other, Vector3 towards)
            {
                var neighbors = Enumerable.Range(0, 6).Select(i => other != null && Mesher.FaceNormal(i).Position == towards
                    ? new[] { other } : Array.Empty<VolumeGrid>()).ToArray();
                var mesh = VolumeSeams.Build(grid, neighbors, registry);
                var handle = new VolumeMesh(grid.Brick, shot * 2 + ids.Count + 1);
                ids.Add(handle); g.SetVolumeMesh(handle, mesh);
                visibleVertices += mesh.Length;
            }
            float span, centerU, centerV;
            if (far)
            {
                Add(Grid(6, 0), null, default);
                span = 1024; centerU = centerV = 512 + (pass == 4 ? .375f : 0);
            }
            else
            {
                var fine = Grid(0, -16); var coarse = Grid(1, 0);
                Add(fine, coarse, right); Add(coarse, fine, -right);
                span = pass == 2 ? 32 : 8; centerU = 0; centerV = 8;
            }
            if (shot == 1 && mode != TerrainRenderMode.Legacy)
                g.SetSectionMesh(new(400, 0, 400), new Vertex[262146]);
            float scale = 2 / span;
            var view = new Matrix4x4(
                right.X * scale, down.X * scale, -normal.X / 2048, 0, right.Y * scale, down.Y * scale, -normal.Y / 2048, 0,
                right.Z * scale, down.Z * scale, -normal.Z / 2048, 0, -(Vector3.Dot(origin, right) + centerU) * scale,
                -(Vector3.Dot(origin, down) + centerV) * scale, .25f + Vector3.Dot(origin, normal) / 2048, 1);
            g.ProbeColor = true;
            if (!g.Draw(view, out _, cut)) return;
            var rgba = g.ReadFrameColor();
            string? asset = pass == 1 ? Distinct[face] : Diagnostic;
            byte[]? texels = asset == null ? null : atlas.Layers[(int)atlas.Layer(asset)];
            int mip = far ? 5 : pass == 2 ? 1 : 0;
            int count = 32 >> mip, offset = 0;
            for (int size = 32; size > count; size /= 2) offset += size * size * 4;
            // Both sides of the actual 0:1 boundary, integer wrap points and all four diagnostic corners.
            for (int py = 2; py < pixels - 2; py += 7)
                for (int px = 2; px < pixels - 2; px += 5)
                {
                    float u = centerU + span * ((px + .5f) / pixels - .5f), v = centerV + span * ((py + .5f) / pixels - .5f);
                    if (!far && (v < 0 || v >= 16)) continue;
                    int x = (int)MathF.Floor(count * (u - MathF.Floor(u))), y = (int)MathF.Floor(count * (v - MathF.Floor(v)));
                    int texel = offset + 4 * (y * count + x), screen = 4 * (py * pixels + px);
                    float light = face switch { 0 => .76f, 1 => .65f, 2 => 1f, 3 => .53f, 4 => .86f, _ => .70f };
                    for (int c = 0; c < 3; c++)
                    {
                        float s = (texels?[texel + c] ?? 255) / 255f;
                        float linear = (s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f)) * light;
                        // Bound the existing per-voxel tint without using the renderer hash as the oracle.
                        byte read = rgba[screen + c];
                        Check(read >= Srgb(.92f * linear) - 2 && read <= Srgb(1.08f * linear) + 2,
                            $"face {face} pass {pass} pixel {px},{py}, channel {c}: {read}, expected {Srgb(linear)}");
                    }
                    checks++;
                }
            if (++shot == 30) window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            var g = renderer!;
            Check(shot == 30 && g.TerrainMode == mode && (mode != TerrainRenderMode.Verify || g.VerifiedArenaCopies > 0),
                "readback, culling or arena migration");
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Mode = mode.ToString(),
                Views = shot,
                PixelChecks = checks,
                visibleVertices,
                g.VerifiedArenaCopies,
                g.TextureMetrics,
                g.DeviceName
            }));
            return 0;
        }
        finally { renderer?.Dispose(); }
    }

    private static int Srgb(float x) => (int)MathF.Round(255 * Math.Clamp(x <= .0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f, 0, 1));
    private static void Check(bool ok, string detail) { if (!ok) throw new InvalidDataException(detail); }
    private static void ExternalAssets()
    {
        var root = Directory.CreateDirectory(Path.Combine("obj", $"texture-assets-{Guid.NewGuid():N}"));
        try
        {
            const string asset = "test:block/probe";
            var faces = FaceTextures.All(asset);
            var definition = new MaterialDefinition("Shared tile", Vector3.One) with { Textures = faces };
            var registry = new MaterialRegistry([new("test:first", definition), new("test:second", definition)]);
            string path = Path.Combine(root.CreateSubdirectory("test/block").FullName, "probe.tga");
            byte[] tga = new byte[18 + 32 * 32 * 3];
            tga[2] = 2; tga[12] = tga[14] = 32; tga[16] = 24;
            tga[17] = 16; // First stored pixel is the bottom right.
            tga[18] = 30; tga[19] = 90; tga[20] = 170;
            File.WriteAllBytes(path, tga);
            var array = new TextureArrayData(registry, 2, root.FullName);
            Check(array.Layers.Count == 2 && array.Layer(null) == TextureArrayData.NoTexture &&
                array.Layers[(int)array.Layer(asset)].AsSpan(4092, 4).SequenceEqual(new byte[] { 170, 90, 30, 255 }),
                "external shared TGA: origin, channels and texture layer");
            bool rejected = false;
            try { _ = new TextureArrayData(registry, 1, root.FullName); }
            catch (NotSupportedException) { rejected = true; }
            Check(rejected, "Device layer limit ignored.");
            tga[12] = 16;
            File.WriteAllBytes(path, tga);
            try { _ = new TextureArrayData(registry, 2, root.FullName); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Unexpected external texture resolution accepted.");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void SaveAndReload()
    {
        var dir = Directory.CreateDirectory(Path.Combine("obj", $"texture-save-{Guid.NewGuid():N}"));
        try
        {
            var definitions = DemoMaterials.LoadCatalog(Path.Combine("Demo", "textured-materials.json"));
            string path = Path.Combine(dir.FullName, "world.json");
            var cell = new Cell(-16, 44, -4); var coord = SectionCoord.FromCell(cell);
            var flat = new WorldDefinition(1337, "flat", 1);
            using (var session = WorldSession.Open(path, flat, "flat", DemoWorlds.Generators, definitions, createV3: true))
            {
                session.Terrain.LoadSection(coord, session.Terrain.GenerateSection(coord));
                using var stream = new SectionStreamer(session.Terrain, null);
                Check(stream.Edit(cell, definitions.HandleOf("demo:koper")) && session.Flush(), "textured edit");
            }
            foreach (var registry in new[] { DemoMaterials.Registry, definitions })
            {
                using var session = WorldSession.Open(path, flat, "flat", DemoWorlds.Generators, registry);
                session.Terrain.LoadSection(coord, session.Terrain.GenerateSection(coord));
                var entry = session.Materials[session.Terrain.Get(cell)];
                Check(entry.Key == "demo:koper" && (entry.IsMissing ? registry == DemoMaterials.Registry :
                    entry.Definition.Textures?.Top == "voxelith:block/copper"), "persisted texture material identity");
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
