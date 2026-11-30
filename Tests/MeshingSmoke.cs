using Voxelith.World;
using Voxelith.Demo;
using System.Numerics;

namespace Voxelith.Tests;

internal static class MeshingSmoke
{
    private static readonly Cell[] Neighbors =
        [new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)];

    public static void Run()
    {
        const int size = Terrain.ChunkSize;
        int cells = size * size * LayeredTerrain.ReferenceHeight;
        var flat = new Material[cells];
        var isolated = new ChunkNeighborhood(new(-12, 3), flat, null, null, null, null, LayeredTerrain.ReferenceHeight);
        if (Mesher.Build(isolated).Length != 0)
            throw new InvalidOperationException("Air produced geometry.");

        Array.Fill(flat, DemoMaterials.Stone, 0, size * size);
        if (Mesher.Build(isolated).Length != 6 * 6)
            throw new InvalidOperationException("A flat slab did not reduce to six quads.");
        CheckCoverage(isolated);

        var adjacent = new Material[cells];
        Array.Copy(flat, adjacent, cells);
        var bordered = isolated with { East = adjacent };
        if (Mesher.Build(bordered).Length != 5 * 6)
            throw new InvalidOperationException("A face between two chunks was not culled.");
        CheckCoverage(bordered);

        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            int height = 1 + ((x * 7 + z * 3) % 11);
            for (int y = 1; y < height; y++)
            {
                if ((x + y + z) % 7 != 0)
                    flat[Terrain.Offset(x, y, z)] = (x + z) % 3 == 0 ? DemoMaterials.Grass : DemoMaterials.Soil;
            }
        }
        flat[Terrain.Offset(size - 1, LayeredTerrain.ReferenceHeight - 1, size - 1)] = DemoMaterials.Stone;
        CheckCoverage(bordered);
        CheckVoxelLod();
        CheckLodMaterials();
        DetailWindowSmoke.Run();
        Console.WriteLine("Meshing smoke test passed: cubic LOD grids, cave ceilings, surface-aware materials, edit determinism and cross-chunk coverage.");
    }

    private static void CheckVoxelLod()
    {
        var terrain = new Terrain(new FlatTerrain(1337), retainUnloadedEdits: true);
        var coord = new ChunkCoord(-1, 0);
        terrain.Load(coord, terrain.GenerateChunk(coord));
        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        for (int y = 4; y < 8; y++)
        for (int z = 0; z < 4; z++)
        for (int x = -4; x < 0; x++)
            terrain.Set(new Cell(x, y, z), VoxelMaterial.Air, affected);

        var cavity = LodTile.At(coord, 2);
        int localX = Terrain.ChunkSize - 1;
        var cells = LodMesher.Downsample(terrain, cavity, terrain.CopyLodEdits(cavity));
        if (cells.IsSolid(localX, 1, 0) || !cells.IsSolid(localX, 0, 0) || !cells.IsSolid(localX, 2, 0))
            throw new InvalidOperationException("Coarse voxel downsampling lost the cavity or its roof.");

        var cavityMesh = LodMesher.Build(terrain, cavity, terrain.CopyLodEdits(cavity));
        bool ceiling = false;
        bool floor = false;
        for (int i = 0; i < cavityMesh.Length; i += 6)
        {
            var a = cavityMesh[i];
            var c = cavityMesh[i + 2];
            if (a.Position.X > 62 || c.Position.X < 62 || a.Position.Z > 2 || c.Position.Z < 2)
                continue;
            ceiling |= (a.Surface & 7) == 3 && a.Position.Y == 8 && c.Position.Y == 8;
            floor |= (a.Surface & 7) == 2 && a.Position.Y == 4 && c.Position.Y == 4;
        }
        if (!ceiling || !floor)
            throw new InvalidOperationException("The coarse cube mesh omitted the ceiling or floor of the cavity.");

        for (int level = 0; level <= LodStreamer.RootLevel; level++)
        {
            var tile = LodTile.At(coord, level);
            var mesh = LodMesher.Build(terrain, tile, terrain.CopyLodEdits(tile));
            foreach (var vertex in mesh)
            {
                var p = vertex.Position;
                if (p.X % tile.CellSize != 0 || p.Z % tile.CellSize != 0 ||
                    (p.Y - tile.BottomY(terrain.WorldHeight)) % tile.CellSize != 0 || vertex.Surface >> Vertex.LodShift != tile.SamplingLevel)
                    throw new InvalidOperationException("LOD geometry fell off its cubic voxel grid.");
            }
        }

        var thresholdTile = new LodTile(2, 0, 0);
        if (!LodStreamer.ShouldSplit(thresholdTile, new(-4, 0), false) ||
            LodStreamer.ShouldSplit(thresholdTile, new(-5, 0), false) ||
            !LodStreamer.ShouldSplit(thresholdTile, new(-5, 0), true) ||
            LodStreamer.ShouldSplit(thresholdTile, new(-6, 0), true))
            throw new InvalidOperationException("LOD refinement did not honor its separate enter and exit distances.");
    }

    private static void CheckLodMaterials()
    {
        const Material surface = (Material)193;
        const Material wall = (Material)27;
        var flat = new Terrain(new FlatTerrain(1338));
        var largeTile = new LodTile(4, 0, 0);
        var grass = LodMesher.Downsample(flat, largeTile, []);
        if (!grass.IsSolid(0, 0, 0) || grass.IsSolid(0, 1, 0) ||
            grass.MaterialOnFace(0, 0, 0, 2) != DemoMaterials.Grass ||
            grass.MaterialOnFace(0, 0, 0, 3) != DemoMaterials.Stone)
            throw new InvalidOperationException("Buried stone won the grass surface vote.");

        var overlay = new List<VoxelEdit>();
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
            if (x % 4 != 2 || z % 4 != 2)
                overlay.Add(new VoxelEdit(Terrain.Offset(x, 20, z), surface));
        var covered = LodMesher.Downsample(flat, largeTile, [new ChunkEdits(0, 0, overlay.ToArray())]);
        if (!grass.Occupancy.AsSpan().SequenceEqual(covered.Occupancy) ||
            covered.MaterialOnFace(0, 0, 0, 2) != surface)
            throw new InvalidOperationException("A painted surface was missed between the procedural sample positions.");

        var terrain = new Terrain(new Cliff(), retainUnloadedEdits: true);
        var west = new ChunkCoord(-1, 0);
        var east = new ChunkCoord(0, 0);
        terrain.Load(west, terrain.GenerateChunk(west));
        terrain.Load(east, terrain.GenerateChunk(east));
        var tile = LodTile.At(west, 2);
        const int cellX = Terrain.ChunkSize - 1;
        var original = LodMesher.Downsample(terrain, tile, []);
        if (original.MaterialOnFace(cellX, 4, 0, 0) != DemoMaterials.Soil ||
            original.MaterialOnFace(cellX, 4, 0, 2) != DemoMaterials.Grass)
            throw new InvalidOperationException("The top and exposed cliff wall did not keep separate materials.");

        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        for (int z = 0; z < 4; z++)
        for (int x = -4; x < 0; x++)
            terrain.Set(new Cell(x, 20, z), surface, affected);
        for (int z = 0; z < 3; z++)
        for (int y = 16; y < 20; y++)
            terrain.Set(new Cell(-1, y, z), wall, affected);

        var decorated = LodMesher.Downsample(terrain, tile, terrain.CopyLodEdits(tile));
        if (!original.Occupancy.AsSpan().SequenceEqual(decorated.Occupancy) ||
            decorated.MaterialOnFace(cellX, 4, 0, 0) != wall ||
            decorated.MaterialOnFace(cellX, 4, 0, 2) != surface)
            throw new InvalidOperationException("Arbitrary material IDs changed occupancy or lost a surface vote.");
        CheckCoverage(decorated);

        for (int z = 0; z < 3; z++)
        for (int y = 16; y < 20; y++)
            terrain.Set(new Cell(0, y, z), DemoMaterials.Stone, affected);

        var edits = terrain.CopyLodEdits(tile);
        var obstructed = LodMesher.Downsample(terrain, tile, edits);
        if (!decorated.Occupancy.AsSpan().SequenceEqual(obstructed.Occupancy) ||
            obstructed.MaterialOnFace(cellX, 4, 0, 0) != DemoMaterials.Soil)
            throw new InvalidOperationException("An edit across the tile border did not cover the neighboring wall.");
        var reversed = edits.Reverse().Select(chunk => chunk with { Voxels = chunk.Voxels.Reverse().ToArray() }).ToArray();
        if (!LodMesher.Build(terrain, tile, edits).AsSpan().SequenceEqual(LodMesher.Build(terrain, tile, reversed)))
            throw new InvalidOperationException("LOD face materials depend on edit order.");
    }

    private sealed class Cliff : LayeredTerrain
    {
        public override int HeightAt(int x, int z) => x < 0 ? 20 : 0;
    }

    public static void CheckCoverage<T>(T chunk) where T : struct, IMeshingVolume =>
        CheckCoverage(chunk, Mesher.Build(chunk));

    public static void CheckCoverage<T>(T chunk, Vertex[] mesh, int baseY = 0) where T : struct, IMeshingVolume
    {
        var expected = new HashSet<(Cell Cell, uint Surface)>();
        for (int y = 0; y < chunk.Layers; y++)
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            if (!chunk.IsSolid(x, y, z))
                continue;
            for (uint direction = 0; direction < Neighbors.Length; direction++)
            {
                var adjacent = new Cell(x, y, z) + Neighbors[direction];
                if (!chunk.IsSolid(adjacent.X, adjacent.Y, adjacent.Z))
                    expected.Add((new Cell(x, baseY + y, z), direction | ((uint)chunk.MaterialOnFace(x, y, z, (int)direction) << 3)));
            }
        }

        if (mesh.Length % 6 != 0)
            throw new InvalidOperationException("Mesh contains an incomplete quad.");
        for (int offset = 0; offset < mesh.Length; offset += 6)
        {
            var quad = mesh.AsSpan(offset, 6);
            uint surface = quad[0].Surface;
            var normal = Neighbors[surface & 7].Position;
            Vector3 min = quad[0].Position, max = min;
            foreach (var vertex in quad)
            {
                if (vertex.Surface != surface)
                    throw new InvalidOperationException("A merged quad crosses a material or direction boundary.");
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }
            var extent = max - min;
            if (Vector3.Dot(extent, Vector3.Abs(normal)) != 0)
                throw new InvalidOperationException("A merged quad spans multiple face planes.");

            var start = min - normal * .5f;
            int firstX = (int)MathF.Floor(start.X);
            int firstY = (int)MathF.Floor(start.Y);
            int firstZ = (int)MathF.Floor(start.Z);
            int sizeX = normal.X == 0 ? (int)extent.X : 1;
            int sizeY = normal.Y == 0 ? (int)extent.Y : 1;
            int sizeZ = normal.Z == 0 ? (int)extent.Z : 1;
            float area = sizeX * sizeY * sizeZ;
            if (area == 0 || SignedDoubleArea(quad[..3], normal) != area || SignedDoubleArea(quad[3..], normal) != area ||
                quad[0].Position != quad[3].Position || quad[2].Position != quad[4].Position)
                throw new InvalidOperationException("A merged quad has incorrect geometry or winding.");
            for (int z = firstZ; z < firstZ + sizeZ; z++)
            for (int y = firstY; y < firstY + sizeY; y++)
            for (int x = firstX; x < firstX + sizeX; x++)
                if (!expected.Remove((new Cell(x, y, z), surface)))
                    throw new InvalidOperationException("Meshing added an overlapping or occluded face.");
        }

        if (expected.Count != 0)
            throw new InvalidOperationException("Meshing dropped exposed voxel faces.");
    }

    private static float SignedDoubleArea(ReadOnlySpan<Vertex> triangle, Vector3 normal) =>
        Vector3.Dot(Vector3.Cross(triangle[1].Position - triangle[0].Position,
            triangle[2].Position - triangle[0].Position), normal);
}

