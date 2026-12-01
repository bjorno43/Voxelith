using System.Diagnostics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class VolumeQualityStudy
{
    internal const float FovY = 1.05f;
    internal const int Height = 1080;
    internal static readonly VolumeLodSettings Coverage = new(2048, 512, VolumeLodStreamer.JobLimit);
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static int Run(int seed, string world, string mode, string[] options)
    {
#if VOLUME_QUALITY_PILOT
        int pixels = 12;
        if (world is not ("alpine" or "hills" or "flat" or "vertical") ||
            mode is not ("quality" or "distance" or "error") || options.Length > 1 ||
            (options.Length == 1 && (!int.TryParse(options[0], out pixels) || pixels is < 1 or > 4096)))
        {
            Console.Error.WriteLine("--volume-quality-study flat|hills|alpine|vertical quality|distance|error [1..4096 pixels]");
            return 2;
        }
        // Warm both timed routes with the same generator and grid work before the route clock starts.
        // Catalog construction is reported separately so its real cost is visible.
        var terrain = new Terrain(DemoWorlds.Generators.CreateSections(new(seed, world, 1)));
        long start = Stopwatch.GetTimestamp(), allocated = GC.GetAllocatedBytesForCurrentThread();
        var samples = Capture(terrain);
        var catalog = new VolumeErrorSamples(samples, terrain.Bounds, pixels, Height, FovY);
        double buildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long buildBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Console.WriteLine($"Cold quality catalog: {samples.Count} bricks, {buildMs:F1} ms, {buildBytes} allocated bytes.");
        if (mode == "quality")
        {
            var control = new VolumeErrorSamples(samples.Select(s => s with { Error = s.Brick.Step }),
                terrain.Bounds, pixels, Height, FovY);
            var results = VolumeQualityReference.Compare(world, terrain, catalog, control);
            string path = Path.Combine("artifacts", "benchmarks", $"volume-quality-{world}-{pixels}px.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { World = world, Seed = seed, Pixels = pixels,
                CatalogBricks = samples.Count, BuildMs = buildMs, BuildAllocatedBytes = buildBytes, Results = results }, Json));
            Console.WriteLine($"Quality results: {Path.GetFullPath(path)}");
            return 0;
        }
        var errors = mode == "error" ? catalog : null;
        return world == "vertical"
            ? VerticalBenchmark.Run(seed, 3, 3, false, false, true, false, Coverage with { ErrorSamples = errors })
            : LegacyVolumeBenchmark.Run(seed, world, true, 3, 3, asyncPlanning: true,
                planner: VolumePlannerVariant.Incremental, errorSamples: errors);
#else
        Console.Error.WriteLine("Reproduce this archived pilot with dotnet run -c QualityPilot -- --volume-quality-study <world> <mode> [pixels].");
        return 2;
#endif
    }

    private static List<VolumeErrorSamples.Sample> Capture(Terrain terrain)
    {
        var result = new List<VolumeErrorSamples.Sample>();
        // Historical tile and an adjacent tile in the flight frustum. Both lie west of the route edit at X=0.
        for (int z = -1; z <= 0; z++)
        for (int y = Math.Max(-1, terrain.Bounds.FirstSectionY >> 6); y <= Math.Min(0, terrain.Bounds.LastSectionY >> 6); y++)
            Visit(new(new(6, -1, z), y));
        return result;

        void Visit(VolumeBrick brick)
        {
            int low = Math.Max(brick.Origin.Y, terrain.Bounds.MinY);
            int high = Math.Min(brick.Origin.Y + brick.Size, terrain.Bounds.MaxYExclusive);
            if (low >= high || terrain.SectionGenerator.TryUniformSlab(low, high, out _)) return;
            var grid = VolumeGrid.Generate(terrain, brick, terrain.SnapshotVolumeEdits(brick));
            result.Add(new(brick, Residual(terrain.SectionGenerator, grid, low, high)));
            if (brick.Level <= 4) return;
            for (int child = 0; child < 8; child++)
                Visit(brick.Child(child & 3, child >> 2));
        }
    }

    internal static int Residual(ISectionGenerator generator, VolumeGrid grid, int low, int high)
    {
        var brick = grid.Brick;
        var line = new Material[high - low];
        var errors = new int[36];
        var source = new List<int>();
        var coarse = new List<int>();
        for (int i = 0; i < errors.Length; i++)
        {
            // Jittered strata chosen independently of the historical 8+16n validation lattice.
            int x = brick.Origin.X + ((i % 6) * 64 + (17 + 23 * i) % 61 + 1) * brick.Size / 384;
            int z = brick.Origin.Z + ((i / 6) * 64 + (31 + 43 * i) % 61 + 1) * brick.Size / 384;
            generator.SampleVerticalLine(x, z, low, 1, line);
            bool a = false, b = false;
            for (int y = low; y <= high; y++)
            {
                bool nextA = y < high && line[y - low] != VoxelMaterial.Air;
                bool nextB = y < high && grid.IsSolidAt(new(x, y, z));
                // Encode orientation by parity; use local Y so negative heights work identically.
                if (a != nextA) source.Add(2 * (y - low) + (a ? 1 : 0));
                if (b != nextB) coarse.Add(2 * (y - low) + (b ? 1 : 0));
                (a, b) = (nextA, nextB);
            }
            int cap = brick.Step * 2;
            errors[i] = Math.Max(Directed(source, coarse, cap), Directed(coarse, source, cap));
            source.Clear();
            coarse.Clear();
        }
        Array.Sort(errors);
        return errors[(int)Math.Ceiling(.9 * errors.Length) - 1];
    }

    private static int Directed(List<int> from, List<int> to, int cap)
    {
        int maximum = 0;
        foreach (int surface in from)
        {
            int closest = cap;
            foreach (int other in to)
                if ((other & 1) == (surface & 1)) closest = Math.Min(closest, Math.Abs(other - surface) / 2);
            maximum = Math.Max(maximum, closest);
        }
        return maximum;
    }
}
