using System.Diagnostics;
using System.Numerics;
using Voxelith.World;

namespace Voxelith.Graphics;

// CPU-generated tile membership. Bits refer to this frame's priority-ordered records, never persistent IDs.
internal sealed class TileLightGrid
{
    internal const int TileLimit = 32768, WordLimit = PointLights.Capacity / 32;
    private readonly record struct Candidate(float Score, int Id, int Left, int Right, int Top, int Bottom, GpuPointLight Light)
        : IComparable<Candidate>
    {
        public int CompareTo(Candidate other)
        {
            int order = other.Score.CompareTo(Score);
            return order != 0 ? order : Id.CompareTo(other.Id);
        }
    }

    private readonly Candidate[] candidates = new Candidate[PointLights.Capacity];
    internal readonly GpuPointLight[] Records = new GpuPointLight[PointLights.Capacity];
    internal readonly uint[] Masks;
    private readonly uint[] horizontal, vertical;
    internal readonly int[] Counts = new int[PointLights.Capacity + 1]; // histogram before truncation
    internal readonly int Width, Height, Size, Limit, Columns, Rows;
    internal int Count { get; private set; }
    internal int Words => (Count + 31) / 32;
    internal int MaskWords => Clusters?.UsedWords ?? Columns * Rows * Words;
    internal readonly ClusterLightLists? Clusters;
    internal int Overflow { get; private set; }
    internal int Dropped { get; private set; }
    internal int Pairs { get; private set; }
    internal double ProjectMs { get; private set; }
    internal double BuildMs { get; private set; }
    internal long CpuArrayBytes => (long)candidates.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Candidate>() +
        Records.Length * 32L + 4L * (Masks.Length + horizontal.Length + vertical.Length + Counts.Length) + (Clusters?.ArrayBytes ?? 0);
    internal void WriteCandidates(BinaryWriter writer)
    {
        writer.Write(Count);
        for (int i = 0; i < Count; i++)
        {
            var c = candidates[i];
            writer.Write(c.Id);
            writer.Write((ushort)c.Left); writer.Write((ushort)c.Right);
            writer.Write((ushort)c.Top); writer.Write((ushort)c.Bottom);
        }
    }
    internal int Id(int record) => candidates[record].Id;

    internal bool Covers(int record, int x, int y)
    {
        if (record < 0) return false;
        var c = candidates[record];
        return x >= c.Left && x <= c.Right && y >= c.Top && y <= c.Bottom;
    }

    private Matrix4x4 view;
    private float scaleX, scaleY, near, far;
    private Vector3 fraction;
    private Cell origin;

    internal TileLightGrid(int width, int height, int size, int limit, ClusterConfig? cluster = null)
    {
        if (width <= 0 || height <= 0 || size is not (16 or 32) || limit is < 1 or > 64)
            throw new ArgumentOutOfRangeException(nameof(size));
        Width = width; Height = height; Size = size; Limit = limit;
        Columns = 1 + (width - 1) / size;
        Rows = 1 + (height - 1) / size;
        if ((long)Columns * Rows > TileLimit) throw new ArgumentOutOfRangeException(nameof(width));
        Masks = new uint[Columns * Rows * WordLimit];
        horizontal = new uint[Columns * WordLimit];
        vertical = new uint[Rows * WordLimit];
        if (cluster is { } config) Clusters = new(this, config);
    }

    internal void SetView(Cell cell, Vector3 offset, Matrix4x4 relativeView, Matrix4x4 projection)
    {
        origin = cell; fraction = offset; view = relativeView;
        scaleX = projection.M11; scaleY = projection.M22;
        Clusters?.SetProjection(scaleX, scaleY);
        near = projection.M43 / projection.M33;
        float upper = MathF.BitIncrement(projection.M33) + 1;
        far = upper >= 0 ? float.PositiveInfinity : projection.M43 / upper;
    }

