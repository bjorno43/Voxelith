using System.Numerics;
using System.Runtime.InteropServices;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VoxelAoSmoke
{
    private sealed class Fixture(Cell anchor, WorldBounds bounds) : ISectionGenerator
    {
        public WorldBounds Bounds => bounds;
        public byte Sample(Cell p)
        {
            if (!Bounds.Contains(p.Y)) return 0;
            int x = p.X - anchor.X, y = p.Y - anchor.Y, z = p.Z - anchor.Z;
            return ((x >> 3) + (y >> 3) + (z >> 3)) % 3 == 0 ? (byte)0 :
                (byte)(1 + (((x >> 2) ^ (y >> 2) ^ (z >> 2)) & 3));
        }
    }

    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidDataException(error);
    }

    private static Cell P(Vector3 p) => new((int)p.X, (int)p.Y, (int)p.Z);
    private sealed record Quad(Vector3 A, Vector3 B, Vector3 C, Vector3 D, uint Surface,
        int La, int Lb, int Lc, int Ld, bool Flipped);

    // Every unit square retains its material/direction/exponent; also check every interior AO
    // corner and the center against the generator, independently of halo, packing or merge order.
    private static Dictionary<(Cell, int), uint> Audit(IEnumerable<Quad> quads, Fixture? generator, Cell origin)
    {
        var faces = new Dictionary<(Cell, int), uint>();
        foreach (var q in quads)
        {
            int side = (int)(q.Surface & 7);
            var n = Mesher.FaceNormal(side).Position;
            var u = Vector3.Normalize(q.B - q.A);
            var v = Vector3.Normalize(q.D - q.A);
            int w = (int)Vector3.Distance(q.B, q.A), h = (int)Vector3.Distance(q.D, q.A);
            Check(Vector3.Cross(u, v) == n && q.C == q.B + q.D - q.A, "AO winding or extent");
            if (generator != null) Check(q.Flipped == (q.La + q.Lc > q.Lb + q.Ld), "AO diagonal");
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    var cell = q.A + u * i + v * j;
                    Check(faces.TryAdd((P(cell), side), q.Surface), "AO overlapping face");
                    if (generator == null) continue;
                    Cell outside = origin + P(cell + Vector3.Min(n, Vector3.Zero));
                    int Solid(int dx, int dy) => generator.Sample(outside + P(dx * u + dy * v)) != 0 ? 1 : 0;
                    int Light(int dx, int dy)
                    {
                        int a = Solid(0, 0), b = Solid(dx, 0), c = Solid(0, dy), d = Solid(dx, dy);
                        return b + c == 2 || a + d == 2 ? 0 : 3 - a - b - c - d;
                    }
                    int a = Light(-1, -1), b = Light(1, -1), c = Light(1, 1), d = Light(-1, 1);
                    for (int k = 0; k < 5; k++)
                    {
                        float x = k == 4 ? .5f : k & 1, y = k == 4 ? .5f : k >> 1;
                        float truth = Interpolate(a, b, c, d, x, y, a + c > b + d);
                        float actual = Interpolate(q.La, q.Lb, q.Lc, q.Ld, (i + x) / w, (j + y) / h, q.Flipped);
                        Check(Math.Abs(truth - actual) < 1e-4, "AO source, face order or greedy interpolation");
                    }
                }
        }
        return faces;
    }

    private static float Interpolate(int a, int b, int c, int d, float x, float y, bool flip) =>
        flip ? x + y <= 1 ? a + (b - a) * x + (d - a) * y : c + (b - c) * (1 - y) + (d - c) * (1 - x) :
        x >= y ? a + (b - a) * x + (c - b) * y : a + (c - d) * x + (d - a) * y;

    private static IEnumerable<Quad> Decode(Vertex[] vertices)
    {
        for (int i = 0; i < vertices.Length; i += 6)
            yield return new(vertices[i].Position, vertices[i + 1].Position, vertices[i + 2].Position,
                vertices[i + 5].Position, vertices[i].Surface, 3, 3, 3, 3, false);
    }

    private static IEnumerable<Quad> Decode(VoxelGpuVertex[] vertices)
    {
        for (int i = 0; i < vertices.Length; i += 6)
        {
            var a = vertices[i]; var b = vertices[i + 1]; var d = vertices[i + 5];
            bool flip = vertices[i + 2].Local == d.Local;
            var c = vertices[i + (flip ? 4 : 2)];
            yield return new(a.Local.Position, b.Local.Position, c.Local.Position, d.Local.Position, a.Surface,
                a.XAndAo & 3, b.XAndAo & 3, c.XAndAo & 3, d.XAndAo & 3, flip);
        }
    }

    private static void Geometry(SectionCoord first, bool clipped)
    {
        var origin = first.Origin;
        var generator = new Fixture(origin, new(origin.Y - (clipped ? 3 : 64), origin.Y + (clipped ? 29 : 64)));
        var terrain = new Terrain(generator, retainUnloadedEdits: true);
        var config = new VoxelAo();
        var cache = new AoSources(terrain, config);
        cache.Move(first, config.SourceReach);
        var coarse = VolumeBrick.At(first, 1);
        var keys = new HashSet<VolumeBrick> { coarse };
        for (int side = 0; side < 6; side++)
            for (int v = 0; v < 2; v++)
                for (int u = 0; u < 2; u++)
                    keys.Add(VolumeBrick.At(first.Offset(VolumeSeams.Point(side, (side & 1) == 0 ? 2 : -1, u, v)), 0));
        var cut = new VolumeCut(keys, terrain.Bounds, balanced: true);
        var grids = keys.ToDictionary(k => k, k => VolumeGrid.Generate(terrain, k, terrain.SnapshotVolumeEdits(k)));
        foreach (var (brick, grid) in grids)
        {
            if (grid.State == SectionState.Empty) continue;
            var neighbors = cut.Neighbors(brick).Select(face => face.Select(k => grids[k]).ToArray()).ToArray();
            var expected = Audit(Decode(VolumeSeams.Build(grid, neighbors)), null, brick.Origin);
            var packed = SectionMeshWork.BuildAo(grid, neighbors, cache.Capture(brick), null) ?? throw new InvalidDataException($"Fixture hit AO limit for {brick}.");
            var actual = Audit(Decode(packed), generator, brick.Origin);
            Check(expected.Count == actual.Count && expected.All(p => actual.TryGetValue(p.Key, out var value) && value == p.Value),
                "Mixed boundary geometry or surface identity changed");
        }
    }

    internal static int Run()
    {
        Check(Marshal.SizeOf<VoxelGpuVertex>() == 16, "GPU stride");
        uint surface = Vertex.Pack(Vertex.SlotMask, 5) | (15u << Vertex.LodShift);
        var vertex = VoxelGpuVertex.Pack(new(-32, 1024, 5), 2, surface);
        Check(vertex.Local == new Cell(-32, 1024, 5) && vertex.Surface == surface && (vertex.XAndAo & 3) == 2, "GPU slot or position");
        Geometry(new(-2, -2, -2), false);
        Geometry(new(2100000, -4, -2100000), true);
        SourceBudgets();
        Snapshots();
        StreamingEdits(async: true);
        StreamingEdits(async: false);
        Fallback(new Checkerboard(), "fragmentation");
        var missing = new MissingHalo();
        Fallback(missing, "unavailable diagonal source", cut =>
        {
            foreach (var brick in cut.Leaves.Where(b => b.Level == 0))
            {
                var corner = brick.First.Offset(new(1, 0, 1));
                if (cut.At(corner) is not { Level: > 0 }) continue;
                missing.Unavailable = corner;
                return;
            }
            throw new InvalidDataException("Expected a diagonal source outside detail residency.");
        });
        Check(missing.Misses > 0, "Fallback never queried the unavailable source");
        Console.WriteLine("AO passed: six mixed faces, exact material and AO coverage, signed large origins, clipped bands, stale and missing corner masks.");
        return 0;
    }

    private sealed class Checkerboard : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 16);
        public byte Sample(Cell p) => (uint)p.X < 16 && (uint)p.Z < 16 ? (byte)((p.X ^ p.Y ^ p.Z) & 1) : (byte)0;
    }

    // The coarse generator can represent the surface even if original data for a halo is unavailable.
    private sealed class MissingHalo : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 16);
        public SectionCoord Unavailable;
        public int Misses;
        public byte Sample(Cell p) => (byte)(p.Y < 8 ? 1 : 0);
        private readonly SectionData slab = SectionData.Pack(Enumerable.Range(0, 4096)
            .Select(i => (uint)(i < 2048 ? 1 : 0)).ToArray());
        public SectionData GenerateSection(SectionCoord coord)
        {
            if (coord != Unavailable) return slab;
            Interlocked.Increment(ref Misses);
            return default;
        }
    }

    private static void Fallback(ISectionGenerator generator, string reason, Action<VolumeCut>? prepare = null)
    {
        var terrain = new Terrain(generator, retainUnloadedEdits: true);
        var settings = new VolumeLodSettings(128, 128, 4) { Ao = new(32) };
        using var streamer = new VolumeLodStreamer(terrain, (_, _) => { }, settings, (_, _) => { });
        var request = new SectionBox(new(MinX: -1, MaxX: 1, MinZ: -1, MaxZ: 1), -1, 1);
        var expected = new VolumeCut(default, request, terrain.Bounds, false, settings);
        prepare?.Invoke(expected);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!streamer.IsSettled(default, request))
        {
            streamer.Tick(default, request, 0, 12, _ => true);
            Thread.Sleep(1);
            if (clock.Elapsed.TotalSeconds > 25) throw new TimeoutException("AO fallback stalled");
        }
        Check(streamer.ActiveAoRadius == 0 && streamer.AoFallbacks == 1 && streamer.BudgetFallbacks == 0 &&
            streamer.Coverage!.SetEquals(expected.Leaves) && streamer.ActiveSeamsMatch(), $"Wrong fallback topology after {reason}");
    }

    private sealed class Platform : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 32);
        public byte Sample(Cell p) => (byte)(p.Y < 4 || p.Y < 16 && p.X is >= -22 and < -12 &&
            p.Z is >= -6 and < 4 ? 1 : 0);
    }

    private static void StreamingEdits(bool async)
    {
        var terrain = new Terrain(new Platform(), retainUnloadedEdits: true);
        var cell = new Cell(-16, 16, 0);
        var owner = SectionCoord.FromCell(cell);
        var diagonal = SectionCoord.FromCell(cell + new Cell(-1, -1, -1));
        terrain.LoadSection(owner, terrain.GenerateSection(owner));
        var settings = new VolumeLodSettings(128, 128, 4, LocalPublication: true, AsyncPlanning: async) { Ao = new(32) };
        var geometries = new Dictionary<VolumeMesh, VoxelGpuVertex[]>();
        bool allowUpload = true;
        using var streamer = new VolumeLodStreamer(terrain, (key, vertices) =>
        {
            if (vertices.Length == 0) geometries.Remove(key);
        }, settings, (key, vertices) => { if (key.Brick.First == diagonal) geometries[key] = vertices; });
        var detail = new SectionBox(new(MinX: owner.X - 2, MaxX: owner.X + 2, MinZ: owner.Z - 2, MaxZ: owner.Z + 2), owner.Y - 2, owner.Y + 2);
        void Tick() => streamer.Tick(owner, detail, 0, 12, _ => allowUpload);
        void Until(Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Tick();
                Thread.Sleep(1);
                if (clock.Elapsed.TotalSeconds > 25) throw new TimeoutException("AO edit publication stalled");
            }
        }
        void Set(uint material)
        {
            Span<SectionCoord> affected = stackalloc SectionCoord[4];
            Check(terrain.SetSection(cell, material, affected) > 0, "Expected real edit");
            streamer.Invalidate(cell);
        }
        void Settle() => Until(() => streamer.IsSettled(owner, detail));
        Settle();
        var original = streamer.ActiveMeshAt(diagonal)!.Value;
        var before = geometries[original];
        long count = streamer.Published;
        allowUpload = false;
        Set(1);
        Until(() => streamer.Published > count);
        Check(streamer.ActiveMeshAt(diagonal) == original, "Partial AO group became visible");
        Set(0);
        allowUpload = true;
        Settle();
        Check(before.AsSpan().SequenceEqual(geometries[streamer.ActiveMeshAt(diagonal)!.Value]), "Stale staged AO accepted after undo");
        Set(1);
        Settle();
        var changed = streamer.ActiveMeshAt(diagonal)!.Value;
        Check(!before.AsSpan().SequenceEqual(geometries[changed]), "Body-diagonal AO did not change");
        Set(2);
        Settle();
        Check(streamer.ActiveMeshAt(diagonal) == changed && streamer.ActiveSeamsMatch(), "Material-only diagonal remesh");
    }

    private static void SourceBudgets()
    {
        var tall = new WorldBounds(-2048, 2048);
        var shallow = new WorldBounds(0, 64);
        var request = new VoxelAo(49);
        var middle = new SectionCoord(-12, -5, 23);
        var edge = middle with { Y = tall.FirstSectionY };
        int Radius(int requested, int limit) =>
            new VoxelAo(requested, MaskLimit: limit).LimitToBudget(middle, tall)?.Radius ?? 0;

        Check(Radius(47, 4096) == 47 && Radius(48, 3375) == 48 && Radius(49, 4096) == 48 &&
            Radius(96, 4096) == 48, "Tall-world radius cliff");
        Check(Radius(49, 3374) == 32 && Radius(49, 2196) == 16 &&
            Radius(49, 1330) == 0 && Radius(16, 1331) == 16, "Source envelope thresholds");
        Check(request.LimitToBudget(edge, tall) == request &&
            request.LimitToBudget(edge with { Y = tall.LastSectionY }, tall) == request &&
            request.LimitToBudget(edge with { Y = edge.Y + 5 }, tall) == request &&
            request.LimitToBudget(edge with { Y = edge.Y + 6 }, tall)?.Radius == 48 &&
            new VoxelAo(96).LimitToBudget(default, shallow)?.Radius == 96,
            "World-clipped AO budget");
        Check(new VoxelAo(MaskLimit: 0).LimitToBudget(edge with { Y = edge.Y - 100 }, tall) == null,
            "Zero budget outside the world");

        var terrain = new Terrain(new Fixture(default, tall), retainUnloadedEdits: true);
        var cache = new AoSources(terrain, request);
        var reduced = request.LimitToBudget(middle, tall)!;
        cache.Move(middle, request.SourceReach);
        var corner = VolumeBrick.At(middle.Offset(new(request.SourceReach - 1, 0, 0)), 0);
        var snapshot = cache.Capture(corner);
        Check(cache.Count == 27, "Expected the full source halo");
        cache.Move(middle, reduced.SourceReach);
        Check(cache.Count == 18 && snapshot.TryFill(new byte[18 * 18 * 18]), "Shrinking a live halo");
    }

    private static void Snapshots()
    {
        var generator = new Fixture(default, new(-64, 64));
        var terrain = new Terrain(generator, retainUnloadedEdits: true);
        var config = new VoxelAo();
        var cache = new AoSources(terrain, config);
        cache.Move(default, config.SourceReach);
        var owner = VolumeBrick.At(default, 0);
        var corner = VolumeBrick.At(new(-1, -1, -1), 0);
        terrain.LoadSection(default, terrain.GenerateSection(default));
        var before = cache.Capture(corner);
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        Check(!before.Solid(16, 16, 16), "Old body diagonal");
        var rev = terrain.OccupancyRevision;
        terrain.SetSection(default, 1, affected);
        cache.Invalidate(default);
        var after = cache.Capture(corner);
        var stale = Task.Run(() => before.Solid(16, 16, 16));
        Check(after.Solid(16, 16, 16) && !stale.Result && terrain.OccupancyRevision == rev + 1, "Concurrent diagonal edit");
        terrain.SetSection(default, 3, affected);
        Check(terrain.OccupancyRevision == rev + 1, "Solid-to-solid invalidated occupancy");
        var absent = Enumerable.Repeat(new Lazy<AoMask>(() => AoMask.Air), 27).ToArray();
        absent[26] = new(() => AoMask.Unknown);
        Check(!new AoHalo(owner, absent).TryFill(new byte[18 * 18 * 18]), "Unknown halo treated as air");
        var noisy = new uint[4096];
        for (int i = 0; i < noisy.Length; i++)
            noisy[i] = (uint)((i ^ (i >> 4) ^ (i >> 8)) & 1);
        var dense = new VolumeGrid(owner, SectionData.Pack(noisy));
        var emptySides = Enumerable.Range(0, 6).Select(_ => Array.Empty<VolumeGrid>()).ToArray();
        Check(SectionMeshWork.BuildAo(dense, emptySides, cache.Capture(owner), null) == null, "Unbounded checkerboard mesh");
        Check(new VoxelAo(MaskLimit: 1).LimitToBudget(default, terrain.Bounds) == null, "Insufficient budget accepted");
        var edge = VolumeBrick.At(new(5, 0, 0), 0);
        Check(!new VoxelAo(48).Includes(default, edge, false) && new VoxelAo(48).Includes(default, edge, true), "AO hysteresis");
    }
}
