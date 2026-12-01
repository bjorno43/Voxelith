using Voxelith.Graphics;

namespace Voxelith.World;

internal sealed class VolumePublication(VolumeBrick[] before, VolumeBrick[] after)
{
    public VolumeBrick[] Before { get; } = before;
    public VolumeBrick[] After { get; } = after;
    public int Remaining = after.Length;
    public bool Committed;
    public long BlockedTopology = -1;
    public long CheckedFrame = -1;

    public static VolumePublication[] Plan(VolumeCut? current, VolumeCut target,
        IEnumerable<VolumeBrick> changedGrids, SectionCoord focus)
    {
        VolumePlanMetrics metrics = default;
        return Plan(current, target, changedGrids, focus, ref metrics);
    }

    public static VolumePublication[] Plan(VolumeCut? current, VolumeCut target,
        IEnumerable<VolumeBrick> changedGrids, SectionCoord focus, ref VolumePlanMetrics metrics,
        VolumeFacePlan? faces = null, IReadOnlySet<VolumeBrick>? addedLeaves = null,
        IReadOnlySet<VolumeBrick>? removedLeaves = null)
    {
        var phase = metrics.Start();
        var old = current?.Leaves;
        var next = target.Leaves;
        var removed = removedLeaves ?? old?.Where(brick => !next.Contains(brick)).ToHashSet() ?? [];
        var added = addedLeaves ?? next.Where(brick => old?.Contains(brick) != true).ToHashSet();
        if (metrics.Enabled) metrics.RetainedLeaves += next.Count - added.Count;
        metrics.Membership.End(phase);
        phase = metrics.Start();
        var parents = new Dictionary<VolumeBrick, VolumeBrick>();
        var compact = faces == null ? null : new CompactComponents();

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
            if (compact != null)
            {
                compact.Link(a, b);
                return;
            }
            var left = Root(a);
            var right = Root(b);
            if (left != right)
                parents[right] = left;
        }

        void IncludeFaces(VolumeBrick brick, VolumeCut cut, ref VolumePlanMetrics stats)
        {
            if (compact != null) compact.Index(brick);
            else Root(brick);
            var lookup = stats.Start();
            if (faces != null)
            {
                var packed = faces.Get(cut, brick);
                foreach (var neighbor in packed.All) Link(brick, neighbor);
                return;
            }
            var neighbors = cut.Neighbors(brick);
            stats.GraphNeighbors.End(lookup);
            if (stats.Enabled) stats.GraphNeighborQueries++;
            foreach (var face in neighbors)
                foreach (var neighbor in face)
                    Link(brick, neighbor);
        }

        // A disappearing leaf and its replacement must switch together. Every changed
        // face links both owners, including retained leaves whose seam must be rebuilt.
        foreach (var brick in removed)
            IncludeFaces(brick, current!, ref metrics);
        foreach (var brick in added)
            IncludeFaces(brick, target, ref metrics);
        foreach (var brick in changedGrids)
            IncludeFaces(brick, target, ref metrics);

        const int maxLevel = VolumeLodSettings.ExtendedRootLevel;
        foreach (var brick in added)
            for (int level = brick.Level + 1; level <= maxLevel; level++)
                if (removed.Contains(VolumeBrick.At(brick.First, level)))
                    Link(brick, VolumeBrick.At(brick.First, level));
        foreach (var brick in removed)
            for (int level = brick.Level + 1; level <= maxLevel; level++)
                if (added.Contains(VolumeBrick.At(brick.First, level)))
                    Link(brick, VolumeBrick.At(brick.First, level));

        metrics.Dependencies.End(phase);
        phase = metrics.Start();
        IEnumerable<IEnumerable<VolumeBrick>> connected = compact == null
            ? parents.Keys.ToArray().GroupBy(Root) : compact.Groups();
        var components = connected.Select(component => component.OrderBy(brick => Priority(brick, focus)).ToArray())
            .OrderBy(component => Priority(component[0], focus));
        var result = components.Select(component => new VolumePublication(
            component.Where(brick => old?.Contains(brick) == true).ToArray(),
            component.Where(next.Contains).ToArray())).ToArray();
        metrics.Groups.End(phase);
        return result;
    }

    private sealed class CompactComponents
    {
        private readonly Dictionary<VolumeBrick, int> indices = [];
        private readonly List<int> parents = [];
        private readonly List<int> sizes = [];

        public int Index(VolumeBrick brick)
        {
            if (indices.TryGetValue(brick, out int index)) return index;
            index = parents.Count;
            indices.Add(brick, index);
            parents.Add(index);
            sizes.Add(1);
            return index;
        }

        private int Root(int index)
        {
            while (parents[index] != index)
            {
                int parent = parents[index];
                parents[index] = parents[parent];
                index = parent;
            }
            return index;
        }

        public void Link(VolumeBrick a, VolumeBrick b)
        {
            int left = Root(Index(a)), right = Root(Index(b));
            if (left == right) return;
            if (sizes[left] < sizes[right]) (left, right) = (right, left);
            parents[right] = left;
            sizes[left] += sizes[right];
        }

        public IEnumerable<IEnumerable<VolumeBrick>> Groups()
        {
            var groups = new Dictionary<int, List<VolumeBrick>>();
            foreach (var (brick, index) in indices)
            {
                int root = Root(index);
                if (!groups.TryGetValue(root, out var group)) groups.Add(root, group = []);
                group.Add(brick);
            }
            return groups.Values;
        }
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
