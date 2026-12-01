using Voxelith.World;

namespace Voxelith.Tests;

internal static class DenseChunkReference
{
    public static Material[] Generate(ITerrainGenerator generator, ChunkCoord coord)
    {
        // Reference layout predates the section adapter and uses absolute column heights.
        var data = new Material[Terrain.ChunkSize * Terrain.ChunkSize * generator.Height];
        var origin = coord.Origin;
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            var column = generator.SampleColumn(origin.X + x, origin.Z + z);
            for (int y = 0; y < generator.Height; y++)
                if ((column.Solid & (1UL << y)) != 0)
                    data[Terrain.Offset(x, y, z)] = column.At(y);
        }
        return data;
    }

    public static ChunkNeighborhood Read(Terrain terrain, ChunkCoord coord)
    {
        Material[]? ReadColumn(ChunkCoord column)
        {
            if (!terrain.IsLoaded(column))
                return null;
            var dense = new Material[Terrain.ChunkSize * Terrain.ChunkSize * terrain.WorldHeight];
            var origin = column.Origin;
            for (int y = 0; y < terrain.WorldHeight; y++)
            for (int z = 0; z < Terrain.ChunkSize; z++)
            for (int x = 0; x < Terrain.ChunkSize; x++)
                dense[Terrain.Offset(x, y, z)] = checked((byte)terrain.Get(origin + new Cell(x, terrain.Bounds.MinY + y, z)));
            return dense;
        }

        return new(coord, ReadColumn(coord)!, ReadColumn(coord.Offset(-1, 0)), ReadColumn(coord.Offset(1, 0)),
            ReadColumn(coord.Offset(0, -1)), ReadColumn(coord.Offset(0, 1)), terrain.WorldHeight);
    }
}

internal readonly record struct ChunkNeighborhood(
    ChunkCoord Coord, Material[] Center, Material[]? West, Material[]? East, Material[]? North, Material[]? South, int Height) : IMeshingVolume
{
    public int Layers => Height;
    public bool IsSolid(int x, int y, int z) => Get(x, y, z) != VoxelMaterial.Air;
    public MaterialHandle MaterialOnFace(int x, int y, int z, int direction) => Get(x, y, z);
    public Material Get(int x, int y, int z)
    {
        if ((uint)y >= Height)
            return VoxelMaterial.Air;
        var data = x < 0 ? West : x >= Terrain.ChunkSize ? East :
            z < 0 ? North : z >= Terrain.ChunkSize ? South : Center;
        return data == null ? VoxelMaterial.Air : data[Terrain.Offset(x, y, z)];
    }
}

