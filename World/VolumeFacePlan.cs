namespace Voxelith.World;

internal readonly struct VolumeFaceKeys(uint counts, VolumeBrick[] keys)
{
    public int Count => keys?.Length ?? 0;

    public ReadOnlySpan<VolumeBrick> Face(int side)
    {
        int offset = 0;
        for (int previous = 0; previous < side; previous++)
            offset += (int)((counts >> (previous * 3)) & 7);
        return keys.AsSpan(offset, (int)((counts >> (side * 3)) & 7));
    }

    public ReadOnlySpan<VolumeBrick> All => keys;
}

// Only brick keys cross plan boundaries. The actual grid references are resolved when a mesh job starts.
internal sealed class VolumeFacePlan
{
    private readonly VolumeCut current;
    private readonly VolumeCut? previous;
    private readonly VolumeCut? basis;
    private readonly VolumePublicationIndex<VolumeFaceKeys>? cached;
    private readonly VolumePublicationIndex<VolumeFaceKeys> next;
    private readonly VolumePublicationIndex<VolumeFaceKeys>? basisDraft;
    private readonly Dictionary<(VolumeCut Cut, VolumeBrick Brick), VolumeFaceKeys> other = [];
    private readonly List<VolumeBrick> scratch = new(4);
    public int Computed { get; private set; }
    public int Reused { get; private set; }
    public int Retained { get; }

    public VolumeFacePlan(VolumeCut current, VolumeCut? previous, VolumePublicationIndex<VolumeFaceKeys>? cached,
        IReadOnlySet<VolumeBrick> added, IReadOnlySet<VolumeBrick> removed, VolumeCut? basis = null,
        VolumePublicationIndex<VolumeFaceKeys>? basisCache = null)
    {
        this.current = current;
        this.previous = previous;
        this.cached = cached;
        this.basis = basis;
        next = cached?.Fork() ?? new();
        if (basis != null && !ReferenceEquals(basis, current))
            basisDraft = (ReferenceEquals(basis, previous) ? cached : basisCache)?.Fork() ?? new();
        if (cached == null || ReferenceEquals(current, previous))
        {
            Retained = cached?.Count ?? 0;
            return;
        }

        foreach (var brick in removed)
        {
            next.Remove(brick);
            foreach (var neighbor in Get(previous!, brick).All) next.Remove(neighbor);
        }
        foreach (var brick in added)
            foreach (var neighbor in Get(current, brick).All)
                if (!added.Contains(neighbor)) next.Remove(neighbor);
        Retained = next.Count - added.Count;
    }

    public VolumeFaceKeys Get(VolumeCut cut, VolumeBrick brick)
    {
        if (ReferenceEquals(cut, current))
        {
            if (next.TryGetValue(brick, out var reused))
            {
                Reused++;
                return reused;
            }
            var fresh = Compute(cut, brick);
            next.Set(brick, fresh);
            return fresh;
        }
        if (ReferenceEquals(cut, previous) && cached != null && cached.TryGetValue(brick, out var known))
        {
            Reused++;
            return known;
        }
        if (ReferenceEquals(cut, basis) && basisDraft != null)
        {
            if (basisDraft.TryGetValue(brick, out var existing))
            {
                Reused++;
                return existing;
            }
            var fresh = Compute(cut, brick);
            basisDraft.Set(brick, fresh);
            return fresh;
        }
        if (!other.TryGetValue((cut, brick), out var value)) other.Add((cut, brick), value = Compute(cut, brick));
        return value;
    }

    public VolumePublicationIndex<VolumeFaceKeys> Seal()
    {
        next.Seal();
        return next;
    }

    public VolumePublicationIndex<VolumeFaceKeys>? SealBasis()
    {
        basisDraft?.Seal();
        return basisDraft;
    }

    private VolumeFaceKeys Compute(VolumeCut cut, VolumeBrick brick)
    {
        Computed++;
        return cut.CompactNeighbors(brick, scratch);
    }
}
