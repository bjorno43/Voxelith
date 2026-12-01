using Voxelith.Graphics;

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
    private readonly HashSet<VolumeBrick> branches = [];
    private readonly IReadOnlySet<VolumeBrick>? publishedLeaves;
    private readonly IReadOnlyDictionary<VolumeBrick, int>? publishedBranches;
    private readonly int rootLevel;
    private readonly bool balanced;
    private readonly WorldBounds bounds;
    public IReadOnlySet<VolumeBrick> Leaves => publishedLeaves ?? leaves;
    private bool HasBranch(VolumeBrick brick) => publishedBranches?.ContainsKey(brick) ?? branches.Contains(brick);
    private bool HasLeaf(VolumeBrick brick) => publishedLeaves?.Contains(brick) ?? leaves.Contains(brick);
    public int BalanceAddedBricks { get; }

    public VolumeCut(SectionCoord focus, SectionBox detail, WorldBounds bounds, bool coarse,
        VolumeLodSettings? settings = null) : this(focus, detail, bounds, coarse, settings, ref disabledMetrics)
    {
    }

    // The uninstrumented callers use a separate thread-local counter sink.
    [ThreadStatic] private static VolumePlanMetrics disabledMetrics;

    public VolumeCut(SectionCoord focus, SectionBox detail, WorldBounds bounds, bool coarse,
        VolumeLodSettings? settings, ref VolumePlanMetrics metrics)
    {
        var phase = metrics.Start();
        this.bounds = bounds;
        balanced = settings.HasValue;
        int level = rootLevel = balanced ? VolumeLodSettings.ExtendedRootLevel : VolumeBrick.RootLevel;
        int horizontal = settings is { } config ? SectionsForDistance(config.HorizontalDistance) : 8;
        int vertical = settings is { } configuration ? SectionsForDistance(configuration.VerticalDistance) : 8;
        int minY = Math.Max(bounds.FirstSectionY >> level, Math.Min(focus.Y - vertical, detail.MinY) >> level);
        int maxY = Math.Min(bounds.LastSectionY >> level, Math.Max(focus.Y + vertical, detail.MaxY) >> level);
        int minX = Math.Min(focus.X - horizontal, detail.Columns.MinX) >> level;
        int maxX = Math.Max(focus.X + horizontal, detail.Columns.MaxX) >> level;
        int minZ = Math.Min(focus.Z - horizontal, detail.Columns.MinZ) >> level;
        int maxZ = Math.Max(focus.Z + horizontal, detail.Columns.MaxZ) >> level;
        if (metrics.Enabled)
            metrics.Roots += Math.Max(0, maxY - minY + 1) * (maxZ - minZ + 1) * (maxX - minX + 1);
        metrics.Candidates.End(phase);
        phase = metrics.Start();
        for (int y = minY; y <= maxY; y++)
        for (int z = minZ; z <= maxZ; z++)
        for (int x = minX; x <= maxX; x++)
            Visit(new(new(level, x, z), y), detail, bounds, coarse);
        int unbalancedCount = leaves.Count;
        metrics.Refinement.End(phase);
        phase = metrics.Start();
        if (balanced)
            Balance(bounds, ref metrics);
        BalanceAddedBricks = leaves.Count - unbalancedCount;
        metrics.Balance.End(phase);
        if (metrics.Enabled)
        {
            metrics.InitialLeaves += unbalancedCount;
            metrics.FinalLeaves += leaves.Count;
        }
    }

    public VolumeCut(IEnumerable<VolumeBrick> selection, WorldBounds bounds, bool balanced)
    {
        this.bounds = bounds;
        this.balanced = balanced;
        rootLevel = balanced ? VolumeLodSettings.ExtendedRootLevel : VolumeBrick.RootLevel;
        leaves.UnionWith(selection);
        foreach (var brick in leaves)
            for (int level = brick.Level + 1; level <= rootLevel; level++)
                if (!branches.Add(VolumeBrick.At(brick.First, level)))
                    break;
    }

    public VolumeCut(IReadOnlySet<VolumeBrick> selection, IReadOnlyDictionary<VolumeBrick, int> subdivision, WorldBounds bounds)
    {
        this.bounds = bounds;
        balanced = true;
        rootLevel = VolumeLodSettings.ExtendedRootLevel;
        publishedLeaves = selection;
        publishedBranches = subdivision;
    }

    private static int SectionsForDistance(int distance) =>
        (distance + Terrain.ChunkSize - 1) / Terrain.ChunkSize + 1;

    private void Visit(VolumeBrick brick, SectionBox detail, WorldBounds bounds, bool coarse)
    {
        var origin = brick.Origin;
        long end = (long)origin.Y + brick.Size;
        if (origin.Y >= bounds.MaxYExclusive || end <= bounds.MinY)
            return;

        bool clipped = origin.Y < bounds.MinY || end > bounds.MaxYExclusive;
        int margin = brick.Level == 1 ? 0 : brick.Span / 2;
        if (brick.Level > 0 && ((!balanced && clipped) || (!coarse && detail.Intersects(brick, margin))))
        {
            if (balanced)
                branches.Add(brick);
            for (int vertical = 0; vertical < 2; vertical++)
            for (int horizontal = 0; horizontal < 4; horizontal++)
                Visit(brick.Child(horizontal, vertical), detail, bounds, coarse);
        }
        else
        {
            if (leaves.Count >= MaxBricks)
                throw new InvalidOperationException("The volumetric cut exceeded its brick budget.");
            leaves.Add(brick);
        }
    }

    private void Balance(WorldBounds bounds, ref VolumePlanMetrics metrics)
    {
        var face = new List<VolumeBrick>(4);
        var split = new HashSet<VolumeBrick>();
        while (true)
        {
            if (metrics.Enabled) metrics.BalancePasses++;
            foreach (var brick in leaves)
            {
                if (brick.Level >= rootLevel - 1)
                    continue;
                if (metrics.Enabled) metrics.BalanceFaceQueries += Mesher.DirectionCount;
                for (int side = 0; side < Mesher.DirectionCount; side++)
                {
                    FindFaceNeighbors(brick, side, face);
                    foreach (var neighbor in face)
                        if (neighbor.Level > brick.Level + 1)
                            split.Add(neighbor);
                    face.Clear();
                }
            }
            if (split.Count == 0)
                return;
            foreach (var brick in split)
            {
                leaves.Remove(brick);
                branches.Add(brick);
                for (int vertical = 0; vertical < 2; vertical++)
                for (int horizontal = 0; horizontal < 4; horizontal++)
                    Visit(brick.Child(horizontal, vertical), default, bounds, coarse: true);
            }
            split.Clear();
        }
    }

    public VolumeBrick? At(SectionCoord section)
    {
        if (section.Y < bounds.FirstSectionY || section.Y > bounds.LastSectionY)
            return null;
        for (int level = 0; level <= rootLevel; level++)
        {
            var brick = VolumeBrick.At(section, level);
            if (HasLeaf(brick))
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
            if (balanced)
            {
                FindFaceNeighbors(brick, side, neighbors);
                sides[side] = neighbors.ToArray();
                continue;
            }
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

    private void FindFaceNeighbors(VolumeBrick brick, int side, List<VolumeBrick> result)
    {
        var adjacent = brick.First.Offset(VolumeSeams.Outside(side, brick.Span, 0, 0));
        var match = VolumeBrick.At(adjacent, brick.Level);
        if (HasBranch(match))
        {
            WalkFace(match, side ^ 1, result);
            return;
        }
        for (int level = brick.Level; level <= rootLevel; level++)
        {
            var candidate = VolumeBrick.At(adjacent, level);
            if (HasLeaf(candidate))
            {
                result.Add(candidate);
                return;
            }
            if (HasBranch(candidate))
                return;
        }
    }

    private void WalkFace(VolumeBrick brick, int side, List<VolumeBrick> result)
    {
        if (HasLeaf(brick))
        {
            result.Add(brick);
            return;
        }
        if (!HasBranch(brick))
            return;
        int half = brick.Span / 2;
        int normal = (side & 1) == 0 ? 1 : 0;
        for (int v = 0; v < 2; v++)
        for (int u = 0; u < 2; u++)
        {
            var offset = VolumeSeams.Point(side, normal, u, v);
            WalkFace(VolumeBrick.At(brick.First.Offset(new(offset.X * half, offset.Y * half, offset.Z * half)),
                brick.Level - 1), side, result);
        }
    }
}
