namespace Voxelith.World;

internal readonly record struct VolumeBand(int Y, int Step)
{
    public int End => Y + Step;
}

// The maximum-sized cube lattice is graded near the world limits. Limiting its
// step again for a finer brick preserves the same Y boundaries at shared faces.
internal sealed class VolumeWorldBoundary
{
    private const int MaxStep = 1 << VolumeLodSettings.ExtendedRootLevel;
    private readonly WorldBounds bounds;
    private readonly Dictionary<int, VolumeBand[]> graded = [];

    public VolumeWorldBoundary(WorldBounds bounds)
    {
        this.bounds = bounds;
        var slabs = new SortedSet<int>();
        if ((bounds.MinY & (MaxStep - 1)) != 0)
        {
            int slab = bounds.MinY & -MaxStep;
            slabs.Add(slab);
            slabs.Add(slab + MaxStep);
        }
        if ((bounds.MaxYExclusive & (MaxStep - 1)) != 0)
        {
            int slab = bounds.MaxYExclusive & -MaxStep;
            slabs.Add(slab - MaxStep);
            slabs.Add(slab);
        }
        var bands = new List<VolumeBand>();
        foreach (int slab in slabs)
            SplitAtBounds(slab, MaxStep);

        for (int i = 0; i + 1 < bands.Count;)
        {
            var a = bands[i];
            var b = bands[i + 1];
            if (a.End != b.Y || (a.Step <= 2 * b.Step && b.Step <= 2 * a.Step))
            {
                i++;
                continue;
            }
            int split = a.Step > b.Step ? i : i + 1;
            var band = bands[split];
            int half = band.Step / 2;
            bands[split] = new(band.Y, half);
            bands.Insert(split + 1, new(band.Y + half, half));
            i = Math.Max(0, i - 1);
        }
        foreach (var group in bands.GroupBy(band => band.Y & -MaxStep))
            graded.Add(group.Key, group.ToArray());

        void SplitAtBounds(int y, int step)
        {
            if (y >= bounds.MaxYExclusive || (long)y + step <= bounds.MinY)
                return;
            if (y >= bounds.MinY && (long)y + step <= bounds.MaxYExclusive)
            {
                bands.Add(new(y, step));
                return;
            }
            SplitAtBounds(y, step / 2);
            SplitAtBounds(y + step / 2, step / 2);
        }
    }

    public VolumeBand[]? Layout(VolumeBrick brick)
    {
        int start = brick.Origin.Y, end = start + brick.Size;
        int step = brick.Step;
        bool clipped = start < bounds.MinY || end > bounds.MaxYExclusive;
        bool gradedInside = step > 1 && graded.Values.Any(list =>
            list.Any(band => band.Step < step && band.Y < end && band.End > start));
        if (!clipped && !gradedInside)
            return null;

        var result = new List<VolumeBand>();
        for (int y = Math.Max(start, bounds.MinY); y < Math.Min(end, bounds.MaxYExclusive);)
        {
            int size = step;
            if (graded.TryGetValue(y & -MaxStep, out var slab))
                foreach (var band in slab)
                    if (y >= band.Y && y < band.End)
                    {
                        size = Math.Min(size, band.Step);
                        break;
                    }
            result.Add(new(y, size));
            y += size;
        }
        return result.ToArray();
    }
}
