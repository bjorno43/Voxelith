using System.Collections;
using System.Collections.Immutable;

namespace Voxelith.World;

// Drafts share published pages. Copying or promoting a page never touches more than
// SmallPageLimit keys, so a single mutation remains suitable for frame-budgeted work.
internal sealed class VolumePublicationIndex<T> : IReadOnlyDictionary<VolumeBrick, T>
{
    private const int PageCount = 256;
    private const int SmallPageLimit = 64;

    private sealed class Page
    {
        private Dictionary<VolumeBrick, T>? small = [];
        private ImmutableDictionary<VolumeBrick, T>? large;

        public Page() { }

        public Page(Page source)
        {
            small = source.small == null ? null : new(source.small);
            large = source.large;
        }

        public IReadOnlyDictionary<VolumeBrick, T> Entries => small == null ? large! : small;
        public void Set(VolumeBrick key, T value)
        {
            if (small == null)
                large = large!.SetItem(key, value);
            else
            {
                small[key] = value;
                if (small.Count <= SmallPageLimit) return;
                large = small.ToImmutableDictionary();
                small = null;
            }
        }

        public void Remove(VolumeBrick key)
        {
            if (small != null) small.Remove(key);
            else large = large!.Remove(key);
        }
    }

    private readonly Page?[] pages;
    private readonly bool[] owned = new bool[PageCount];
    private bool published;

    public VolumePublicationIndex() => pages = new Page?[PageCount];

    private VolumePublicationIndex(VolumePublicationIndex<T> baseline)
    {
        pages = (Page?[])baseline.pages.Clone();
        Count = baseline.Count;
    }

    public VolumePublicationIndex<T> Fork() => published ? new(this) :
        throw new InvalidOperationException("Volume publication can only fork a sealed index.");
    public void Seal() => published = true;
    public int Count { get; private set; }
    public T this[VolumeBrick key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();
    public IEnumerable<VolumeBrick> Keys => this.Select(pair => pair.Key);
    public IEnumerable<T> Values => this.Select(pair => pair.Value);
    public IReadOnlySet<VolumeBrick> KeySet => new KeyView(this);

    public bool ContainsKey(VolumeBrick key) => TryGetValue(key, out _);

    public bool TryGetValue(VolumeBrick key, out T value)
    {
        var page = pages[Bucket(key)];
        if (page != null && page.Entries.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }
        value = default!;
        return false;
    }

    public void Set(VolumeBrick key, T value)
    {
        var page = Own(Bucket(key));
        if (!page.Entries.ContainsKey(key)) Count++;
        page.Set(key, value);
    }

    public void Remove(VolumeBrick key)
    {
        if (!ContainsKey(key)) return;
        Own(Bucket(key)).Remove(key);
        Count--;
    }

    private Page Own(int index)
    {
        if (published) throw new InvalidOperationException("A published volume index is read-only.");
        if (!owned[index])
        {
            pages[index] = pages[index] is { } source ? new(source) : new();
            owned[index] = true;
        }
        return pages[index]!;
    }

    private static int Bucket(VolumeBrick brick)
    {
        uint hash = unchecked((uint)brick.GetHashCode() * 0x9E3779B1u);
        return (int)(hash >> 24);
    }

    public IEnumerator<KeyValuePair<VolumeBrick, T>> GetEnumerator()
    {
        foreach (var page in pages)
            if (page != null)
                foreach (var pair in page.Entries)
                    yield return pair;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private sealed class KeyView(VolumePublicationIndex<T> index) : IReadOnlySet<VolumeBrick>
    {
        public int Count => index.Count;
        public bool Contains(VolumeBrick item) => index.ContainsKey(item);
        public IEnumerator<VolumeBrick> GetEnumerator() => index.Keys.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool Overlaps(IEnumerable<VolumeBrick> other) => other.Any(Contains);
        public bool IsSupersetOf(IEnumerable<VolumeBrick> other) => other.All(Contains);
        public bool IsSubsetOf(IEnumerable<VolumeBrick> other) => other.ToHashSet().IsSupersetOf(this);
        public bool IsProperSubsetOf(IEnumerable<VolumeBrick> other) => this.ToHashSet().IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<VolumeBrick> other) => this.ToHashSet().IsProperSupersetOf(other);
        public bool SetEquals(IEnumerable<VolumeBrick> other) => this.ToHashSet().SetEquals(other);
    }
}
