using System.Numerics;

namespace Voxelith.Graphics;

internal readonly record struct ClusterConfig(int Slices, bool Logarithmic, bool Local, bool Packed, float Near, float Far);

// The tile pilot's original SSBO holds both the dense directory and the interned payload.
// Each header packs an absolute word offset and a 7-bit count. Empty entries are zero.
internal sealed class ClusterLightLists
{
    private readonly record struct Rank(float Score, int Id, int Record) : IComparable<Rank>
    {
        public int CompareTo(Rank other)
        {
            int order = other.Score.CompareTo(Score);
            return order != 0 ? order : Id.CompareTo(other.Id);
        }
    }

    private readonly TileLightGrid grid;
    internal readonly ClusterConfig Config;
    internal readonly float[] Edges;
    private readonly Vector2[] xBounds, yBounds;
    private readonly Vector3[] centers = new Vector3[World.PointLights.Capacity];
    private readonly float[] peaks = new float[World.PointLights.Capacity];
    private readonly int[] ids = new int[World.PointLights.Capacity];
    private readonly Rank[] ranks = new Rank[World.PointLights.Capacity];
    private readonly uint[] depthMasks, intern = new uint[16384];
    private readonly uint[] mask = new uint[TileLightGrid.WordLimit];
    private readonly uint[] packed = new uint[32];
    private float scaleX, scaleY;
    internal int UsedWords, Overflow, Dropped, Pairs, PoolDrops;
    internal long ArrayBytes => Edges.Length * 4L + (xBounds.Length + yBounds.Length) * 8L +
        centers.Length * 32L + (depthMasks.Length + intern.Length + mask.Length + packed.Length) * 4L;

    internal ClusterLightLists(TileLightGrid grid, ClusterConfig config)
    {
        this.grid = grid;
        Config = config;
        if (grid.Size != 32 || config.Slices is not (1 or 4 or 8 or 16 or 32) ||
            config.Near <= 0 || !float.IsFinite(config.Far) || config.Far <= config.Near ||
            (long)grid.Columns * grid.Rows * config.Slices > 262144)
            throw new ArgumentOutOfRangeException(nameof(config));
        Edges = new float[config.Slices + 1];
        for (int i = 0; i <= config.Slices; i++)
        {
            double t = i / (double)config.Slices;
            Edges[i] = (float)(config.Logarithmic ? config.Near * Math.Pow(config.Far / config.Near, t) :
                config.Near + (config.Far - config.Near) * t);
        }
        Edges[0] = config.Near; Edges[^1] = config.Far;
        xBounds = new Vector2[grid.Columns * config.Slices];
        yBounds = new Vector2[grid.Rows * config.Slices];
        depthMasks = new uint[config.Slices * TileLightGrid.WordLimit];
    }

