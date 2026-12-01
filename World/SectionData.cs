using System.Numerics;
using Voxelith.Benchmarks;

namespace Voxelith.World;

// Published arrays are immutable. In dense mode values holds global handles; otherwise it is the palette.
internal readonly struct SectionData
{
    public const int Volume = Terrain.ChunkSize * Terrain.ChunkSize * Terrain.ChunkSize;
    private readonly uint[]? values;
    private readonly ulong[]? words;
    private readonly uint uniform;
    public readonly ushort Diversity;
    public readonly byte Bits;
    private readonly bool wide;
    internal bool FitsByte => !wide;
    public SectionState State => Diversity switch
    {
        0 => SectionState.Unknown, 1 => uniform == 0 ? SectionState.Empty : SectionState.Uniform, _ => SectionState.Mixed
    };
    internal int PayloadBytes => (values?.Length ?? 0) * sizeof(uint) + (words?.Length ?? 0) * sizeof(ulong);
    internal int ArrayCount => words != null ? 2 : values != null ? 1 : 0;
    internal int ArrayPadding => values != null && IntPtr.Size == 8 ? (values.Length & 1) * 4 : 0;
    public static SectionData Empty => Filled(0);
    public static SectionData Filled(MaterialHandle handle) => new(handle, null, null, 1, 0, handle > 255);

    private SectionData(uint uniform, uint[]? values, ulong[]? words, int count, int bits, bool wide)
    {
        this.uniform = uniform;
        this.values = values;
        this.words = words;
        Diversity = checked((ushort)count);
        Bits = checked((byte)bits);
        this.wide = wide;
    }

    private static int Width(int count) => BitOperations.Log2((uint)(count - 1)) + 1;
    private static bool Dense(int count, int bits) => count * sizeof(uint) + Volume * bits / 8 >= Volume * sizeof(uint);

    public MaterialHandle Get(int index) => values == null ? uniform : values[words == null ? index : Slot(index)];

    internal void ValidateInteractive(MaterialRegistry materials)
    {
        if (values == null) materials.InteractiveMaterial(uniform);
        else foreach (var handle in values) materials.InteractiveMaterial(handle);
    }

    private int Slot(int index)
    {
        int bit = index * Bits, offset = bit & 63;
        ulong value = words![bit >> 6] >> offset;
        if (offset + Bits > 64) value |= words[(bit >> 6) + 1] << (64 - offset);
        return (int)value & ((1 << Bits) - 1);
    }

    private static void Put(ulong[] stream, int index, int bits, uint slot)
    {
        int bit = index * bits, word = bit >> 6, shift = bit & 63;
        ulong mask = (1UL << bits) - 1;
        stream[word] = (stream[word] & ~(mask << shift)) | ((ulong)slot << shift);
        if (shift + bits > 64)
            stream[word + 1] = (stream[word + 1] & ~(mask >> (64 - shift))) | (slot >> (64 - shift));
    }

    // Sequential reservoir used only to build a fresh stream.
    private ref struct Encoder(int bits, ulong[] target)
    {
        private ulong buffer;
        private int used, word;
        public void Add(uint slot)
        {
            buffer |= (ulong)slot << used;
            used += bits;
            if (used < 64) return;
            target[word++] = buffer;
            used -= 64;
            buffer = used == 0 ? 0 : slot >> (bits - used);
        }
    }

    public static SectionData Pack(ReadOnlySpan<byte> cells)
    {
        using var sample = SectionWorkStudy.Measure(SectionWorkStudy.Phase.Pack);
        return PackBytes(cells);
    }

    private static SectionData PackBytes(ReadOnlySpan<byte> cells)
    {
        if (cells.Length != Volume) throw new ArgumentException("Expected 4096 cells.");
        if (!cells.ContainsAnyExcept(cells[0])) return Filled(cells[0]);
        Span<ushort> ids = stackalloc ushort[256];
        ids.Clear();
        int count = 0;
        foreach (byte value in cells)
            if (ids[value] == 0) ids[value] = (ushort)++count;
        var palette = new uint[count];
        for (int id = 0; id < ids.Length; id++)
            if (ids[id] != 0) palette[ids[id] - 1] = (uint)id;
        int bits = Width(count);
        var stream = new ulong[Volume * bits / 64];
        var encoder = new Encoder(bits, stream);
        foreach (byte value in cells) encoder.Add((uint)(ids[value] - 1));
        return new(0, palette, stream, count, bits, false);
    }

    public static SectionData Pack(ReadOnlySpan<uint> cells)
    {
        using var sample = SectionWorkStudy.Measure(SectionWorkStudy.Phase.Pack);
        return PackHandles(cells);
    }

    internal static SectionData PackCoarsePage(ReadOnlySpan<uint> cells)
    {
        if (!cells.ContainsAnyExcept(cells[0])) return Filled(cells[0]);
        if (cells.ContainsAnyInRange(256u, uint.MaxValue)) return PackHandles(cells);
        Span<byte> narrow = stackalloc byte[Volume];
        for (int i = 0; i < narrow.Length; i++) narrow[i] = (byte)cells[i];
        return PackBytes(narrow);
    }

    private static SectionData PackHandles(ReadOnlySpan<uint> cells)
    {
        if (cells.Length != Volume) throw new ArgumentException("Expected 4096 cells.");
        if (!cells.ContainsAnyExcept(cells[0])) return Filled(cells[0]);
        var ids = new Dictionary<uint, int>();
        bool wide = false;
        foreach (uint value in cells)
        {
            ids.TryAdd(value, ids.Count);
            wide |= value > 255;
        }
        int bits = Width(ids.Count);
        if (Dense(ids.Count, bits)) return new(0, cells.ToArray(), null, ids.Count, 32, wide);
        var palette = new uint[ids.Count];
        foreach (var (value, index) in ids) palette[index] = value;
        var stream = new ulong[Volume * bits / 64];
        var encoder = new Encoder(bits, stream);
        foreach (uint value in cells) encoder.Add((uint)ids[value]);
        return new(0, palette, stream, ids.Count, bits, wide);
    }

    public SectionData WithEdit(int index, MaterialHandle handle, EditChain? trace = null)
    {
        if ((uint)index >= Volume) throw new ArgumentOutOfRangeException(nameof(index));
        if (Diversity == 0) throw new InvalidOperationException("Cannot edit an unknown section.");
        uint old = Get(index);
        if (old == handle) return this;
        bool nextWide = wide || handle > 255;
        if (Diversity == 1)
        {
            trace?.Mark("from-uniform");
            var stream = new ulong[Volume / 64];
            Put(stream, index, 1, 1);
            return new(0, [uniform, handle], stream, 2, 1, nextWide);
        }
        if (words == null)
        {
            trace?.Mark("dense-copy");
            var copy = (uint[])values!.Clone();
            bool distinct = !copy.AsSpan().Contains(handle);
            copy[index] = handle;
            int count = Diversity + (distinct ? 1 : 0) - (copy.AsSpan().Contains(old) ? 0 : 1);
            return Dense(count, Width(count)) ? new(0, copy, null, count, 32, nextWide) : Pack(copy);
        }
        int previous = Slot(index), next = Array.IndexOf(values!, handle);
        bool survives = false;
        for (int i = 0; i < Volume; i++)
            if (i != index && Slot(i) == previous) { survives = true; break; }
        trace?.Mark("palette-scan-done");
        if (!survives && next < 0)
        {
            var palette = (uint[])values!.Clone();
            palette[previous] = handle;
            return new(0, palette, words, Diversity, Bits, nextWide);
        }
        if (survives && (next >= 0 || (Width(Diversity + 1) == Bits && !Dense(Diversity + 1, Bits))))
        {
            uint[] palette = values!;
            if (next < 0) { next = palette.Length; palette = [.. palette, handle]; }
            var stream = (ulong[])words.Clone();
            Put(stream, index, Bits, (uint)next);
            return new(0, palette, stream, palette.Length, Bits, nextWide);
        }
        if (!survives && Diversity == 2) return Filled(handle);
        trace?.Mark("repack-decode");
        var rebuilt = new uint[Volume];
        for (int i = 0; i < Volume; i++) rebuilt[i] = Get(i);
        rebuilt[index] = handle;
        trace?.Mark("repack-encode");
        return Pack(rebuilt);
    }
}
