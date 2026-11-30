namespace Voxelith.World;

internal readonly record struct LodDrawList(HashSet<ChunkCoord> Chunks, List<LodTile> Tiles)
{
    public HashSet<SectionCoord>? Sections { get; init; }
    public IReadOnlyList<VolumeMesh>? Volumes { get; init; }
}

internal readonly record struct LodTile(int Level, int X, int Z)
{
    public int ChunkSpan => 1 << Level;
    // A one-chunk tile fills an unaligned detail edge without reverting to full voxels.
    public int SamplingLevel => Math.Max(1, Level);
    public int CellSize => 1 << SamplingLevel;
    public int WidthInCells => ChunkSpan * Terrain.ChunkSize / CellSize;
    public ChunkCoord OriginChunk => new(X << Level, Z << Level);
    public Cell Origin => OriginChunk.Origin;
    public int BottomY(int height) => CellSize > height ? -CellSize / 2 : 0;
    public int TopY(int height)
    {
        int bottom = BottomY(height);
        return bottom + (height - bottom + CellSize - 1) / CellSize * CellSize;
    }

    public static LodTile At(ChunkCoord coord, int level) => new(level, coord.X >> level, coord.Z >> level);
    public bool Contains(ChunkCoord coord) => At(coord, Level) == this;
    public LodTile Child(int index) => new(Level - 1, (X << 1) + (index & 1), (Z << 1) + (index >> 1));

    public int DistanceInChunks(ChunkCoord coord)
    {
        var origin = OriginChunk;
        return Math.Max(Math.Max(origin.X - coord.X, coord.X - (origin.X + ChunkSpan - 1)),
            Math.Max(0, Math.Max(origin.Z - coord.Z, coord.Z - (origin.Z + ChunkSpan - 1))));
    }
}
