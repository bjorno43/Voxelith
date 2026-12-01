using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class AlpineSmoke
{
    public static int Run()
    {
        var definition = new WorldDefinition(1337, DemoWorlds.Alpine, 1);
        var terrain = new Terrain(DemoWorlds.Generators.Create(definition), retainUnloadedEdits: true);
        var repeated = new Terrain(DemoWorlds.Generators.Create(definition));
        var materials = new HashSet<Material>();
        int min = terrain.WorldHeight, max = 0, tunnels = 0, roofEdges = 0, barkArms = 0;
        var coords = new List<ChunkCoord>();
        for (int z = -4; z <= 4; z++)
        for (int x = -5; x <= 5; x++)
            coords.Add(new ChunkCoord(x, z));
        foreach (var coord in coords)
            terrain.Load(coord, terrain.GenerateChunk(coord));
        coords.Reverse();
        foreach (var coord in coords)
            repeated.Load(coord, repeated.GenerateChunk(coord));
        foreach (var coord in coords)
        {
            var chunk = DenseChunkReference.Read(terrain, coord);
            if (!chunk.Center.AsSpan().SequenceEqual(DenseChunkReference.Read(repeated, coord).Center))
                throw new InvalidOperationException($"Alpine generation depends on load order at {coord}.");
            var origin = coord.Origin;
            for (int z = 0; z < Terrain.ChunkSize; z++)
            for (int x = 0; x < Terrain.ChunkSize; x++)
            {
                int top = 0;
                for (int y = 1; y < terrain.WorldHeight; y++)
                {
                    Material id = chunk.Get(x, y, z);
                    materials.Add(id);
                    if (!DemoMaterials.Registry.Contains(id))
                        throw new InvalidOperationException($"Unregistered alpine material {id}.");
                    if (Rock(id))
                        top = y;
                    if (!Rock(id) || chunk.Get(x, y - 1, z) != VoxelMaterial.Air)
                        continue;
                    if (x == 0 && terrain.IsLoaded(coord.Offset(-1, 0)) && chunk.Get(-1, y - 1, z) == VoxelMaterial.Air &&
                        chunk.Get(-1, y, z) != VoxelMaterial.Air && y < 34)
                        tunnels++;
                    if (y >= 35 && x > 0 && x < 15 &&
                        (chunk.Get(x + 1, y - 1, z) == VoxelMaterial.Air || chunk.Get(x - 1, y - 1, z) == VoxelMaterial.Air))
                        roofEdges++;
                }
                min = Math.Min(min, top);
                max = Math.Max(max, top);
                for (int y = top + 2; y < terrain.WorldHeight - 1; y++)
                    if (chunk.Get(x, y, z) == DemoMaterials.Bark && chunk.Get(x, y - 1, z) != DemoMaterials.Bark &&
                        (chunk.Get(x - 1, y, z) == DemoMaterials.Bark || chunk.Get(x + 1, y, z) == DemoMaterials.Bark ||
                         chunk.Get(x, y, z - 1) == DemoMaterials.Bark || chunk.Get(x, y, z + 1) == DemoMaterials.Bark))
                        barkArms++;
            }
        }

        if (max - min < 40 || tunnels == 0 || roofEdges == 0 || barkArms == 0 ||
            !materials.IsSupersetOf(new Material[] { DemoMaterials.Grass, DemoMaterials.Soil, DemoMaterials.Stone,
                DemoMaterials.Slate, DemoMaterials.Snow, DemoMaterials.Bark, DemoMaterials.Leaves }))
            throw new InvalidOperationException($"Alpine fixture lacks relief or features: {min}..{max}, tunnels {tunnels}, shelves {roofEdges}, branches {barkArms}.");

        MeshingSmoke.CheckCoverage(DenseChunkReference.Read(terrain, new(-1, 0)), terrain.BuildMesh(new(-1, 0)));
        MeshingSmoke.CheckCoverage(DenseChunkReference.Read(terrain, new(0, 0)), terrain.BuildMesh(new(0, 0)));
        int tunnelLevels = 0, leafLevels = 0;
        for (int level = 1; level <= 2; level++)
        {
            bool coarseTunnel = false, coarseLeaves = false;
            for (int z = -2; z <= 2; z++)
            for (int x = -2; x <= 2; x++)
            {
                var tile = new LodTile(level, x, z);
                var lod = LodMesher.Downsample(terrain, tile, []);
                coarseLeaves |= lod.Materials.Contains(DemoMaterials.Leaves);
                for (int cz = 0; cz < tile.WidthInCells; cz++)
                for (int cx = 0; cx < tile.WidthInCells; cx++)
                for (int y = 1; y * tile.CellSize < 32; y++)
                    coarseTunnel |= lod.IsSolid(cx, y + 1, cz) && !lod.IsSolid(cx, y, cz) && lod.IsSolid(cx, y - 1, cz);
                if (x is -1 or 0 && z == 0)
                {
                    MeshingSmoke.CheckCoverage(lod);
                    if (!LodMesher.Build(terrain, tile, []).AsSpan().SequenceEqual(LodMesher.Build(repeated, tile, [])))
                        throw new InvalidOperationException($"The LOD mesh is not deterministic at {tile}.");
                }
            }
            if (coarseTunnel) tunnelLevels |= 1 << level;
            if (coarseLeaves) leafLevels |= 1 << level;
        }
        if ((tunnelLevels & 2) == 0 || (leafLevels & 2) == 0)
            throw new InvalidOperationException("Alpine LOD 1 lost all sampled tunnels or foliage.");

        CheckStoredEdit(terrain);
        CheckLodBoundaryEdit(terrain);
        Console.WriteLine($"Alpine smoke passed: rock heights {min}..{max}, {tunnels} tunnel roof samples across seams, " +
            $"{roofEdges} overhang samples, {barkArms} branch samples; tunnel LOD mask {tunnelLevels}, leaf LOD mask {leafLevels}; " +
            "deterministic detail and LOD meshes, save round-trip.");
        return 0;
    }

    private static bool Rock(Material material) => material is DemoMaterials.Stone or DemoMaterials.Slate or DemoMaterials.Snow;

    private static void CheckLodBoundaryEdit(Terrain terrain)
    {
        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        for (int y = 62; y < 64; y++)
        for (int z = 0; z < 2; z++)
        for (int x = -2; x < 2; x++)
            terrain.Set(new Cell(x, y, z), DemoMaterials.Bark, affected);

        foreach (int x in new[] { -1, 0 })
        {
            var tile = new LodTile(0, x, 0);
            var lod = LodMesher.Downsample(terrain, tile, terrain.CopyLodEdits(tile));
            int localX = x < 0 ? tile.WidthInCells - 1 : 0;
            if (!lod.IsSolid(localX, 31, 0) || lod.MaterialOnFace(localX, 31, 0, 2) != DemoMaterials.Bark)
                throw new InvalidOperationException("The edited coarse face was lost on a tile boundary.");
            MeshingSmoke.CheckCoverage(lod);
        }
    }

    private static void CheckStoredEdit(Terrain terrain)
    {
        var path = Path.Combine("obj", $"alpine-smoke-{Guid.NewGuid():N}", "world.json");
        var cell = new Cell(-1, 63, 0);
        var coord = ChunkCoord.FromCell(cell);
        var tile = LodTile.At(coord, 0);
        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        uint original = terrain.Get(cell);
        using (var world = DemoWorlds.Open(path, 1337, DemoWorlds.Alpine))
        {
            world.Terrain.Load(coord, world.Terrain.GenerateChunk(coord));
            if (world.Terrain.Set(cell, DemoMaterials.Bark, affected) == 0 || !world.Flush())
                throw new InvalidOperationException("Could not save an alpine edit at the maximum world Y.");
        }
        using var loaded = DemoWorlds.Open(path, 0);
        loaded.Terrain.Load(coord, loaded.Terrain.GenerateChunk(coord));
        using var source = new LodSource(loaded.Terrain, tile, loaded.Terrain.CopyLodEdits(tile));
        var sampled = source.ColumnAt(cell.X, cell.Z);
        if (loaded.Terrain.Get(cell) != DemoMaterials.Bark || sampled.MaterialAt(cell.Y) != DemoMaterials.Bark ||
            (sampled.Solid & (1UL << cell.Y)) == 0 || loaded.Terrain.Set(cell, original, affected) == 0 ||
            loaded.Terrain.CopyEdits().Length != 0)
            throw new InvalidOperationException("An alpine edit did not survive loading, LOD sampling or restoration.");
    }
}