    // Extremal directions of the circle in the axis/depth plane, clipped to the forward field of view.
    private bool Interval(float axis, float depth, float radius, float scale, int pixels, out int first, out int last)
    {
        first = 0; last = (pixels - 1) / Size;
        double distance2 = (double)axis * axis + (double)depth * depth;
        if (distance2 <= (double)radius * radius) return true;
        double angle = Math.Atan2(axis, depth);
        double half = Math.Asin(radius / Math.Sqrt(distance2));
        double edge = Math.Atan(1 / Math.Abs(scale));
        double lo = Math.Max(-edge, angle - half - 1e-6);
        double hi = Math.Min(edge, angle + half + 1e-6);
        if (lo > hi) return false;
        double a = .5 * pixels * (1 + scale * Math.Tan(lo));
        double b = .5 * pixels * (1 + scale * Math.Tan(hi));
        first = Math.Clamp((int)Math.Floor((Math.Min(a, b) - .001) / Size), 0, last);
        last = Math.Clamp((int)Math.Floor((Math.Max(a, b) + .001) / Size), first, last);
        return true;
    }

    internal void Build(PointLights lights)
    {
        long start = Stopwatch.GetTimestamp();
        Count = 0;
        var entries = lights.GetEnumerator();
        while (entries.MoveNext())
        {
            var (id, lamp) = entries.Current;
            var p = lamp.RelativeTo(origin);
            var camera = Vector3.Transform(p, view);
            float z = -camera.Z, r = lamp.Range;
            float peak = Math.Max(lamp.Color.X, Math.Max(lamp.Color.Y, lamp.Color.Z)) * lamp.Intensity;
            if (peak == 0 || z + r < near - .001f || z - r > far + 1 ||
                !Interval(camera.X, z, r, scaleX, Width, out int left, out int right) ||
                !Interval(camera.Y, z, r, scaleY, Height, out int top, out int bottom)) continue;
            float inverse = 1 / (r * r);
            float score = peak / (1 + Vector3.DistanceSquared(p, fraction) * inverse);
            candidates[Count++] = new(score, id, left, right, top, bottom, new(new(p, inverse), new(lamp.Color * lamp.Intensity, 0)));
        }
        candidates.AsSpan(0, Count).Sort();
        long projected = Stopwatch.GetTimestamp();
        int words = Words;
        Array.Clear(horizontal, 0, Columns * words);
        Array.Clear(vertical, 0, Rows * words);
        for (int i = 0; i < Count; i++)
        {
            var c = candidates[i];
            Records[i] = c.Light;
            Clusters?.SetLight(i, c.Id, c.Light, view);
            int word = i >> 5;
            uint bit = 1u << (i & 31);
            for (int x = c.Left; x <= c.Right; x++) horizontal[x * words + word] |= bit;
            for (int y = c.Top; y <= c.Bottom; y++) vertical[y * words + word] |= bit;
        }
        Array.Clear(Counts);
        Overflow = Dropped = Pairs = 0;
        if (Clusters != null)
        {
            Clusters.Build(horizontal, vertical);
            Overflow = Clusters.Overflow;
            Dropped = Clusters.Dropped;
            Pairs = Clusters.Pairs;
            ProjectMs = Stopwatch.GetElapsedTime(start, projected).TotalMilliseconds;
            BuildMs = Stopwatch.GetElapsedTime(projected).TotalMilliseconds;
            return;
        }
        int offset = 0;
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            int total = 0;
            for (int w = 0; w < words; w++)
            {
                uint bits = horizontal[x * words + w] & vertical[y * words + w];
                int n = BitOperations.PopCount(bits);
                int free = Limit - total;
                if (free <= 0) bits = 0;
                else if (free < n)
                {
                    uint rest = bits;
                    for (int i = 0; i < free; i++) rest &= rest - 1;
                    bits ^= rest;
                }
                Masks[offset++] = bits;
                total += n;
            }
            Counts[total]++;
            Pairs += Math.Min(total, Limit);
            if (total > Limit) { Overflow++; Dropped += total - Limit; }
        }
        ProjectMs = Stopwatch.GetElapsedTime(start, projected).TotalMilliseconds;
        BuildMs = Stopwatch.GetElapsedTime(projected).TotalMilliseconds;
    }
}
