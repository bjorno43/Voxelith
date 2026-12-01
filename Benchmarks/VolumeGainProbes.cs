using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class VolumeGainProbes
{
    internal readonly record struct Surface(int Position, bool Exit, Material Material);
    internal readonly record struct Loss(double Mean, double Tail)
    {
        public double Weighted => Mean + .2 * Tail;
    }

    internal sealed class Axis
    {
        public int Lines, Matched, Missing, Extra, WrongMaterial, Displacement, TopMatched, WrongTop;
        public int Platforms, PlatformsKept, Caves, CavesKept, Shelves, ShelvesKept;
        public double RawLoss => 8 * (Missing + Extra) + Displacement + 2 * WrongMaterial;
    }

    internal static void VerifyAlignment()
    {
        List<Surface> original = [new(2, false, 1), new(5, true, 1), new(9, false, 3), new(12, true, 3)];
        List<Surface> lod = [new(3, false, 1), new(6, true, 2)];
        var result = new Axis();
        Compare(original, lod, result, 0, 0, false);
        if ((result.Missing, result.Extra, result.Matched, result.Displacement, result.WrongMaterial) != (2, 0, 2, 2, 1))
            throw new InvalidOperationException("Surface pairs must be unique and report position and material independently.");
        result = new();
        Compare(lod, original, result, 0, 0, false);
        if (result.Extra != 2 || result.Missing != 0) throw new InvalidOperationException("Extra surfaces lost.");
        result = new();
        Compare([new(2, false, 1)], [new(2, true, 1)], result, 0, 0, false);
        if (result.Matched != 0 || result.Extra != 1 || result.Missing != 1)
            throw new InvalidOperationException("Opposite surface orientations matched.");
    }

    // Axis Y uses X/Z as transverse coordinates. Axis X uses Y/Z and axis Z uses X/Y.
    private static Cell Point(int axis, int t, int u, int v) => axis switch
    {
        0 => new(t, u, v), 1 => new(u, t, v), _ => new(u, v, t)
    };

    internal static Cell FirstProbe(VolumeBrick brick, WorldBounds bounds) =>
        Lines(brick, bounds, 1, 6, evaluation: false).First().Start;

    private readonly record struct Line(Cell Start, int Length, bool WorldFloor, bool WorldCeiling);

    private static IEnumerable<Line> Lines(VolumeBrick brick, WorldBounds bounds, int axis, int strata, bool evaluation)
    {
        var o = brick.Origin;
        int bottom = Math.Max(o.Y, bounds.MinY), top = Math.Min(o.Y + brick.Size, bounds.MaxYExclusive);
        int t = axis == 0 ? o.X : axis == 1 ? bottom : o.Z;
        int u = axis == 0 ? bottom : o.X, v = axis == 2 ? bottom : o.Z;
        int nu = axis == 0 ? top - bottom : brick.Size, nv = axis == 2 ? top - bottom : brick.Size;
        // Even transverse world coordinates for fitting, odd for assessment. Signs do not affect parity.
        int parity = evaluation ? 1 : 0;
        int Stratify(int origin, int size, int i, uint hash)
        {
            int begin = origin + i * size / strata, end = origin + (i + 1) * size / strata;
            int first = begin + ((parity - begin) & 1);
            if (first >= end) throw new InvalidOperationException("Probe stratum has no coordinate of the required parity.");
            return first + 2 * (int)(hash % (uint)((end - first + 1) / 2));
        }
        for (int j = 0; j < strata; j++)
        for (int i = 0; i < strata; i++)
        {
            uint hash = Mix(unchecked((uint)(o.X * 31 + o.Z * 73 + o.Y + axis * 13477 + i * 701 + j * 5279 + parity)));
            yield return new(Point(axis, t, Stratify(u, nu, i, hash), Stratify(v, nv, j, Mix(hash + 171u))),
                axis == 1 ? top - bottom : brick.Size, axis == 1 && bottom == bounds.MinY,
                axis == 1 && top == bounds.MaxYExclusive);
        }
    }

    private static uint Mix(uint h)
    {
        h ^= h >> 16;
        h *= 0x7feb352du;
        h ^= h >> 15;
        return h * 0x846ca68bu;
    }

    internal static Loss[] Measure(Terrain terrain, VolumeBrick brick, Func<Cell, int, Material>[] representations,
        bool evaluation, Axis[][]? totals = null)
    {
        int strata = evaluation ? 12 : 6;
        var errors = representations.Select(_ => new List<double>()).ToArray();
        var edits = terrain.SnapshotVolumeEdits(brick);
        var source = new Material[brick.Size];
        var truth = new List<Surface>();
        var observed = new List<Surface>();
        for (int axis = 0; axis < 3; axis++)
        foreach (var line in Lines(brick, terrain.Bounds, axis, strata, evaluation))
        {
            var step = Point(axis, 1, 0, 0);
            var cell = line.Start;
            if (axis == 1) terrain.SectionGenerator.SampleVerticalLine(cell.X, cell.Z, cell.Y, 1, source.AsSpan(0, line.Length));
            for (int i = 0; i < line.Length; i++, cell += step)
            {
                if (axis != 1) source[i] = terrain.SectionGenerator.Sample(cell);
                if (edits.Count != 0 && edits.TryGetValue(cell, out var changed)) source[i] = checked((byte)changed);
            }
            truth.Clear();
            for (int i = 0; i <= line.Length; i++)
            {
                var previous = i == 0 ? VoxelMaterial.Air : source[i - 1];
                var current = i == line.Length ? VoxelMaterial.Air : source[i];
                if ((i == 0 && !line.WorldFloor) || (i == line.Length && !line.WorldCeiling) ||
                    (previous == 0) == (current == 0)) continue;
                truth.Add(new(i, current == 0, current == 0 ? previous : current));
            }

            for (int r = 0; r < representations.Length; r++)
            {
                var sample = representations[r];
                observed.Clear();
                bool solid = false;
                cell = line.Start;
                for (int i = 0; i <= line.Length; i++, cell += step)
                {
                    Material entering = i == line.Length ? VoxelMaterial.Air : sample(cell, 2 * axis + 1);
                    bool next = entering != 0;
                    if (next != solid && (i > 0 || line.WorldFloor) && (i < line.Length || line.WorldCeiling))
                        observed.Add(new(i, solid, solid ? sample(new(cell.X - step.X, cell.Y - step.Y, cell.Z - step.Z),
                            2 * axis) : entering));
                    solid = next;
                }
                var metrics = totals?[r][axis] ?? new Axis();
                double before = metrics.RawLoss;
                Compare(truth, observed, metrics, axis, line.Start.Y, terrain.RequiresSectionStreaming);
                errors[r].Add(Math.Min(48, metrics.RawLoss - before));
            }
        }
        return errors.Select(values =>
        {
            values.Sort();
            // Drop the single worst probe from the tail term. Four supported errors carry the bonus.
            return new Loss(values.Average(), values.Skip(values.Count - 5).Take(4).Average());
        }).ToArray();
    }

    // Ordered, one-to-one alignment. Two unmatched faces cost 16 voxels. Materials never decide correspondence.
    internal static void Compare(List<Surface> a, List<Surface> b, Axis total, int axis, int y, bool vertical)
    {
        int width = b.Count + 1;
        var dp = new int[(a.Count + 1) * width];
        for (int j = 0; j <= b.Count; j++) dp[j] = 8 * j;
        for (int i = 1; i <= a.Count; i++)
        {
            dp[i * width] = 8 * i;
            for (int j = 1; j <= b.Count; j++)
            {
                int k = i * width + j;
                dp[k] = Math.Min(dp[k - width], dp[k - 1]) + 8;
                if (a[i - 1].Exit == b[j - 1].Exit)
                    dp[k] = Math.Min(dp[k], dp[k - width - 1] + Math.Abs(a[i - 1].Position - b[j - 1].Position));
            }
        }
        var paired = new int[a.Count];
        Array.Fill(paired, -1);
        total.Lines++;
        int x = a.Count, z = b.Count;
        while (x > 0 || z > 0)
        {
            int k = x * width + z;
            if (x > 0 && z > 0 && a[x - 1].Exit == b[z - 1].Exit &&
                dp[k] == dp[k - width - 1] + Math.Abs(a[x - 1].Position - b[z - 1].Position))
            {
                paired[--x] = --z;
                total.Matched++;
                total.Displacement += Math.Abs(a[x].Position - b[z].Position);
                if (a[x].Material != b[z].Material) total.WrongMaterial++;
            }
            else if (x > 0 && dp[k] == dp[k - width] + 8) { total.Missing++; x--; }
            else { total.Extra++; z--; }
        }
        if (axis != 1) return;
        if (a.Count > 0 && b.Count > 0 && a[^1].Exit && paired[^1] == b.Count - 1)
        {
            total.TopMatched++;
            if (a[^1].Material != b[paired[^1]].Material) total.WrongTop++;
        }
        for (int i = 0; i + 1 < a.Count; i++)
        {
            bool kept = paired[i] >= 0 && paired[i + 1] == paired[i] + 1 &&
                Math.Abs(a[i].Position - b[paired[i]].Position) <= 4 &&
                Math.Abs(a[i + 1].Position - b[paired[i + 1]].Position) <= 4;
            int lo = y + a[i].Position, hi = y + a[i + 1].Position;
            if (vertical && !a[i].Exit && lo >= 313 && hi <= 333)
            { total.Platforms++; if (kept) total.PlatformsKept++; }
            if (vertical && a[i].Exit && hi <= 0)
            { total.Caves++; if (kept) total.CavesKept++; }
            if (!vertical && !a[i].Exit && lo is >= 35 and <= 43 && a[i].Material is DemoMaterials.Stone or DemoMaterials.Slate)
            { total.Shelves++; if (kept) total.ShelvesKept++; }
        }
    }
}
