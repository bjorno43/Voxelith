namespace Voxelith.World;

// This state belongs to the single planning worker. Only sealed cuts escape it.
internal sealed class VolumeTopologyPlanner(WorldBounds bounds, VolumeLodSettings settings)
{
    private const int RootLevel = VolumeLodSettings.ExtendedRootLevel;
    private const int WorkLimit = 2 * VolumeCut.MaxBricks;
    private readonly HashSet<VolumeBrick> cameraSplits = [];
    private readonly Dictionary<VolumeBrick, int> support = [];
    private readonly HashSet<VolumeBrick>[] frontier = Enumerable.Range(0, RootLevel + 1)
        .Select(_ => new HashSet<VolumeBrick>()).ToArray();
    private readonly HashSet<VolumeBrick> changedRoots = [];
    private readonly HashSet<VolumeBrick> boundaryRoots = [];
    private readonly HashSet<VolumeBrick> changedSplits = [];
    private VolumePublicationIndex<int>? branches;
    private VolumePublicationIndex<byte>? leaves;
    private VolumeRootWindow window;
    private SectionBox detail;
    private bool coarse;
    private int cameraExtraLeaves;
#if VOLUME_QUALITY_PILOT
    private HashSet<VolumeBrick>? qualitySplits;
#endif

    public VolumeCut? Cut { get; private set; }
    public HashSet<VolumeBrick> Added { get; } = [];
    public HashSet<VolumeBrick> Removed { get; } = [];
    public int RootsReused { get; private set; }
    public int CameraVisits { get; private set; }
#if VOLUME_QUALITY_PILOT
    internal int QualitySplitCount => qualitySplits?.Count ?? 0;
#endif
    public int BalanceVisits { get; private set; }
    public long MetadataEstimate => 64L * (cameraSplits.Count + support.Count) +
        96L * ((branches?.Count ?? 0) + (leaves?.Count ?? 0));

#if VOLUME_QUALITY_PILOT
    public VolumeCut Plan(SectionCoord focus, SectionBox targetDetail, bool targetCoarse, bool incrementalBalance,
        VolumeErrorSamples? errorSamples = null)
#else
    public VolumeCut Plan(SectionCoord focus, SectionBox targetDetail, bool targetCoarse, bool incrementalBalance)
#endif
    {
        var target = VolumeRootWindow.Around(focus, targetDetail, bounds, RootLevel, settings);
        bool reuseWindow = detail == targetDetail && coarse == targetCoarse;
#if VOLUME_QUALITY_PILOT
        var previousQuality = qualitySplits;
        qualitySplits = targetCoarse ? null : errorSamples?.Select(focus, target, previousQuality);
        bool qualityChanged = previousQuality != qualitySplits &&
            (previousQuality == null || qualitySplits == null || !previousQuality.SetEquals(qualitySplits));
        reuseWindow &= !qualityChanged;
#endif
        Added.Clear();
        Removed.Clear();
        changedRoots.Clear();
        boundaryRoots.Clear();
        changedSplits.Clear();
        RootsReused = CameraVisits = BalanceVisits = 0;
        int roots = 0;
        foreach (var root in target.Roots(RootLevel))
        {
            roots++;
            bool retained = Cut != null && window.Contains(root);
            if (!retained) changedRoots.Add(root);
            if (retained && reuseWindow)
            {
                RootsReused++;
                continue;
            }
            if (!UpdateCamera(root, targetDetail, targetCoarse) && retained) RootsReused++;
        }
        if (Cut != null && target != window)
            foreach (var root in window.Roots(RootLevel))
                if (!target.Contains(root))
                {
                    changedRoots.Add(root);
                    RemoveCamera(root);
                }

        if (roots + cameraExtraLeaves > VolumeCut.MaxBricks) throw new VolumeFrontierLimitException();
        if (incrementalBalance)
        {
            Balance(target);
            if (Cut == null || changedRoots.Count != 0 || changedSplits.Count != 0)
                UpdateLeaves(target);
            int additional = leaves!.Count - roots - cameraExtraLeaves;
            if (Cut == null || Added.Count != 0 || Removed.Count != 0 || Cut.BalanceAddedBricks != additional)
                Cut = new(leaves.KeySet, branches!, bounds, additional);
        }
        else
        {
            var previous = Cut;
            Cut = VolumeCut.BalanceCameraLeaves(target.Roots(RootLevel).SelectMany(CameraLeaves), bounds);
            if (previous != null)
                foreach (var brick in previous.Leaves)
                    if (!Cut.Leaves.Contains(brick)) Removed.Add(brick);
            foreach (var brick in Cut.Leaves)
                if (previous?.Leaves.Contains(brick) != true) Added.Add(brick);
            foreach (var level in frontier) level.Clear();
        }
        window = target;
        detail = targetDetail;
        coarse = targetCoarse;
        return Cut;
    }

