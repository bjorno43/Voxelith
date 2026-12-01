namespace Voxelith.World;

// Most directional votes contain only one or two materials. Wide IDs never index a global-sized histogram.
internal ref struct MaterialVotes
{
    private readonly Span<uint> keys;
    private readonly Span<int> counts;
    public MaterialVotes(Span<uint> keys, Span<int> counts) { this.keys = keys; this.counts = counts; }

    private int used, best;
    private uint winner;
    private Dictionary<uint, int>? overflow;

    public void Add(uint id)
    {
        int i = keys[..used].IndexOf(id);
        int count;
        if (i >= 0) count = ++counts[i];
        else if (used < keys.Length)
        {
            keys[used] = id;
            count = counts[used++] = 1;
        }
        else
        {
            overflow ??= [];
            count = overflow[id] = overflow.GetValueOrDefault(id) + 1;
        }
        if (count > best || (count == best && id < winner)) (best, winner) = (count, id);
    }

    public readonly uint Winner() => winner;
    public void Reset() { used = best = 0; winner = 0; overflow?.Clear(); }
}
