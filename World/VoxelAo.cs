using System.Diagnostics;

namespace Voxelith.World;

// Radius in world voxels; budget counts immutable source sections (at most 512 payload bytes each).
internal sealed record VoxelAo(int Radius = 48, float Strength = .6f, int MaskLimit = 4096)
{
    internal static VoxelAo? Parse(ref string[] args)
    {
        string? Take(string key, List<string> remaining)
        {
            int at = remaining.IndexOf(key);
            if (at < 0) return null;
            if (at + 1 == remaining.Count) throw new ArgumentException($"Missing value for {key}.");
            string value = remaining[at + 1];
            remaining.RemoveRange(at, 2);
            return value;
        }
        var rest = args.ToList();
        string? mode = Take("--ao", rest), radiusText = Take("--ao-radius", rest);
        string? strengthText = Take("--ao-strength", rest), limitText = Take("--ao-masks", rest);
        args = rest.ToArray();
        if ((mode is null or "off") && radiusText == null && strengthText == null && limitText == null) return null;
        if (mode != "on" || !int.TryParse(radiusText ?? "48", out int radius) || radius is < 16 or > 96 ||
            !float.TryParse(strengthText ?? "0.6", System.Globalization.CultureInfo.InvariantCulture, out float strength) ||
            !float.IsFinite(strength) || strength is < 0 or > 1 || !int.TryParse(limitText ?? "4096", out int limit) ||
            limit is < 0 or > 4096)
            throw new ArgumentException("Use --ao off, or --ao on [--ao-radius 16..96] [--ao-strength 0..1] [--ao-masks 0..4096].");
        return new(radius, strength, limit);
    }

    internal int CoreSections => (Radius + 15) / 16;
    private const int SourceMargin = 4; // retention margin, coarse extent and one halo section
    internal int SourceReach => CoreSections + SourceMargin;

    internal VoxelAo? LimitToBudget(SectionCoord focus, WorldBounds bounds)
    {
        if (MaskLimit == 0) return null;
        for (int core = CoreSections; core >= 1; core--)
        {
            int reach = core + SourceMargin;
            int layers = Math.Max(0, Math.Min(focus.Y + reach, bounds.LastSectionY) -
                Math.Max(focus.Y - reach, bounds.FirstSectionY) + 1);
            int width = 2 * reach + 1;
            if (width * width * layers <= MaskLimit)
                return core == CoreSections ? this : this with { Radius = core * 16 };
        }
        return null;
    }

    internal bool Includes(SectionCoord focus, VolumeBrick brick, bool retained)
    {
        if (brick.Level > 1) return false;
        int reach = CoreSections + (retained ? 2 : 1);
        var first = brick.First;
        int last = brick.Span - 1;
        return first.X <= focus.X + reach && first.X + last >= focus.X - reach &&
            first.Y <= focus.Y + reach && first.Y + last >= focus.Y - reach &&
            first.Z <= focus.Z + reach && first.Z + last >= focus.Z - reach;
    }
}

internal sealed class AoMask
{
    internal static readonly AoMask Air = new(false, null);
    internal static readonly AoMask Unknown = new(false, null);
    internal static readonly AoMask Full = new(true, null);
    private readonly bool full;
    private readonly ulong[]? bits;
    private AoMask(bool full, ulong[]? bits) => (this.full, this.bits) = (full, bits);
    internal int Bytes => bits == null ? 0 : 512;
    internal bool Solid(int i) => this == Unknown ? throw new InvalidOperationException("Unknown source occupancy.") :
        bits == null ? full : (bits[i >> 6] & (1UL << (i & 63))) != 0;

    internal void CopyRow(Span<byte> destination, int offset)
    {
        if (bits == null) { destination.Fill(full ? (byte)1 : (byte)0); return; }
        ulong row = bits[offset >> 6] >> (offset & 63);
        for (int i = 0; i < destination.Length; i++, row >>= 1) destination[i] = (byte)(row & 1);
    }

    internal static AoMask From(SectionData data)
    {
        if (data.State == SectionState.Unknown) return Unknown;
        if (data.State == SectionState.Empty) return Air;
        if (data.State == SectionState.Uniform) return Full;
        var bits = new ulong[64];
        for (int i = 0; i < SectionData.Volume; i++)
            if (data.Get(i) != 0) bits[i >> 6] |= 1UL << (i & 63);
        return new(false, bits);
    }
}

