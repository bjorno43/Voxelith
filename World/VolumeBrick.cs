namespace Voxelith.World;

internal readonly record struct VolumeBrick(LodTile Tile, int BrickY)
{
    public const int RootLevel = 3;
    public int Level => Tile.Level;
    public int Step => 1 << Level;
    public int Span => Tile.ChunkSpan;
    public int Size => Span * Terrain.ChunkSize;
    public SectionCoord First => new(Tile.OriginChunk.X, BrickY << Level, Tile.OriginChunk.Z);
    public Cell Origin => First.Origin;

    public static VolumeBrick At(SectionCoord section, int level) =>
        new(LodTile.At(section.Column, level), section.Y >> level);

    public VolumeBrick Child(int horizontal, int vertical) => new(Tile.Child(horizontal), (BrickY << 1) + vertical);
}

internal readonly record struct VolumeMesh(VolumeBrick Brick, long Id);

internal readonly record struct SectionBox(ChunkRectangle Columns, int MinY, int MaxY)
{
    public bool Contains(SectionCoord section) => section.Y >= MinY && section.Y <= MaxY &&
        section.X >= Columns.MinX && section.X <= Columns.MaxX && section.Z >= Columns.MinZ && section.Z <= Columns.MaxZ;

    public bool Intersects(VolumeBrick brick, int margin)
    {
        var first = brick.First;
        int last = brick.Span - 1;
        return MinY <= MaxY && first.X <= Columns.MaxX + margin && first.X + last >= Columns.MinX - margin &&
            first.Y <= MaxY + margin && first.Y + last >= MinY - margin &&
            first.Z <= Columns.MaxZ + margin && first.Z + last >= Columns.MinZ - margin;
    }
}

internal sealed class VolumeCut
{
    public const int MaxBricks = 32_768;
    private readonly HashSet<VolumeBrick> leaves = [];
    public IReadOnlySet<VolumeBrick> Leaves => leaves;

    public VolumeCut(SectionCoord focus, SectionBox detail, WorldBounds bounds, bool coarse)
    {
        int level = VolumeBrick.RootLevel;
        int minY = Math.Max(bounds.FirstSectionY >> level, Math.Min(focus.Y - 8, detail.MinY) >> level);
        int maxY = Math.Min(bounds.LastSectionY >> level, Math.Max(focus.Y + 8, detail.MaxY) >> level);
        int minX = Math.Min(focus.X - 8, detail.Columns.MinX) >> level;
        int maxX = Math.Max(focus.X + 8, detail.Columns.MaxX) >> level;
        int minZ = Math.Min(focus.Z - 8, detail.Columns.MinZ) >> level;
        int maxZ = Math.Max(focus.Z + 8, detail.Columns.MaxZ) >> level;
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        for (int x = minX; x <= maxX; x++)
            Visit(new(new(level, x, z), y), detail, bounds, coarse);
        if (leaves.Count > MaxBricks)
            throw new InvalidOperationException("The volumetric cut exceeded its brick budget.");
    }

    private void Visit(VolumeBrick brick, SectionBox detail, WorldBounds bounds, bool coarse)
    {
        var origin = brick.Origin;
        long end = (long)origin.Y + brick.Size;
        if (origin.Y >= bounds.MaxYExclusive || end <= bounds.MinY)
            return;

        bool clipped = origin.Y < bounds.MinY || end > bounds.MaxYExclusive;
        int margin = brick.Level == 1 ? 0 : brick.Span / 2;
        if (brick.Level > 0 && (clipped || (!coarse && detail.Intersects(brick, margin))))
        {
            for (int vertical = 0; vertical < 2; vertical++)
            for (int horizontal = 0; horizontal < 4; horizontal++)
                Visit(brick.Child(horizontal, vertical), detail, bounds, coarse);
        }
        else
            leaves.Add(brick);
    }

    public VolumeBrick? At(SectionCoord section)
    {
        for (int level = 0; level <= VolumeBrick.RootLevel; level++)
        {
            var brick = VolumeBrick.At(section, level);
            if (leaves.Contains(brick))
                return brick;
        }
        return null;
    }

    public VolumeBrick[][] Neighbors(VolumeBrick brick)
    {
        var sides = new VolumeBrick[Mesher.DirectionCount][];
        var first = brick.First;
        for (int side = 0; side < sides.Length; side++)
        {
            var neighbors = new List<VolumeBrick>();
            for (int v = 0; v < brick.Span; v++)
            for (int u = 0; u < brick.Span; u++)
            {
                var cell = VolumeSeams.Outside(side, brick.Span, u, v);
                if (At(first.Offset(cell)) is VolumeBrick other && !neighbors.Contains(other))
                    neighbors.Add(other);
            }
            sides[side] = neighbors.ToArray();
        }
        return sides;
    }
}
