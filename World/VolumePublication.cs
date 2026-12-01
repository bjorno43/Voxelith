namespace Voxelith.World;

internal sealed class VolumePublication(VolumeBrick[] before, VolumeBrick[] after)
{
    public VolumeBrick[] Before { get; } = before;
    public VolumeBrick[] After { get; } = after;
    public int Remaining = after.Length;
    public bool Committed;

    public static VolumePublication[] Plan(VolumeCut? current, VolumeCut target,
        IEnumerable<VolumeBrick> changedGrids, SectionCoord focus)
    {
        var old = current?.Leaves;
        var next = target.Leaves;
        var removed = old?.Where(brick => !next.Contains(brick)).ToHashSet() ?? [];
        var added = next.Where(brick => old?.Contains(brick) != true).ToHashSet();
        var parents = new Dictionary<VolumeBrick, VolumeBrick>();

        VolumeBrick Root(VolumeBrick brick)
        {
            if (!parents.TryGetValue(brick, out var parent))
            {
                parents.Add(brick, brick);
                return brick;
            }
            while (parent != brick)
            {
                var grandparent = parents[parent];
                parents[brick] = grandparent;
                brick = parent;
                parent = grandparent;
            }
            return brick;
        }

        void Link(VolumeBrick a, VolumeBrick b)
        {
            var left = Root(a);
            var right = Root(b);
            if (left != right)
                parents[right] = left;
        }

        void IncludeFaces(VolumeBrick brick, VolumeCut cut)
        {
            Root(brick);
            foreach (var face in cut.Neighbors(brick))
                foreach (var neighbor in face)
                    Link(brick, neighbor);
        }

        // A disappearing leaf and its replacement must switch together. Every changed
        // face links both owners, including retained leaves whose seam must be rebuilt.
        foreach (var brick in removed)
            IncludeFaces(brick, current!);
        foreach (var brick in added)
            IncludeFaces(brick, target);
        foreach (var brick in changedGrids)
            IncludeFaces(brick, target);

        const int maxLevel = VolumeLodSettings.ExtendedRootLevel;
        foreach (var brick in added)
            for (int level = brick.Level + 1; level <= maxLevel; level++)
                if (removed.Contains(VolumeBrick.At(brick.First, level)))
                    Link(brick, VolumeBrick.At(brick.First, level));
        foreach (var brick in removed)
            for (int level = brick.Level + 1; level <= maxLevel; level++)
                if (added.Contains(VolumeBrick.At(brick.First, level)))
                    Link(brick, VolumeBrick.At(brick.First, level));

        var components = parents.Keys.ToArray().GroupBy(Root).Select(component => component.OrderBy(
            brick => Priority(brick, focus)).ToArray()).OrderBy(component => Priority(component[0], focus));
        return components.Select(component => new VolumePublication(
            component.Where(brick => old?.Contains(brick) == true).ToArray(),
            component.Where(next.Contains).ToArray())).ToArray();
    }

    public static (long Distance, int Level, int Y, int Z, int X) Priority(VolumeBrick brick, SectionCoord focus)
    {
        var first = brick.First;
        long x = (long)first.X + brick.Span / 2 - focus.X;
        long y = (long)first.Y + brick.Span / 2 - focus.Y;
        long z = (long)first.Z + brick.Span / 2 - focus.Z;
        return (x * x + y * y + z * z, brick.Level, first.Y, first.Z, first.X);
    }
}