    internal int Slice(float depth)
    {
        int lo = 0, hi = Config.Slices;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (depth >= Edges[mid]) lo = mid; else hi = mid;
        }
        return lo;
    }

    internal void SetProjection(float x, float y)
    {
        if (x == scaleX && y == scaleY) return;
        scaleX = x; scaleY = y;
        Bounds(xBounds, grid.Columns, grid.Width, x);
        Bounds(yBounds, grid.Rows, grid.Height, y);
    }

    private void Bounds(Vector2[] bounds, int count, int pixels, float scale)
    {
        for (int tile = 0; tile < count; tile++)
        {
            float a = (2f * (tile * grid.Size) / pixels - 1) / scale;
            float b = (2f * Math.Min((tile + 1) * grid.Size, pixels) / pixels - 1) / scale;
            for (int z = 0; z < Config.Slices; z++)
            {
                float low = Math.Min(a, b), high = Math.Max(a, b);
                bounds[z * count + tile] = new(Math.Min(low * Edges[z], low * Edges[z + 1]),
                    Math.Max(high * Edges[z], high * Edges[z + 1]));
            }
        }
    }

    internal void SetLight(int record, int id, GpuPointLight light, Matrix4x4 view)
    {
        var p = light.PositionAndInverseRangeSquared;
        var center = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), view);
        center.Z = -center.Z;
        centers[record] = center;
        ids[record] = id;
        var rgb = light.Radiance;
        peaks[record] = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
        float r = 1 / MathF.Sqrt(p.W);
        // Inflate support slightly at shared planes to cover float rounding on both processors.
        float pad = .001f + .000002f * (Math.Abs(center.Z) + r);
        int start = Slice(center.Z - r - pad), end = Slice(center.Z + r + pad);
        for (int z = start; z <= end; z++)
            depthMasks[z * TileLightGrid.WordLimit + (record >> 5)] |= 1u << (record & 31);
    }

    internal void Build(uint[] horizontal, uint[] vertical)
    {
        int words = grid.Words, plane = grid.Columns * grid.Rows;
        UsedWords = plane * Config.Slices;
        Array.Clear(grid.Masks, 0, UsedWords);
        Array.Clear(intern);
        Overflow = Dropped = PoolDrops = Pairs = 0;
        for (int z = 0; z < Config.Slices; z++)
        {
            var slab = depthMasks.AsSpan(z * TileLightGrid.WordLimit, words);
            if (!slab.ContainsAnyExcept(0u))
            {
                grid.Counts[0] += plane;
                continue;
            }
            for (int y = 0; y < grid.Rows; y++)
            for (int x = 0; x < grid.Columns; x++)
            {
                int n = 0;
                for (int w = 0; w < words; w++)
                {
                    uint bits = horizontal[x * words + w] & vertical[y * words + w] & slab[w];
                    mask[w] = bits;
                    n += BitOperations.PopCount(bits);
                }
                grid.Counts[n]++;
                if (n == 0) continue;
                if (n > grid.Limit)
                {
                    Overflow++; Dropped += n - grid.Limit;
                    if (Config.Local) RankLocal(x, y, z, words);
                    else KeepFirst(words);
                    n = grid.Limit;
                }
                var header = Store(n, words);
                if (header == 0) { PoolDrops += n; Dropped += n; }
                else Pairs += n;
                grid.Masks[z * plane + y * grid.Columns + x] = header;
            }
        }
        Array.Clear(depthMasks);
    }

    private void KeepFirst(int words)
    {
        int free = grid.Limit;
        for (int i = 0; i < words; i++)
        {
            uint bits = mask[i];
            int count = BitOperations.PopCount(bits);
            if (count <= free) { free -= count; continue; }
            uint rest = bits;
            for (int j = 0; j < free; j++) rest &= rest - 1;
            mask[i] = bits ^ rest;
            free = 0;
        }
    }

    private void RankLocal(int x, int y, int z, int words)
    {
        var bx = xBounds[z * grid.Columns + x];
        var by = yBounds[z * grid.Rows + y];
        var lo = new Vector3(bx.X, by.X, Edges[z]);
        var hi = new Vector3(bx.Y, by.Y, Edges[z + 1]);
        int n = 0;
        for (int w = 0; w < words; w++)
        {
            uint bits = mask[w];
            mask[w] = 0;
            while (bits != 0)
            {
                int i = w * 32 + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                float d2 = Vector3.DistanceSquared(centers[i], Vector3.Clamp(centers[i], lo, hi));
                float fade = Math.Max(0, 1 - d2 * grid.Records[i].PositionAndInverseRangeSquared.W);
                ranks[n++] = new(peaks[i] * fade * fade / (1 + d2), ids[i], i);
            }
        }
        ranks.AsSpan(0, n).Sort();
        for (int j = 0; j < grid.Limit; j++)
        {
            int record = ranks[j].Record;
            mask[record >> 5] |= 1u << (record & 31);
        }
    }

    private uint Store(int count, int words)
    {
        ReadOnlySpan<uint> data = mask.AsSpan(0, words);
        if (Config.Packed)
        {
            int n = 0;
            for (int w = 0; w < words; w++)
            {
                uint bits = mask[w];
                while (bits != 0)
                {
                    uint index = (uint)(w * 32 + BitOperations.TrailingZeroCount(bits));
                    bits &= bits - 1;
                    if ((n & 1) == 0) packed[n / 2] = index; else packed[n / 2] |= index << 16;
                    n++;
                }
            }
            data = packed.AsSpan(0, (n + 1) / 2);
        }
        uint hash = (uint)count;
        foreach (uint value in data) hash = (hash ^ value) * 16777619u;
        int slot = (int)((hash ^ (hash >> 16)) & (uint)(intern.Length - 1));
        uint header = intern[slot];
        if ((header & 127) == count && data.SequenceEqual(grid.Masks.AsSpan((int)(header >> 7), data.Length)))
            return header;
        if (UsedWords + data.Length > grid.Masks.Length) return 0;
        header = ((uint)UsedWords << 7) | (uint)count;
        data.CopyTo(grid.Masks.AsSpan(UsedWords));
        UsedWords += data.Length;
        intern[slot] = header;
        return header;
    }

    internal static bool Contains(uint[] payload, uint header, int record, bool packed)
    {
        int offset = (int)(header >> 7), count = (int)(header & 127);
        if (count == 0 || record < 0) return false;
        if (!packed) return (payload[offset + (record >> 5)] & (1u << (record & 31))) != 0;
        for (int i = 0; i < count; i++)
        {
            int index = (int)((payload[offset + i / 2] >> ((i & 1) * 16)) & 65535);
            if (index >= record) return index == record;
        }
        return false;
    }
}
