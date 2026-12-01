using System.Numerics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class VolumeQualityReference
{
    private const int Size = 1024, Width = 192, Height = 108;
    private readonly record struct Camera(string Name, Vector3 Eye, Vector3 Target);
    private readonly record struct Run(int Start, int End, bool Solid)
    {
        public int Middle => Start + (End - Start - 1) / 2;
    }

#if VOLUME_QUALITY_PILOT
    public static object Compare(string world, Terrain terrain, VolumeErrorSamples errors, VolumeErrorSamples control)
    {
        bool vertical = world == "vertical";
        int bottom = Math.Max(terrain.Bounds.MinY, -272), top = Math.Min(terrain.Bounds.MaxYExclusive, 352);
        float eyeY = vertical ? 370 : 112, targetY = vertical ? 160 : 35;
        Camera[] cameras = [
            new("south", new(-715, eyeY, -480), new(-480, targetY, 500)),
            new("east", new(420, eyeY * .78f, 450), new(-480, targetY, 580)),
            new("northwest", new(-1320, eyeY, 1330), new(-460, targetY, 480))];
        var truth = terrain.SectionGenerator;
        var columns = new Dictionary<ChunkCoord, GeneratedColumn>();
        bool IsSourceSolid(Cell p)
        {
            if (truth is not LegacySectionGenerator legacy) return truth.Sample(p) != VoxelMaterial.Air;
            var column = new ChunkCoord(p.X, p.Z);
            if (!columns.TryGetValue(column, out var value)) columns.Add(column, value = legacy.SampleColumn(p.X, p.Z));
            return (value.Solid & (1UL << p.Y)) != 0;
        }

        var grids = new Dictionary<VolumeBrick, VolumeGrid>();
        VolumeGrid Grid(VolumeBrick brick)
        {
            if (!grids.TryGetValue(brick, out var grid))
                grids.Add(brick, grid = VolumeGrid.Generate(terrain, brick, terrain.SnapshotVolumeEdits(brick)));
            return grid;
        }
        Material Historical(Cell p) => checked((byte)Grid(VolumeBrick.At(SectionCoord.FromCell(p), 6)).MaterialAt(p, 2));
        var historical = Profile(truth, Historical, bottom, top, vertical);
        if (world == "alpine" && (historical.Both != 3280 || historical.Missed != 816))
            throw new InvalidOperationException("Alpine LOD6 no longer reproduces the original fixture.");

        var masks = cameras.Select(camera => Mask(camera, bottom, top, IsSourceSolid)).ToArray();
        columns.Clear();
        var results = new List<object>();
        foreach (var (method, table) in new (string, VolumeErrorSamples?)[] {
            ("distance", null), ("error", errors), ("step-control", control) })
        {
            var planner = new VolumeTopologyPlanner(terrain.Bounds, VolumeQualityStudy.Coverage);
            for (int i = 0; i < cameras.Length; i++)
            {
                var camera = cameras[i];
                var focus = SectionCoord.FromCell(Floor(camera.Eye));
                var detail = new SectionBox(ChunkRectangle.Around(focus.Column, 3),
                    Math.Max(terrain.Bounds.FirstSectionY, focus.Y - 3), Math.Min(terrain.Bounds.LastSectionY, focus.Y + 3));
                var cut = planner.Plan(focus, detail, false, true, table);
                var repeated = planner.Plan(focus, detail, false, true, table);
                if (!ReferenceEquals(repeated, cut)) throw new InvalidOperationException("A still camera changed the desired selection.");
                VolumeGrid? last = null;
                Material Selected(Cell p)
                {
                    if (last == null || !last.Contains(p))
                    {
                        var brick = cut.At(SectionCoord.FromCell(p)) ?? throw new InvalidOperationException("Fixture outside coverage.");
                        last = Grid(brick);
                    }
                    return checked((byte)last.MaterialAt(p, 2));
                }
                var mask = Mask(camera, bottom, top, p => Selected(p) != VoxelMaterial.Air);
                results.Add(new { Method = method, View = camera.Name, Leaves = cut.Leaves.Count, planner.QualitySplitCount,
                    cut.BalanceAddedBricks, Silhouette = CompareMasks(masks[i], mask),
                    Top = i == 0 ? Profile(truth, Selected, bottom, top, vertical) : null });
            }
        }
        return new { HistoricalLod6 = historical, Views = results };
    }
#endif

    private sealed record Errors(double Mean, int P95, int Maximum);
    private static Errors? Describe(List<int> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        return new(values.Average(), values[(int)Math.Ceiling(values.Count * .95) - 1], values[^1]);
    }

    private sealed class Recall
    {
        public int Original { get; private set; }
        public int Retained { get; private set; }
        public void Add(bool matches) { Original++; if (matches) Retained++; }
    }

    private sealed record ProfileResult(int Both, int Missed, int Extra, int Neither, Errors? HeightError,
        int WrongTopMaterial, Dictionary<string, Recall> Features);

    private static ProfileResult Profile(ISectionGenerator generator, Func<Cell, Material> selected,
        int bottom, int top, bool vertical)
    {
        int both = 0, missed = 0, extra = 0, neither = 0, material = 0;
        var heightErrors = new List<int>();
        string[] names = ["enclosedGap", "overhangingRun", "thinRaisedRun", "rockShelf", "caveBelowZero", "floatingPlatform", "treeTop"];
        var features = names.ToDictionary(n => n, _ => new Recall());
        var a = new Material[top - bottom];
        var b = new Material[a.Length];
        var runs = new List<Run>();
        for (int z = 8; z < Size; z += 16)
        for (int x = -Size + 8; x < 0; x += 16)
        {
            generator.SampleVerticalLine(x, z, bottom, 1, a);
            for (int y = bottom; y < top; y++) b[y - bottom] = selected(new(x, y, z));
            int ya = Array.FindLastIndex(a, m => m != VoxelMaterial.Air);
            int yb = Array.FindLastIndex(b, m => m != VoxelMaterial.Air);
            if (ya >= 0 && yb >= 0)
            {
                both++;
                heightErrors.Add(Math.Abs(ya - yb));
                if (a[ya] != b[yb]) material++;
            }
            else if (ya >= 0) missed++;
            else if (yb >= 0) extra++;
            else neither++;
            if (ya >= 0 && a[ya] is DemoMaterials.Bark or DemoMaterials.Leaves)
                features["treeTop"].Add(yb >= 0 && b[yb] == a[ya]);
            runs.Clear();
            int start = 0;
            for (int n = 1; n <= a.Length; n++)
                if (n == a.Length || (a[start] == 0) != (a[n] == 0))
                {
                    runs.Add(new(start, n, a[start] != 0));
                    start = n;
                }
            for (int j = 1; j + 1 < runs.Count; j++)
            {
                var r = runs[j];
                bool survives = (b[r.Middle] != 0) == r.Solid &&
                    (b[runs[j - 1].Middle] != 0) != r.Solid && (b[runs[j + 1].Middle] != 0) != r.Solid;
                if (!r.Solid)
                {
                    features["enclosedGap"].Add(survives);
                    if (bottom + r.End < 0) features["caveBelowZero"].Add(survives);
                }
                else if (j >= 2)
                {
                    features["overhangingRun"].Add(survives);
                    if (r.End - r.Start <= 8) features["thinRaisedRun"].Add(survives);
                    int baseY = bottom + r.Start;
                    if (vertical ? baseY is >= 126 and <= 158 && r.End - r.Start == 7 :
                        baseY is >= 35 and <= 43 && a[r.Start] is DemoMaterials.Stone or DemoMaterials.Slate)
                        features["rockShelf"].Add(survives);
                    if (vertical && bottom + r.Start >= 313) features["floatingPlatform"].Add(survives);
                }
            }
        }
        return new(both, missed, extra, neither, Describe(heightErrors), material, features);
    }

    private static bool[] Mask(Camera camera, int bottom, int top, Func<Cell, bool> solid)
    {
        Vector3 forward = Vector3.Normalize(camera.Target - camera.Eye);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, forward);
        float scale = MathF.Tan(VolumeQualityStudy.FovY / 2);
        var mask = new bool[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            var dir = forward + ((2 * x + 1 - Width) * scale / Height) * right +
                ((Height - 2 * y - 1) * scale / Height) * up;
            mask[y * Width + x] = Trace(camera.Eye, dir, new(-Size, bottom, 0), new(0, top, Size), solid);
        }
        return mask;
    }

    // Clip the same tile in both representations and traverse exactly the cells crossed by each camera ray.
    internal static bool Trace(Vector3 eye, Vector3 dir, Cell low, Cell high, Func<Cell, bool> solid)
    {
        double enter = 0, exit = double.PositiveInfinity;
        bool Clip(float origin, float direction, int low, int high)
        {
            if (direction == 0) return origin >= low && origin < high;
            double t0 = (low - (double)origin) / direction, t1 = (high - (double)origin) / direction;
            enter = Math.Max(enter, Math.Min(t0, t1));
            exit = Math.Min(exit, Math.Max(t0, t1));
            return enter < exit;
        }
        if (!Clip(eye.X, dir.X, low.X, high.X) || !Clip(eye.Y, dir.Y, low.Y, high.Y) || !Clip(eye.Z, dir.Z, low.Z, high.Z))
            return false;
        int First(float origin, float direction, int low, int high)
        {
            double at = origin + enter * direction;
            int cell = (int)Math.Floor(at);
            return Math.Clamp(direction < 0 && at == cell ? cell - 1 : cell, low, high - 1);
        }
        var p = new Cell(First(eye.X, dir.X, low.X, high.X), First(eye.Y, dir.Y, low.Y, high.Y), First(eye.Z, dir.Z, low.Z, high.Z));
        int dx = Math.Sign(dir.X), dy = Math.Sign(dir.Y), dz = Math.Sign(dir.Z);
        static double Next(int cell, float origin, float dir) => dir == 0 ? double.PositiveInfinity :
            (cell + (dir > 0 ? 1 : 0) - (double)origin) / dir;
        double tx = Next(p.X, eye.X, dir.X), ty = Next(p.Y, eye.Y, dir.Y), tz = Next(p.Z, eye.Z, dir.Z);
        double sx = Math.Abs(1d / dir.X), sy = Math.Abs(1d / dir.Y), sz = Math.Abs(1d / dir.Z);
        while (p.X >= low.X && p.X < high.X && p.Y >= low.Y && p.Y < high.Y && p.Z >= low.Z && p.Z < high.Z)
        {
            if (solid(p)) return true;
            double t = Math.Min(tx, Math.Min(ty, tz));
            if (tx == t) { p = p with { X = p.X + dx }; tx += sx; }
            if (ty == t) { p = p with { Y = p.Y + dy }; ty += sy; }
            if (tz == t) { p = p with { Z = p.Z + dz }; tz += sz; }
        }
        return false;
    }

    private static Cell Floor(Vector3 p) => new((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));

    private static object CompareMasks(bool[] truth, bool[] selected)
    {
        int both = 0, missed = 0, extra = 0;
        var offsets = new List<int>();
        for (int x = 0; x < Width; x++)
        {
            int a = Height, b = Height;
            for (int y = 0; y < Height; y++)
            {
                int i = y * Width + x;
                if (truth[i]) a = Math.Min(a, y);
                if (selected[i]) b = Math.Min(b, y);
                if (truth[i] && selected[i]) both++;
                else if (truth[i]) missed++;
                else if (selected[i]) extra++;
            }
            if (a < Height && b < Height) offsets.Add(Math.Abs(a - b) * (VolumeQualityStudy.Height / Height));
        }
        return new { Both = both, Missed = missed, Extra = extra, MaskPixels = truth.Length,
            MatchedOutlineColumns = offsets.Count, UpperOutlinePixels1080 = Describe(offsets) };
    }
}