    private bool UpdateCamera(VolumeBrick brick, SectionBox target, bool targetCoarse)
    {
        if (brick.Level == 0 || !IntersectsWorld(brick)) return false;
        CameraVisits++;
        bool split = !targetCoarse && target.Intersects(brick, brick.Level == 1 ? 0 : brick.Span / 2);
#if VOLUME_QUALITY_PILOT
        if (!split && !targetCoarse) split = qualitySplits?.Contains(brick) == true;
#endif
        bool previous = cameraSplits.Contains(brick);
        if (!split) return previous && RemoveCamera(brick);
        if (previous && !coarse && detail.Contains(brick, bounds) && target.Contains(brick, bounds))
            return false;
        if (!previous) ChangeCamera(brick, true);
        bool changed = !previous;
        for (int child = 0; child < 8; child++)
            changed |= UpdateCamera(brick.Child(child & 3, child >> 2), target, targetCoarse);
        return changed;
    }

    private bool RemoveCamera(VolumeBrick brick)
    {
        if (!cameraSplits.Contains(brick)) return false;
        ChangeCamera(brick, false);
        for (int child = 0; child < 8; child++) RemoveCamera(brick.Child(child & 3, child >> 2));
        return true;
    }

    private void ChangeCamera(VolumeBrick brick, bool enable)
    {
        if (enable) cameraSplits.Add(brick);
        else cameraSplits.Remove(brick);
        frontier[brick.Level].Add(brick);
        int children = 0;
        for (int child = 0; child < 8; child++)
            if (IntersectsWorld(brick.Child(child & 3, child >> 2))) children++;
        cameraExtraLeaves += (enable ? 1 : -1) * (children - 1);
    }

    private IEnumerable<VolumeBrick> CameraLeaves(VolumeBrick brick)
    {
        if (!IntersectsWorld(brick)) yield break;
        if (!cameraSplits.Contains(brick))
        {
            yield return brick;
            yield break;
        }
        for (int child = 0; child < 8; child++)
            foreach (var leaf in CameraLeaves(brick.Child(child & 3, child >> 2))) yield return leaf;
    }

