using System.Diagnostics;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class LegacyVolumeSmoke
{
    private const int Seed = 1337;
    private static readonly VolumeLodSettings Coverage = new(2048, 512, 8);

    public static void Run()
    {
        VerifyBoundaryBands();
        VerifyAdaptiveSeams();
        VerifyAdaptiveVerticalBrickSeam();
        foreach (var generator in new[] { "hills", "flat", "alpine" })
        {
            VerifyDetail(generator);
            CompareCoarseProfile(generator);
            VerifySave(generator);
        }
        VerifyAlpineFeatures();
    }

    private static void VerifyBoundaryBands()
    {
        var root = VolumeBrick.At(new(-8, 0, -8), 6);
        var hills = new VolumeWorldBoundary(new(0, 48));
        Require(hills.Layout(root)!.SequenceEqual(new VolumeBand[] { new(0, 32), new(32, 16) }),
            "The 48-high world did not use 32- and 16-voxel cubes inside a coarse brick.");
        int[] limits = [-119, -65, -63, -49, -1, 0, 1, 47, 49, 64, 81, 127];
        foreach (int min in limits)
        foreach (int max in limits)
        {
            if (max <= min) continue;
            var boundary = new VolumeWorldBoundary(new(min, max));
            VolumeBand? previous = null;
            for (int rootY = min >> 10; rootY <= (max - 1) >> 10; rootY++)
            {
                var brick = new VolumeBrick(root.Tile, rootY);
                var bands = boundary.Layout(brick)!;
                foreach (var band in bands)
                {
                    if (previous is { } last)
                        Require(last.End == band.Y && last.Step <= 2 * band.Step && band.Step <= 2 * last.Step,
                            "An unaligned world limit introduced a hole or an unbalanced vertical interface.");
                    else
                        Require(band.Y == min, "The lower world limit moved.");
                    Require((band.Y & (band.Step - 1)) == 0, "A world boundary cell lost dyadic alignment.");
                    previous = band;
                }
            }
            Require(previous?.End == max, "The upper world limit moved.");
        }

        var focus = new SectionCoord(-2, 1, 3);
        var detail = new SectionBox(ChunkRectangle.Around(focus.Column, 3), 0, 2);
        var cut = new VolumeCut(focus, detail, new(0, 48), coarse: false, Coverage);
        Require(cut.Leaves.Count < 4000 && cut.Leaves.Any(brick => brick.Level == 6) &&
            cut.At(new(focus.X, 3, focus.Z)) == null, "The shallow world refined its entire horizon or exceeded its bounds.");
        foreach (var brick in cut.Leaves)
            foreach (var side in cut.Neighbors(brick))
                Require(side.All(other => Math.Abs(other.Level - brick.Level) <= 1), "Brick balancing failed at a shallow boundary.");
    }

    private static void VerifyAdaptiveSeams()
    {
        var root = VolumeBrick.At(new(0, 0, 0), 6);
        var terrain = new Terrain(new BandFixture());
        var grid = Build(terrain, root);
        var open = new VolumeGrid[6][] { [], [], [], [], [], [] };
        var mesh = VolumeSeams.Build(grid, open);
        Require(mesh.All(vertex => vertex.Position.Y is >= 0 and <= 48), "The boundary mesh exceeded the exact height.");
        VerifyPlane(grid, mesh, 2, 32, 64, (u, v) => grid.IsSolidAt(new(v, 31, u)) && !grid.IsSolidAt(new(v, 32, u)));
        VerifyPlane(grid, mesh, 3, 32, 64, (u, v) => grid.IsSolidAt(new(v, 32, u)) && !grid.IsSolidAt(new(v, 31, u)));
        VerifyPlane(grid, mesh, 2, 48, 64, (u, v) => grid.IsSolidAt(new(v, 47, u)));
        VerifyPlane(grid, mesh, 3, 0, 64, (u, v) => grid.IsSolidAt(new(v, 0, u)));
        Require(mesh.Any(v => (v.Surface >> Vertex.LodShift) == 5) && mesh.Any(v => (v.Surface >> Vertex.LodShift) == 4),
            "The mixed brick did not emit geometry at both cube scales.");

        foreach (int side in new[] { 0, 1, 4, 5 })
        {
            var coord = root.First.Offset(VolumeSeams.Outside(side, root.Span, 0, 0));
            var other = Build(terrain, VolumeBrick.At(coord, 5));
            var neighbors = new VolumeGrid[6][] { [], [], [], [], [], [] };
            neighbors[side] = [other];
            var reverse = new VolumeGrid[6][] { [], [], [], [], [], [] };
            reverse[side ^ 1] = [grid];
            var a = VolumeSeams.Build(grid, neighbors);
            var b = VolumeSeams.Build(other, reverse);
            int face = (side & 1) == 0 ? root.Size : 0;
            var aHits = VolumeSeamGeometrySmoke.Rasterize(a, root.Origin, root.Origin, side, face, 64);
            var bHits = VolumeSeamGeometrySmoke.Rasterize(b, other.Brick.Origin, root.Origin, side ^ 1, face, 64);
            int exposed = 0;
            for (int v = 0; v < 64; v++)
            for (int u = 0; u < 64; u++)
            {
                var outside = root.Origin + VolumeSeams.Outside(side, root.Size, u, v);
                var inside = root.Origin + VolumeSeams.Point(side, (side & 1) == 0 ? root.Size - 1 : 0, u, v);
                bool aSolid = grid.IsSolidAt(inside), bSolid = other.IsSolidAt(outside);
                Require(inside.Y >= 48 || Math.Max(grid.StepAt(inside.Y), other.StepAt(outside.Y)) <=
                    2 * Math.Min(grid.StepAt(inside.Y), other.StepAt(outside.Y)),
                    "The effective cube resolutions jumped more than one step at an XZ seam.");
                if (aSolid != bSolid) exposed++;
                CheckHits(aHits, v * 64 + u, aSolid && !bSolid);
                CheckHits(bHits, v * 64 + u, bSolid && !aSolid);
            }
            Require(exposed > 0, "The adaptive side fixture did not exercise an exposed seam.");
        }
    }

    private static void VerifyPlane(VolumeGrid grid, Vertex[] mesh, int side, int plane, int size, Func<int, int, bool> expected)
    {
        var hits = VolumeSeamGeometrySmoke.Rasterize(mesh, grid.Brick.Origin, grid.Brick.Origin, side, plane, size);
        int exposed = 0;
        for (int v = 0; v < size; v++)
        for (int u = 0; u < size; u++)
        {
            bool visible = expected(u, v);
            if (visible) exposed++;
            CheckHits(hits, v * size + u, visible);
        }
        Require(exposed > 0, "The adaptive plane fixture did not exercise a visible patch.");
    }

    private static void VerifyAdaptiveVerticalBrickSeam()
    {
        var world = new Terrain(new SignedBandFixture());
        var lower = Build(world, VolumeBrick.At(new(0, -1, 0), 6));
        var upper = Build(world, VolumeBrick.At(new(0, 0, 0), 5));
        Require(lower.TopY == upper.BottomY && lower.TopY == 0 &&
            Math.Max(lower.StepAt(-1), upper.StepAt(0)) <= 2 * Math.Min(lower.StepAt(-1), upper.StepAt(0)),
            "The signed limits produced an unbalanced vertical brick interface.");
        var a = VolumeSeams.Build(lower, [[], [], [upper], [], [], []]);
        var b = VolumeSeams.Build(upper, [[], [], [], [lower], [], []]);
        int face = -lower.Brick.Origin.Y;
        var aHits = VolumeSeamGeometrySmoke.Rasterize(a, lower.Brick.Origin, lower.Brick.Origin, 2, face, 64);
        var bHits = VolumeSeamGeometrySmoke.Rasterize(b, upper.Brick.Origin, lower.Brick.Origin, 3, face, 64);
        int exposed = 0;
        for (int v = 0; v < 64; v++)
        for (int u = 0; u < 64; u++)
        {
            bool aSolid = lower.IsSolidAt(new(v, -1, u)), bSolid = upper.IsSolidAt(new(v, 0, u));
            if (aSolid != bSolid) exposed++;
            CheckHits(aHits, v * 64 + u, aSolid && !bSolid);
            CheckHits(bHits, v * 64 + u, bSolid && !aSolid);
        }
        Require(exposed > 0, "The signed fixture did not exercise an exposed Y seam.");
    }

    private static void CheckHits(int[] hits, int index, bool exposed)
    {
        int count = exposed ? 1 : 0;
        Require(hits[2 * index] == count && hits[2 * index + 1] == count,
            "An adaptive cube interface had missing or overlapping triangle coverage.");
    }

    private static void VerifyDetail(string generator)
    {
        var columns = new Terrain(DemoWorlds.Generators.Create(new(Seed, generator, 1)));
        var home = new ChunkCoord(-1, 0);
        foreach (var column in new[] { home, home.Offset(-1, 0), home.Offset(1, 0), home.Offset(0, -1), home.Offset(0, 1) })
            columns.Load(column, columns.GenerateChunk(column));
        var grids = new Dictionary<VolumeBrick, VolumeGrid>();
        VolumeGrid GridAt(VolumeBrick brick)
        {
            if (!grids.TryGetValue(brick, out var grid))
                grids.Add(brick, grid = Build(columns, brick));
            return grid;
        }
        var reference = new HashSet<(Cell Cell, uint Surface)>();
        var result = new HashSet<(Cell Cell, uint Surface)>();
        AddCoverage(columns.BuildMesh(home), home.Origin, reference);
        for (int y = 0; y < columns.Bounds.SectionCount; y++)
        {
            var coord = new SectionCoord(home.X, y, home.Z);
            var brick = VolumeBrick.At(coord, 0);
            var level0 = GridAt(brick);
            for (int v = 0; v < SectionData.Volume; v++)
            {
                var local = new Cell(v & 15, v >> 8, (v >> 4) & 15);
                Require(columns.Get(coord.Origin + local) == level0.MaterialAt(coord.Origin + local, 0),
                    $"Volume detail changed the {generator} voxel data.");
            }
            var neighbors = Enumerable.Range(0, 6).Select(side =>
            {
                var adjacent = coord.Offset(Mesher.FaceNormal(side));
                return columns.IntersectsWorld(adjacent) ? new[] { GridAt(VolumeBrick.At(adjacent, 0)) } : [];
            }).ToArray();
            AddCoverage(VolumeSeams.Build(level0, neighbors), coord.Origin, result);
        }
        Require(reference.SetEquals(result), $"The {generator} detail face coverage changed.");
    }

    private static void AddCoverage(Vertex[] mesh, Cell origin, HashSet<(Cell Cell, uint Surface)> faces)
    {
        for (int i = 0; i < mesh.Length; i += 6)
        {
            var a = mesh[i].Position;
            var b = mesh[i + 1].Position;
            var c = mesh[i + 2].Position;
            var d = mesh[i + 5].Position;
            Require(a + c == b + d, "A voxel quad lost its fourth corner alignment.");
            var lo = Vector3.Min(a, c);
            var hi = Vector3.Max(a, c);
            for (int z = (int)lo.Z; z < Math.Max(hi.Z, lo.Z + 1); z++)
            for (int y = (int)lo.Y; y < Math.Max(hi.Y, lo.Y + 1); y++)
            for (int x = (int)lo.X; x < Math.Max(hi.X, lo.X + 1); x++)
                Require(faces.Add((origin + new Cell(x, y, z), mesh[i].Surface)), "Detail faces overlap.");
        }
    }

    private static void CompareCoarseProfile(string generator)
    {
        var world = new Terrain(DemoWorlds.Generators.Create(new(Seed, generator, 1)));
        var tile = new LodTile(6, -1, 0);
        var old = LodMesher.Downsample(world, tile, []);
        var grid = Build(world, new VolumeBrick(tile, 0));
        int legacyCovered = 0, volumeCovered = 0, maxDelta = 0;
        int sourceCovered = 0, volumeMissed = 0, volumeExtra = 0;
        var heightErrors = new List<int>();
        var materials = new SortedSet<uint>();
        for (int z = 8; z < tile.ChunkSpan * Terrain.ChunkSize; z += 16)
        for (int x = 8; x < tile.ChunkSpan * Terrain.ChunkSize; x += 16)
        {
            int legacyY = 0;
            for (int layer = old.Layers - 1; layer >= 0; layer--)
                if (old.IsSolid(x / tile.CellSize, layer, z / tile.CellSize))
                {
                    legacyY = tile.BottomY(world.WorldHeight) + (layer + 1) * tile.CellSize;
                    break;
                }
            if (legacyY != 0) legacyCovered++;
            int volumeY = grid.TopY;
            uint surface = VoxelMaterial.Air;
            while (volumeY > grid.BottomY)
            {
                surface = grid.MaterialAt(tile.Origin + new Cell(x, volumeY - 1, z), 2);
                if (surface != VoxelMaterial.Air) break;
                volumeY -= grid.StepAt(volumeY - 1);
            }
            if (surface != VoxelMaterial.Air)
            {
                volumeCovered++;
                materials.Add(surface);
            }
            Require(volumeY <= world.Bounds.MaxYExclusive, "The coarse silhouette exceeds the world ceiling.");
            if (legacyY != 0 && surface != VoxelMaterial.Air)
                maxDelta = Math.Max(maxDelta, Math.Abs(legacyY - volumeY));
            if (generator == "alpine")
            {
                var legacy = (LegacySectionGenerator)world.SectionGenerator;
                ulong solid = legacy.SampleColumn(tile.Origin.X + x, tile.Origin.Z + z).Solid;
                int sourceY = solid == 0 ? 0 : BitOperations.Log2(solid) + 1;
                if (solid != 0) sourceCovered++;
                if (solid != 0 && surface != VoxelMaterial.Air) heightErrors.Add(Math.Abs(volumeY - sourceY));
                else if (solid != 0) volumeMissed++;
                else if (surface != VoxelMaterial.Air) volumeExtra++;
            }
        }
        Require(volumeCovered > 0 && (generator != "flat" || materials.SetEquals([DemoMaterials.Grass])),
            $"LOD 6 lost all {generator} terrain or changed the visible Flat material.");
        Console.WriteLine($"LOD 6 {generator} profile: legacy/volume {legacyCovered}/{volumeCovered} of 4096 rays, max Y delta {maxDelta}, volume top materials {string.Join(',', materials)}.");
        if (generator == "alpine")
        {
            Require(sourceCovered == 4096 && heightErrors.Count == 3280 && volumeMissed == 816 && volumeExtra == 0,
                "The full-resolution Alpine coverage fixture changed.");
            heightErrors.Sort();
            Console.WriteLine(FormattableString.Invariant(
                $"Alpine full-resolution profile: {sourceCovered} source hits, {volumeMissed} missed, {volumeExtra} extra. Matched absolute height error mean/p95/max {heightErrors.Average():F2}/{heightErrors[(int)Math.Ceiling(.95 * heightErrors.Count) - 1]}/{heightErrors[^1]} voxels."));
        }
    }

    private static void VerifySave(string generator)
    {
        string path = Path.Combine("obj", $"legacy-volume-{generator}-{Guid.NewGuid():N}.json");
        Cell low = new(-1, 15, 0), high = new(0, 16, 0), removed = new(-1, 0, 0);
        try
        {
            using (var legacy = DemoWorlds.Open(path, Seed, generator))
            {
                var column = ChunkCoord.FromCell(removed);
                legacy.Terrain.Load(column, legacy.Terrain.GenerateChunk(column));
                Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
                Require(legacy.Terrain.Set(removed, VoxelMaterial.Air, affected) > 0 && legacy.Flush(),
                    "The column path could not create the v1 fixture with an explicit air edit.");
            }
            using (var session = DemoWorlds.Open(path, 0))
            using (var near = new SectionStreamer(session.Terrain, null))
            {
                near.SetRadii(1, 1);
                Settle(near, new(0, 23, 0));
                Require(session.Terrain.TryGet(removed, out var air) && air == VoxelMaterial.Air,
                    "The sectored path did not load the explicit air edit from the v1 save.");
                Require(near.Edit(low, DemoMaterials.Marker) && near.Edit(high, DemoMaterials.Marker), "The boundary edits failed.");
                Settle(near, new(192, 23, -192));
                Require(!session.Terrain.TryGet(low, out _) && !session.Terrain.TryGet(high, out _),
                    "The edited sections did not unload.");
                Settle(near, new(0, 23, 0));
                Require(session.Terrain.Get(low) == DemoMaterials.Marker && session.Terrain.Get(high) == DemoMaterials.Marker &&
                    session.Flush(), "The path lost boundary edits on reload or save.");
            }
            using (var store = new WorldSaveStore(path))
                Require(store.Load() is WorldSave { SchemaVersion: 1 }, "The render path changed the v1 save format.");
            using var reopened = DemoWorlds.Open(path, 0);
            foreach (var (cell, expected) in new[] { (low, DemoMaterials.Marker), (high, DemoMaterials.Marker), (removed, VoxelMaterial.Air) })
            {
                var coord = SectionCoord.FromCell(cell);
                var brick = VolumeBrick.At(coord, 0);
                var restored = VolumeGrid.Generate(reopened.Terrain, brick, reopened.Terrain.SnapshotVolumeEdits(brick));
                Require(restored.MaterialAt(cell, 0) == expected, "The volumetric grid lost a v1 boundary edit.");
                if (!reopened.Terrain.IsLoaded(coord.Column))
                    reopened.Terrain.Load(coord.Column, reopened.Terrain.GenerateChunk(coord.Column));
                Require(reopened.Terrain.Get(cell) == expected, "The column path could not read the edited v1 save.");
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }

    private static void Settle(SectionStreamer streamer, Vector3 position)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            FramePhases phases = default;
            streamer.Tick(position, ref phases);
            if (streamer.IsSettled) return;
            Thread.Sleep(1);
        } while (watch.Elapsed < TimeSpan.FromSeconds(15));
        throw new TimeoutException("The legacy generator did not settle on the sectored path.");
    }

    private static void VerifyAlpineFeatures()
    {
        var world = new Terrain(new AlpineTerrain(Seed));
        // The same volumetric source carries both terrain and generator-owned vegetation through low coarse levels.
        bool leaves = false, roof = false, snow = false;
        for (int z = -4; z <= 4 && !(leaves && roof && snow); z += 2)
        for (int x = -4; x <= 4 && !(leaves && roof && snow); x += 2)
        for (int y = 0; y <= 2; y += 2)
        {
            var brick = VolumeBrick.At(new SectionCoord(x, y, z), 1);
            var grid = Build(world, brick);
            var mesh = VolumeSeams.Build(grid, [[], [], [], [], [], []]);
            foreach (var vertex in mesh)
            {
                uint material = vertex.Surface >> 3 & Vertex.SlotMask;
                leaves |= material == DemoMaterials.Leaves;
                snow |= material == DemoMaterials.Snow;
                roof |= Mesher.FaceNormal((int)(vertex.Surface & 7)).Y < 0 && vertex.Position.Y > 0 &&
                    material is DemoMaterials.Stone or DemoMaterials.Slate;
            }
        }
        Require(leaves && roof && snow, $"Alpine LOD 1 fixture coverage: leaves={leaves}, rock ceilings={roof}, snow={snow}.");
    }

    private static VolumeGrid Build(Terrain terrain, VolumeBrick brick) =>
        VolumeGrid.Generate(terrain, brick, new Dictionary<Cell, MaterialHandle>());

    private sealed class BandFixture : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 48);
        public Material Sample(Cell cell)
        {
            if (cell.Y is < 0 or >= 48) return VoxelMaterial.Air;
            bool xHalf = (cell.X & 63) < 32, zHalf = (cell.Z & 63) < 32;
            if (cell.Y < 32)
                return xHalf ? DemoMaterials.Stone : VoxelMaterial.Air;
            return zHalf ? DemoMaterials.Grass : VoxelMaterial.Air;
        }
    }

    private sealed class SignedBandFixture : ISectionGenerator
    {
        public WorldBounds Bounds => new(-47, 81);
        public Material Sample(Cell cell) =>
            ((cell.Y < 0 ? cell.X : cell.Z) & 63) < 32 ? DemoMaterials.Stone : VoxelMaterial.Air;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
