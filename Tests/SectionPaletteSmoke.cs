using System.Numerics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class SectionPaletteSmoke
{
    private const int Size = 16, Volume = SectionData.Volume;
    private static uint Handle(int i) => 7u | ((uint)i << 16);

    public static int Run()
    {
        Check(default(SectionData).State == SectionState.Unknown && SectionData.Empty.State == SectionState.Empty,
            "Unknown and known air must differ.");
        var cells = new uint[Volume];
        for (int k = 1; k <= Volume; k++)
        {
            for (int i = 0; i < Volume; i++) cells[i] = Handle(((i * 1637) & 4095) % k);
            var data = SectionData.Pack(cells);
            int bits = k == 1 ? 0 : k >= 2560 ? 32 : BitOperations.Log2((uint)(k - 1)) + 1;
            int bytes = bits == 32 ? 16384 : bits == 0 ? 0 : 4 * k + 512 * bits;
            Check(data.Diversity == k && data.Bits == bits && data.PayloadBytes == bytes, $"Storage at {k}.");
            for (int i = 0; i < Volume; i++)
                if (data.Get(i) != cells[i]) throw new InvalidDataException($"Decode at {k}/{i}.");
            if (k is 1 or 2559 or 2560 || BitOperations.IsPow2(k) || BitOperations.IsPow2(k - 1))
            {
                var added = data.WithEdit(63, uint.MaxValue);
                var undo = added.WithEdit(63, cells[63]);
                Check(added.Get(63) == uint.MaxValue && undo.Bits == bits && undo.Diversity == k, $"Undo at {k}.");
                for (int i = 0; i < Volume; i++)
                    Check(data.Get(i) == cells[i] && undo.Get(i) == cells[i] &&
                        added.Get(i) == (i == 63 ? uint.MaxValue : cells[i]), "Snapshot or adjacent bits changed.");
            }
        }
        // Exercise both directions of the exact dense escape and every packed width boundary.
        foreach (int k in new[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 2559 })
        {
            for (int i = 0; i < Volume; i++) cells[i] = i < k ? Handle(i) : Handle(0);
            var original = SectionData.Pack(cells);
            var next = original.WithEdit(4095, Handle(k));
            var back = next.WithEdit(4095, Handle(0));
            Check(next.Diversity == k + 1 && next.Bits == (k == 2559 ? 32 : BitOperations.Log2((uint)k) + 1) &&
                back.Bits == original.Bits && next.Get(4095) == Handle(k), "Width transition.");
        }
        var single = SectionData.Empty.WithEdit(63, uint.MaxValue);
        Check(single.State == SectionState.Mixed && single.WithEdit(63, 0).State == SectionState.Empty &&
            single.WithEdit(63, Handle(2)).Get(63) == Handle(2) && single.Get(63) == uint.MaxValue, "Singleton replacement.");
        CheckFaces(2);
        CheckFaces(255);
        CheckFaces(256);
        CheckFaces(4096);
        SignedWorld();
        Console.WriteLine("M2 passed: all 4096 cardinalities, COW edits, six face oracles, halo-only token promotion, concurrent snapshots, signed unload/reload and wide v3 disk recovery.");
        return 0;
    }

    private readonly record struct Surface(int Side, int Index, uint Material);

    private readonly record struct Raster(HashSet<Surface> Faces) : IQuadSink
    {
        public void Quad(uint handle, int side, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            var lower = Vector3.Min(a, c);
            var upper = Vector3.Max(a, c);
            var n = Mesher.FaceNormal(side);
            Check(Vector3.Dot(Vector3.Cross(b - a, d - a), n.Position) > 0, "Inverted winding.");
            for (int y = (int)lower.Y; y < (int)upper.Y + Math.Abs(n.Y); y++)
            for (int z = (int)lower.Z; z < (int)upper.Z + Math.Abs(n.Z); z++)
            for (int x = (int)lower.X; x < (int)upper.X + Math.Abs(n.X); x++)
            {
                int index = Terrain.Offset(x - Math.Max(0, n.X), y - Math.Max(0, n.Y), z - Math.Max(0, n.Z));
                Check(Faces.Add(new(side, index, handle)), "Overlapping quad.");
            }
        }
    }

    private static void CheckFaces(int count)
    {
        var center = new uint[Volume];
        var halo = Enumerable.Range(0, 6).Select(_ => new uint[Volume]).ToArray();
        for (int i = 0; i < Volume; i++)
        {
            center[i] = i > count && (i % 7 == 0) ? 0 : Handle(i % count);
            for (int side = 0; side < 6; side++)
                halo[side][i] = (i + side) % 3 == 0 ? 0 : Handle(count - 1 - (i + side) % count);
        }
        var adjacent = halo.Select(a => SectionData.Pack(a)).ToArray();
        var section = new SectionNeighborhood(SectionData.Pack(center), adjacent[1], adjacent[0], adjacent[3],
            adjacent[2], adjacent[5], adjacent[4]);
        var expected = new HashSet<Surface>();
        for (int y = 0; y < Size; y++)
        for (int z = 0; z < Size; z++)
        for (int x = 0; x < Size; x++)
        {
            int i = Terrain.Offset(x, y, z);
            if (center[i] == 0) continue;
            for (int side = 0; side < 6; side++)
            {
                var p = new Cell(x, y, z) + Mesher.FaceNormal(side);
                var source = (uint)p.X < Size && (uint)p.Y < Size && (uint)p.Z < Size ? center : halo[side];
                if (source[SectionCoord.Index(p)] == 0) expected.Add(new(side, i, center[i]));
            }
        }
        var actual = new HashSet<Surface>();
        Check(SectionMeshWork.Visit(section, new Raster(actual)) == (count > 255 ? 16 : 8) &&
            actual.SetEquals(expected), $"Six-sided coverage or resolved identity at {count}.");
        if (count == 255)
        {
            int width = SectionMeshWork.Visit(section with { North = SectionData.Filled(uint.MaxValue) }, new Raster([]));
            Check(width == 16, "Only the north face supplied token 256.");
        }
        var hidden = new SectionNeighborhood(SectionData.Filled(uint.MaxValue), default, default, default,
            default, default, default) { HideUnknownFaces = true };
        actual.Clear();
        SectionMeshWork.Visit(hidden, new Raster(actual));
        Check(actual.Count == 0, "Unknown neighbor exposed a wide material.");
    }

    private sealed class WideGenerator(uint solid) : ISectionGenerator
    {
        public WorldBounds Bounds => new(-32, 16);
        public byte Sample(Cell cell) => throw new InvalidOperationException("Unexpected legacy generator path.");
        public uint SampleHandle(Cell cell) => solid;
    }

    private static void SignedWorld()
    {
        var registry = DemoMaterials.Registry.ForWorld(Enumerable.Range(0, 65536).Select(i => $"test:m{i:D5}").ToArray());
        uint solid = registry.HandleOf("test:m65535"), second = registry.HandleOf("test:m65534");
        var generator = new WideGenerator(solid);
        var world = new Terrain(generator, retainUnloadedEdits: true);
        var coord = new SectionCoord(-2, -1, -3);
        var cell = coord.Origin + new Cell(15, 15, 15);
        world.LoadSection(coord, world.GenerateSection(coord));
        var before = world.SnapshotSection(coord);
        using var reading = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var task = Task.Run(() =>
        {
            uint first = before.Center.Get(4095);
            reading.Set();
            release.Wait();
            var faces = new HashSet<Surface>();
            SectionMeshWork.Visit(before, new Raster(faces));
            return first == solid && faces.Count == 1536 && faces.All(f => f.Material == solid);
        });
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        try
        {
            reading.Wait();
            world.SetSection(cell, second, affected);
            world.SetSection(coord.Origin, 0, affected);
            Check(world.UnloadSection(coord) && !world.TryGetHandle(cell, out _), "Eviction.");
            world.LoadSection(coord, world.GenerateSection(coord));
            Check(world.TryGetHandle(cell, out var value) && value == second && world.EditRevision == 2 &&
                world.Cast(cell.Position + new Vector3(.5f), Vector3.UnitX, 2)?.Hit == cell, "Reload or wide raycast.");
        }
        finally { release.Set(); }
        Check(task.GetAwaiter().GetResult(), "Worker snapshot changed during eviction or edits.");
        var dir = Directory.CreateDirectory(Path.Combine("obj", $"section-palette-{Guid.NewGuid():N}"));
        try
        {
            var path = Path.Combine(dir.FullName, "signed.json");
            using (var store = new WorldSaveStore(path))
                store.Save(MaterialWorldSave.Capture(new(1337, "wide-fixture", 1), world.Bounds, registry, world.CopyMaterialEdits()));
            var restored = new Terrain(generator, retainUnloadedEdits: true);
            using (var store = new WorldSaveStore(path)) store.Load()!.Restore(restored, registry);
            restored.LoadSection(coord, restored.GenerateSection(coord));
            Check(restored.TryGetHandle(cell, out var value) && value == second && value > 65535 &&
                restored.TryGetHandle(coord.Origin, out var air) && air == 0, "Wide v3 recovery.");
            restored.SetSection(cell, solid, affected);
            restored.SetSection(coord.Origin, solid, affected);
            Check(restored.CopyMaterialEdits().Length == 0 && restored.GetSection(coord).State == SectionState.Uniform, "Undo.");
            var interactive = new Terrain(generator, sessionMaterials: registry);
            try { interactive.GenerateSection(coord); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("A wide generated section reached the interactive pipeline.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
