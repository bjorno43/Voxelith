using System.Numerics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Immutable pilot representation. A null index stream with a value array is the dense escape.
internal readonly struct MaterialPilotSection
{
    private readonly uint uniform;
    private readonly uint[]? values;
    private readonly ulong[]? indices;
    public int Bits { get; }
    public int PayloadBytes => (values?.Length ?? 0) * sizeof(uint) + (indices?.Length ?? 0) * sizeof(ulong);

    private MaterialPilotSection(uint uniform, uint[]? values, ulong[]? indices, int bits) =>
        (this.uniform, this.values, this.indices, Bits) = (uniform, values, indices, bits);

    public static MaterialPilotSection Pack(ReadOnlySpan<uint> cells)
    {
        if (cells.Length != SectionData.Volume) throw new ArgumentException("Expected 16 cubed cells.");
        if (!cells.ContainsAnyExcept(cells[0])) return new(cells[0], null, null, 0);

        var slots = new Dictionary<uint, int>();
        foreach (uint value in cells)
            if (!slots.ContainsKey(value)) slots.Add(value, slots.Count);
        int bits = BitOperations.Log2((uint)(slots.Count - 1)) + 1;
        int words = cells.Length * bits / 64;
        if (slots.Count * sizeof(uint) + words * sizeof(ulong) >= cells.Length * sizeof(uint))
            return new(0, cells.ToArray(), null, 32);

        var palette = new uint[slots.Count];
        foreach (var (value, slot) in slots) palette[slot] = value;
        var indices = new ulong[words];
        for (int i = 0; i < cells.Length; i++)
        {
            ulong slot = (uint)slots[cells[i]];
            int position = i * bits, word = position >> 6, offset = position & 63;
            indices[word] |= slot << offset;
            if (offset + bits > 64) indices[word + 1] |= slot >> (64 - offset);
        }
        return new(0, palette, indices, bits);
    }

    public uint Get(int i)
    {
        if (indices == null) return values == null ? uniform : values[i];
        int position = i * Bits, word = position >> 6, offset = position & 63;
        ulong slot = indices[word] >> offset;
        if (offset + Bits > 64) slot |= indices[word + 1] << (64 - offset);
        return values![(int)(slot & ((1u << Bits) - 1))];
    }
}
