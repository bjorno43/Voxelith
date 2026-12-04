using System.Numerics;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Keep two compact snapshots only in the offline pixel audit. Match the same receiver to its previous screen tile.
internal sealed class TileLightQuality(TileLightGrid grid, int sources)
{
    private sealed class Snapshot(TileLightGrid grid, int sources, Matrix4x4 view, float[] depths)
    {
        internal readonly uint[] Masks = grid.Masks[..grid.MaskWords];
        internal readonly int Words = grid.Words;
        private readonly ClusterConfig? config = grid.Clusters?.Config;
        internal readonly float[] Depth = depths;
        internal readonly Matrix4x4 View = view;
        internal readonly int[] Ranks = BuildRanks(grid, sources);
        private static int[] BuildRanks(TileLightGrid grid, int n)
        {
            var result = Enumerable.Repeat(-1, n).ToArray();
            for (int i = 0; i < grid.Count; i++) result[grid.Id(i) - 1] = i;
            return result;
        }
        internal bool Has(int tile, int s)
        {
            int rank = Ranks[s];
            if (config is { } c) return ClusterLightLists.Contains(Masks, Masks[tile], rank, c.Packed);
            return rank >= 0 && (Masks[tile * Words + (rank >> 5)] & (1u << (rank & 31))) != 0;
        }
        internal int Length(int tile)
        {
            if (config != null) return (int)(Masks[tile] & 127);
            int n = 0;
            foreach (uint word in Masks.AsSpan(tile * Words, Words)) n += BitOperations.PopCount(word);
            return n;
        }
    }
    private Snapshot? current, previous;
    private byte[] image = [];
    private int width, height, tile, oldTile, evaluations, droppedSamples;
    private double kept;
    private readonly List<float> errors = [], jumps = [], gpuErrors = [];
    private Vector3 direct, old;
    internal bool MatchedPrevious => oldTile >= 0;
    internal readonly List<object> Poses = [];

    internal void Capture(int step, VulkanRenderer g, PointLightFrame frame, Matrix4x4 view, LodDrawList draw,
        float[] depth, string output)
    {
        frame.UseTiles = true;
        g.ProbeColor = true;
        if (!g.Draw(view, out _, draw)) throw new InvalidDataException("Tile probe did not submit.");
        image = g.ReadFrameColor();
        width = (int)g.RenderWidth; height = (int)g.RenderHeight;
        if (step == 70) TextureDrawStudy.WritePreview(Path.Combine(output, "tiled.ppm"), image, width, height);
        if (grid.Clusters == null)
        using (var replay = new BinaryWriter(File.Open(Path.Combine(output, "overflow.bin"), step == 0 ? FileMode.Create : FileMode.Append)))
        {
            replay.Write(step); replay.Write(grid.Overflow); replay.Write(grid.Dropped);
            if (grid.Overflow > 0) grid.WriteCandidates(replay);
        }
        previous = current;
        current = new(grid, sources, view, depth);
        kept = evaluations = droppedSamples = 0;
        errors.Clear(); jumps.Clear(); gpuErrors.Clear();
        frame.UseTiles = false;
    }

    private int Tile(float x, float y, float z)
    {
        int tx = Math.Min((int)(x * grid.Width / width) / grid.Size, grid.Columns - 1);
        int ty = Math.Min((int)(y * grid.Height / height) / grid.Size, grid.Rows - 1);
        return ((grid.Clusters?.Slice(z) ?? 0) * grid.Rows + ty) * grid.Columns + tx;
    }

    internal void Begin(int x, int y, Vector3 surface)
    {
        direct = old = Vector3.Zero;
        tile = Tile(x + .5f, y + .5f, grid.Clusters == null ? 0 : Vector4.Transform(new Vector4(surface, 1), current!.View).W);
        evaluations += current!.Length(tile);
        oldTile = -1;
        if (previous == null) return;
        var h = Vector4.Transform(new Vector4(surface, 1), previous.View);
        if (h.W <= 0) return;
        float px = (.5f + .5f * h.X / h.W) * width, py = (.5f + .5f * h.Y / h.W) * height;
        if (px < 0 || px >= width || py < 0 || py >= height) return;
        float z = previous.Depth[(int)py * width + (int)px];
        if (Math.Abs(z - h.Z / h.W) < .04f / (h.W * h.W) + .00001f)
            oldTile = Tile(px, py, h.W);
    }

    internal void Add(int source, Vector3 value)
    {
        if (current!.Has(tile, source)) direct += value;
        else if (!grid.Covers(current.Ranks[source], tile % grid.Columns, tile / grid.Columns % grid.Rows) || current.Length(tile) < grid.Limit && (grid.Clusters?.PoolDrops ?? 0) == 0)
            throw new InvalidDataException($"A contributing source escaped tile projection: {source}, tile {tile}.");
        if (oldTile >= 0 && previous!.Has(oldTile, source)) old += value;
    }

    internal void End(int k, Vector3 all, Vector3 ambient)
    {
        kept += OpenLightQuality.Luma(direct);
        var shown = OpenLightQuality.Display(ambient + direct);
        var ideal = OpenLightQuality.Display(ambient + all);
        errors.Add(Math.Abs(OpenLightQuality.Luma(ideal - shown)));
        if (OpenLightQuality.Luma(all - direct) > 1e-6f) droppedSamples++;
        if (oldTile >= 0) jumps.Add(Math.Abs(OpenLightQuality.Luma(shown - OpenLightQuality.Display(ambient + old))));
        var delta = Vector3.Abs(shown - new Vector3(image[k], image[k + 1], image[k + 2]));
        gpuErrors.Add(Math.Max(delta.X, Math.Max(delta.Y, delta.Z)));
    }

    internal void Finish(int step, double reference)
    {
        errors.Sort(); jumps.Sort(); gpuErrors.Sort();
        static float P(List<float> a, double q) => a.Count == 0 ? 0 : a[(int)Math.Ceiling(q * a.Count) - 1];
        float gpuP95 = P(gpuErrors, .95);
        if (gpuP95 > 3) throw new InvalidDataException($"Tile GPU disagrees at {step}: {gpuP95}.");
        Poses.Add(new { step, Samples = errors.Count, Reference = reference, Kept = kept, droppedSamples, evaluations,
            grid.Overflow, grid.Dropped, MeanError = errors.Average(), P95Error = P(errors,.95), MaxError = errors[^1],
            JumpSamples = jumps.Count, JumpAbove2 = jumps.Count(x => x > 2), JumpAbove10 = jumps.Count(x => x > 10),
            JumpMax = P(jumps,1), GpuP95 = gpuP95 });
    }
}