    private void Balance(VolumeRootWindow target)
    {
        var previous = branches;
        if (previous != null && changedRoots.Count == 0 && !frontier.Any(level => level.Count != 0))
            return;
        var next = previous?.Fork() ?? new VolumePublicationIndex<int>();
        if (previous != null)
        {
            foreach (var root in changedRoots)
            {
                if (window.Contains(root)) boundaryRoots.Add(root);
                for (int side = 0; side < Mesher.DirectionCount; side++)
                {
                    var adjacent = VolumeBrick.At(root.First.Offset(VolumeSeams.Outside(side, root.Span, 0, 0)),
                        RootLevel);
                    if (window.Contains(adjacent)) boundaryRoots.Add(adjacent);
                }
            }
            foreach (var root in boundaryRoots) QueueOldSplits(root, previous);
        }

        // A level L split requires a split at L+1 across the enclosing face.
        // Ancestors of that neighbor must also exist. All edges go to higher
        // levels, so removed support and new support settle before each level.
        for (int level = 1; level <= RootLevel; level++)
        {
            foreach (var brick in frontier[level])
            {
                if (++BalanceVisits > WorkLimit) throw new VolumeFrontierLimitException();
                bool old = previous?.ContainsKey(brick) == true;
                bool current = target.Contains(Root(brick)) &&
                    (cameraSplits.Contains(brick) || support.ContainsKey(brick));
                if (old != current)
                {
                    changedSplits.Add(brick);
                    if (current) next.Set(brick, 1);
                    else next.Remove(brick);
                }
                if (level == RootLevel || (!old && !current)) continue;
                for (int side = 0; side < Mesher.DirectionCount; side++)
                {
                    var before = old ? Target(brick, side, window) : null;
                    var after = current ? Target(brick, side, target) : null;
                    if (before == after) continue;
                    if (before is { } removed) ChangeSupport(removed, -1);
                    if (after is { } added) ChangeSupport(added, 1);
                }
            }
            frontier[level].Clear();
        }
        next.Seal();
        branches = next;
    }

    private void QueueOldSplits(VolumeBrick brick, VolumePublicationIndex<int> previous)
    {
        if (!previous.ContainsKey(brick)) return;
        frontier[brick.Level].Add(brick);
        for (int child = 0; child < 8; child++) QueueOldSplits(brick.Child(child & 3, child >> 2), previous);
    }

    private VolumeBrick? Target(VolumeBrick source, int side, VolumeRootWindow roots)
    {
        var first = source.First;
        var neighbor = first.Offset(VolumeSeams.Outside(side, source.Span, 0, 0));
        int level = source.Level + 1;
        var target = VolumeBrick.At(neighbor, level);
        return target != VolumeBrick.At(first, level) && IntersectsWorld(target) &&
            roots.Contains(Root(target)) ? target : null;
    }

    private void ChangeSupport(VolumeBrick brick, int delta)
    {
        for (int level = brick.Level; level <= RootLevel; level++)
        {
            var parent = VolumeBrick.At(brick.First, level);
            int count = support.GetValueOrDefault(parent) + delta;
            if (count == 0) support.Remove(parent);
            else support[parent] = count;
            frontier[level].Add(parent);
        }
    }

    private void UpdateLeaves(VolumeRootWindow target)
    {
        var next = leaves?.Fork() ?? new VolumePublicationIndex<byte>();
        foreach (var root in changedRoots) RefreshLeaf(root);
        foreach (var brick in changedSplits)
        {
            RefreshLeaf(brick);
            for (int child = 0; child < 8; child++) RefreshLeaf(brick.Child(child & 3, child >> 2));
        }
        if (next.Count > VolumeCut.MaxBricks) throw new VolumeFrontierLimitException();
        next.Seal();
        leaves = next;

        void RefreshLeaf(VolumeBrick brick)
        {
            bool wanted = target.Contains(Root(brick)) && IntersectsWorld(brick) && !branches!.ContainsKey(brick) &&
                (brick.Level == RootLevel || branches.ContainsKey(VolumeBrick.At(brick.First, brick.Level + 1)));
            if (wanted == next.ContainsKey(brick)) return;
            if (wanted)
            {
                next.Set(brick, 0);
                Added.Add(brick);
            }
            else
            {
                next.Remove(brick);
                Removed.Add(brick);
            }
        }
    }

    private bool IntersectsWorld(VolumeBrick brick)
    {
        int y = brick.First.Y;
        return y <= bounds.LastSectionY && y + brick.Span - 1 >= bounds.FirstSectionY;
    }

    private static VolumeBrick Root(VolumeBrick brick) => VolumeBrick.At(brick.First, RootLevel);
}

internal sealed class VolumeFrontierLimitException : Exception;
