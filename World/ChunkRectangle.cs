namespace Voxelith.World;

internal readonly record struct ChunkRectangle(int MinX, int MinZ, int MaxX, int MaxZ)
{
    public static ChunkRectangle Around(ChunkCoord center, int radius) =>
        new(center.X - radius, center.Z - radius, center.X + radius, center.Z + radius);

    public ChunkRectangle Tiles(int shift) => new(MinX >> shift, MinZ >> shift, MaxX >> shift, MaxZ >> shift);

    public void Visit(Action<int, int> visit)
    {
        if (MinX > MaxX || MinZ > MaxZ)
            return;
        for (int z = MinZ; z <= MaxZ; z++)
        for (int x = MinX; x <= MaxX; x++)
            visit(x, z);
    }

    public void VisitOutside(ChunkRectangle other, Action<int, int> visit)
    {
        int left = Math.Max(MinX, other.MinX), right = Math.Min(MaxX, other.MaxX);
        int top = Math.Max(MinZ, other.MinZ), bottom = Math.Min(MaxZ, other.MaxZ);
        if (left > right || top > bottom)
        {
            Visit(visit);
            return;
        }

        new ChunkRectangle(MinX, MinZ, MaxX, top - 1).Visit(visit);
        new ChunkRectangle(MinX, bottom + 1, MaxX, MaxZ).Visit(visit);
        new ChunkRectangle(MinX, top, left - 1, bottom).Visit(visit);
        new ChunkRectangle(right + 1, top, MaxX, bottom).Visit(visit);
    }

    public static bool IsLocalMove(ChunkCoord old, ChunkCoord current) =>
        Math.Abs((long)old.X - current.X) <= 2 && Math.Abs((long)old.Z - current.Z) <= 2;
}