// Created on the terrain thread. A job retains only its 27 or 64 source references.
// Lazy materialization runs on the existing mesh workers, including shared first use.
internal sealed class AoHalo(VolumeBrick brick, Lazy<AoMask>[] masks)
{
    private readonly int width = brick.Span + 2;
    internal bool TryFill(Span<byte> destination)
    {
        int size = brick.Size, pitch = size + 2;
        for (int sy = -1; sy <= brick.Span; sy++)
            for (int sz = -1; sz <= brick.Span; sz++)
                for (int sx = -1; sx <= brick.Span; sx++)
                {
                    var mask = masks[((sy + 1) * width + sz + 1) * width + sx + 1].Value;
                    if (mask == AoMask.Unknown) return false;
                    int x = Math.Max(-1, sx * 16), endX = Math.Min(size + 1, (sx + 1) * 16);
                    for (int y = Math.Max(-1, sy * 16); y < Math.Min(size + 1, (sy + 1) * 16); y++)
                        for (int z = Math.Max(-1, sz * 16); z < Math.Min(size + 1, (sz + 1) * 16); z++)
                            mask.CopyRow(destination.Slice(((y + 1) * pitch + z + 1) * pitch + x + 1, endX - x),
                                ((y & 15) << 8) | ((z & 15) << 4) | (x & 15));
                }
        return true;
    }

    internal bool Solid(int x, int y, int z)
    {
        int index = (((y >> 4) + 1) * width + (z >> 4) + 1) * width + (x >> 4) + 1;
        return masks[index].Value.Solid(((y & 15) << 8) | ((z & 15) << 4) | (x & 15));
    }
}

internal sealed class AoSources(Terrain terrain, VoxelAo settings)
{
    private static readonly Lazy<AoMask> Outside = new(() => AoMask.Air);
    private readonly Dictionary<SectionCoord, Lazy<AoMask>> cache = [];
    private (SectionCoord Center, int Reach)? envelope;
    private long buildTicks, builds;
    internal int Count => cache.Count;
    internal long Payload => cache.Values.Sum(v => v.IsValueCreated ? (long)v.Value.Bytes : 0);
    internal double BuildMs => Interlocked.Read(ref buildTicks) * 1000d / Stopwatch.Frequency;
    internal long Builds => Interlocked.Read(ref builds);
    internal void Invalidate(SectionCoord coord) => cache.Remove(coord);
    internal void Clear() { cache.Clear(); envelope = null; }

    internal void Move(SectionCoord focus, int reach)
    {
        if (envelope == (focus, reach)) return;
        envelope = (focus, reach);
        foreach (var coord in cache.Keys)
            if (Math.Abs((long)coord.X - focus.X) > reach || Math.Abs((long)coord.Y - focus.Y) > reach ||
                Math.Abs((long)coord.Z - focus.Z) > reach) cache.Remove(coord);
    }

    internal AoHalo Capture(VolumeBrick brick)
    {
        int width = brick.Span + 2;
        var sources = new Lazy<AoMask>[width * width * width];
        int i = 0;
        for (int y = -1; y <= brick.Span; y++)
            for (int z = -1; z <= brick.Span; z++)
                for (int x = -1; x <= brick.Span; x++)
                {
                    var c = brick.First.Offset(new(x, y, z));
                    if (c.Y < terrain.Bounds.FirstSectionY || c.Y > terrain.Bounds.LastSectionY)
                    {
                        sources[i++] = Outside;
                        continue;
                    }
                    if (!cache.TryGetValue(c, out var source))
                    {
                        if (cache.Count >= settings.MaskLimit) throw new InvalidOperationException("AO source envelope exceeded its reservation.");
                        var data = terrain.GetSection(c);
                        var edits = data.State == SectionState.Unknown ? terrain.SnapshotSectionEdits(c) : null;
                        source = new(() =>
                        {
                            long start = Stopwatch.GetTimestamp();
                            var snapshot = data;
                            if (snapshot.State == SectionState.Unknown)
                            {
                                snapshot = terrain.GenerateSection(c);
                                if (snapshot.State != SectionState.Unknown) snapshot = Terrain.ApplySectionEdits(snapshot, edits);
                            }
                            var mask = AoMask.From(snapshot);
                            Interlocked.Add(ref buildTicks, Stopwatch.GetTimestamp() - start);
                            Interlocked.Increment(ref builds);
                            return mask;
                        });
                        cache.Add(c, source);
                    }
                    sources[i++] = source;
                }
        return new(brick, sources);
    }
}
