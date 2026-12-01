using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class VolumeGainStudy
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };
    private sealed record Choice(int Code, int[] Depths, VolumeGainGeometry.Cost Cost);
    private readonly record struct ActionKey(int Anchor, int Depth, VolumeBrick Brick, double Distance, double Step, double Residual);
    private static readonly int[] Budgets = [25, 50, 75];

    public static int Run(string world)
    {
        VolumeGainProbes.VerifyAlignment();
        var path = Path.Combine("artifacts", "benchmarks", "volume-gain-study", world);
        Directory.CreateDirectory(path);
        foreach (var (seed, tileX, tileZ) in new[] { (1337, -1, 0), (2027, 2, -3), (2027, -4, 1),
                     (9014, 2, -3), (9014, -4, 1) })
        {
            long start = Stopwatch.GetTimestamp();
            var data = Scene(world, seed, tileX, tileZ);
            File.WriteAllText(Path.Combine(path, $"{seed}_{tileX}_{tileZ}.json"), JsonSerializer.Serialize(data, Json));
            Console.WriteLine($"{world} seed {seed} tile ({tileX},{tileZ}) completed in {Stopwatch.GetElapsedTime(start).TotalSeconds:F2}s.");
        }
        return 0;
    }

    private static object Scene(string world, int seed, int tileX, int tileZ)
    {
        bool vertical = world == "vertical";
        var terrain = new Terrain(DemoWorlds.Generators.CreateSections(new(seed, world, 1)), retainUnloadedEdits: true);
        int x = tileX * 1024 + 512, z = tileZ * 1024 + 512;
        var focus = SectionCoord.FromCell(new(x + 3, vertical ? 96 : 34, z + 5));
        var eye = focus.Origin.Position + new Vector3(8);
        var detail = new SectionBox(ChunkRectangle.Around(focus.Column, 2),
            Math.Max(terrain.Bounds.FirstSectionY, focus.Y - 2), Math.Min(terrain.Bounds.LastSectionY, focus.Y + 2));
        var settings = new VolumeLodSettings(512, 512, 8);
        var basis = new VolumeTopologyPlanner(terrain.Bounds, settings).Plan(focus, detail, false, true);
        Cell[] sites = [new(x + 145, vertical ? -108 : 20, z + 9), new(x - 180, vertical ? 320 : 20, z + 29),
            new(x + 33, vertical ? 140 : 20, z + 200), new(x - 49, 28, z - 155), new(x + 215, vertical ? -218 : 20, z - 133)];
        var anchors = sites.Select(p => basis.At(SectionCoord.FromCell(p))!.Value).ToArray();
        if (anchors.Distinct().Count() != sites.Length || anchors.Any(b => b.Level < 2))
            throw new InvalidOperationException("The selected distance cut does not support five distinct two-level candidates.");
        var catalog = new VolumeGainCatalog(anchors);
        var summaries = new VolumeGainCatalog.Summary[anchors.Length];
        long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
        var grids = new VolumeGainGrids(terrain);
        for (int i = 0; i < anchors.Length; i++) summaries[i] = catalog.Get(i, terrain, grids, out _);
        double buildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long buildBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        start = Stopwatch.GetTimestamp();
        for (int r = 0; r < 1000; r++)
        for (int i = 0; i < anchors.Length; i++)
            if (catalog.Get(i, terrain, grids, out bool hit) != summaries[i] || !hit)
                throw new InvalidOperationException("Warm summary cache miss.");
        double warmUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 1000;

        float Distance(VolumeBrick b)
        {
            Vector3 low = b.Origin.Position, high = low + new Vector3(b.Size);
            low.Y = Math.Max(low.Y, terrain.Bounds.MinY);
            high.Y = Math.Min(high.Y, terrain.Bounds.MaxYExclusive);
            return Math.Max(b.Step, Vector3.Distance(eye, Vector3.Clamp(eye, low, high)));
        }
        var weights = anchors.Select(b => Math.Pow(b.Size / Distance(b), 2)).ToArray();
        start = Stopwatch.GetTimestamp();
        bytes = GC.GetAllocatedBytesForCurrentThread();
        var actions = new List<ActionKey>();
        var oldGrids = new VolumeGainGrids(terrain); // independently cold, same terrain generator
        for (int i = 0; i < anchors.Length; i++)
        foreach (var b in VolumeGainGeometry.Children(anchors[i], terrain.Bounds).Prepend(anchors[i]))
        {
            int low = Math.Max(b.Origin.Y, terrain.Bounds.MinY), high = Math.Min(b.Origin.Y + b.Size, terrain.Bounds.MaxYExclusive);
            int residual = VolumeQualityStudy.Residual(terrain.SectionGenerator, oldGrids.Get(b), low, high);
            actions.Add(new(i, b == anchors[i] ? 1 : 2, b, 1d / Distance(b), b.Step / Distance(b), residual / Distance(b)));
        }
        double oldBuildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long oldBuildBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        start = Stopwatch.GetTimestamp();
        bytes = GC.GetAllocatedBytesForCurrentThread();
        var geometry = new VolumeGainGeometry(terrain, basis, anchors, grids);
        var choices = new List<Choice>();
        int combinations = (int)Math.Pow(3, anchors.Length);
        for (int code = 0; code < combinations; code++)
        {
            int digits = code;
            int[] depths = Array.ConvertAll(anchors, _ => { int d = digits % 3; digits /= 3; return d; });
            var cut = geometry.Cut(depths);
            choices.Add(new(code, depths, geometry.Measure(cut, code % 41 == 0 || code == combinations - 1)));
        }
        double geometryMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long geometryBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        int Base = geometry.BaseTriangles;
        var positive = choices.Where(c => c.Cost.Triangles > Base).OrderBy(c => c.Cost.Triangles).ToArray();
        if (positive.Length == 0) throw new InvalidOperationException("No positive geometry budget.");

        double Predicted(Choice choice, bool useTail)
        {
            double gain = 0;
            for (int i = 0; i < anchors.Length; i++)
            {
                var before = summaries[i].Parent;
                var after = summaries[i].At(choice.Depths[i]);
                gain += weights[i] * (useTail ? before.Weighted - after.Weighted : before.Mean - after.Mean);
            }
            return gain / Math.Max(1, choice.Cost.Triangles - Base);
        }
        Choice Priority(Choice[] eligible, Func<ActionKey, double> score)
        {
            // Same highest-priority-first decision as a ranked split list, within the measured cost band.
            foreach (var action in actions.OrderByDescending(score).ThenBy(a => a.Brick.Level).ThenBy(a => a.Brick.Tile.X)
                         .ThenBy(a => a.Brick.BrickY).ThenBy(a => a.Brick.Tile.Z))
            {
                if (score(action) <= 0) break;
                var take = eligible.Where(c => c.Depths[action.Anchor] >= action.Depth).ToArray();
                if (take.Length != 0) eligible = take;
                if (eligible.Length == 1) break;
            }
            return eligible.OrderBy(c => c.Cost.Triangles).ThenBy(c => c.Code).First();
        }
        var requests = new List<(int Budget, int Cap, int Options, string Method, Choice Choice)>
            { (0, 0, 1, "distance", choices[0]) };
        void Match(int budgetId, int cap)
        {
            var eligible = positive.Where(c => c.Cost.Triangles - Base <= cap &&
                (long)(c.Cost.Triangles - Base) * 100 >= 95L * cap).ToArray();
            if (eligible.Length == 0) return;
            Choice Gain(bool tail) => eligible.OrderByDescending(c => Predicted(c, tail)).ThenBy(c => c.Code).First();
            foreach (var (mode, choice) in new[] { ("nearest", Priority(eligible, a => a.Distance)),
                         ("step", Priority(eligible, a => a.Step)), ("residual", Priority(eligible, a => a.Residual)),
                         ("gain", Gain(true)), ("gain-no-tail", Gain(false)) })
                requests.Add((budgetId, cap, eligible.Length, mode, choice));
        }
        foreach (int percentile in Budgets) Match(percentile, positive[(positive.Length - 1) * percentile / 100].Cost.Triangles - Base);
        var distanceWindows = new Dictionary<int, VolumeCut>();
        foreach (int radius in new[] { 3, 4 })
        {
            var box = detail with { Columns = ChunkRectangle.Around(focus.Column, radius) };
            var cut = new VolumeTopologyPlanner(terrain.Bounds, settings).Plan(focus, box, false, true);
            var choice = new Choice(-radius, [], geometry.Measure(cut, verifyFull: true));
            distanceWindows.Add(-radius, cut);
            int cap = choice.Cost.Triangles - Base;
            requests.Add((-radius, cap, 1, "distance", choice));
            if (cap > 0) Match(-radius, cap);
        }
        // The selections are fixed before any independent probe is generated.
        var evaluations = new Dictionary<int, object>();
        var probeCache = new Dictionary<string, (VolumeGainProbes.Axis[] Axes, int[][]? Masks)>();
        var cameraChecks = new VolumeGainViews(terrain, seed == 2027 && tileX == 2);
        var guards = new[] { new Cell(x - 58, vertical ? 96 : 20, z + 50), new Cell(x + 54, vertical ? 96 : 20, z - 53) }
            .Select(p => VolumeBrick.At(SectionCoord.FromCell(p), 2));
        var evalRegions = anchors.Concat(guards).ToArray();
        var uniformDepths = new[] { choices[0], choices[(combinations - 1) / 2], choices[^1] };
        foreach (var choice in requests.Select(r => r.Choice).Concat(uniformDepths).DistinctBy(c => c.Code))
        {
            var cut = choice.Code < 0 ? distanceWindows[choice.Code] : geometry.Cut(choice.Depths);
            var regions = new List<object>();
            double weighted = 0, guard = 0;
            for (int i = 0; i < evalRegions.Length; i++)
            {
                var b = evalRegions[i];
                // Balance can refine an unrequested neighboring region. Cache by its actual leaves.
                var inside = cut.Leaves.Where(n => n.Level <= b.Level && VolumeBrick.At(n.First, b.Level) == b)
                    .OrderBy(n => n.Level).ThenBy(n => n.Tile.X).ThenBy(n => n.BrickY).ThenBy(n => n.Tile.Z);
                string key = $"{i}:{cut.At(b.First)}:" + string.Join('|', inside.Select(n => $"{n.Level},{n.Tile.X},{n.BrickY},{n.Tile.Z}"));
                if (!probeCache.TryGetValue(key, out var item))
                {
                    var read = grids.Reader(p => cut.At(SectionCoord.FromCell(p))!.Value);
                    var axes = new VolumeGainProbes.Axis[] { new(), new(), new() };
                    VolumeGainProbes.Measure(terrain, b, [read], true, [axes]);
                    if (i < anchors.Length && choice.Depths.Length != 0 && choice.Depths[i] == b.Level &&
                        axes.Any(a => a.RawLoss != 0))
                        throw new InvalidOperationException("Full-resolution faces differ from the original voxels.");
                    item = (axes, i is 1 or 3 ? cameraChecks.Compare(b, p => read(p, 0) != 0) : null);
                    probeCache.Add(key, item);
                }
                double loss = item.Axes.Sum(a => a.RawLoss) / item.Axes.Sum(a => a.Lines);
                if (i < anchors.Length) weighted += weights[i] * loss;
                else guard += loss;
                regions.Add(new { Axis = item.Axes, item.Masks });
            }
            evaluations.Add(choice.Code, new { Regions = regions, WeightedLoss = weighted / weights.Sum(), GuardLoss = guard / 2 });
        }
        var cacheCheck = VerifyEdit(terrain, anchors, catalog, summaries);
        return new { World = world, Seed = seed, TileX = tileX, TileZ = tileZ, BaseTriangles = Base,
            BuildMs = buildMs, BuildAllocatedBytes = buildBytes, catalog.PayloadBytes, WarmFiveLookupsUs = warmUs,
            OldBuildMs = oldBuildMs, OldBuildAllocatedBytes = oldBuildBytes, GeometryMs = geometryMs, GeometryAllocatedBytes = geometryBytes,
            CacheCheck = cacheCheck, UniformDepthCodes = uniformDepths.Select(c => c.Code),
            Regions = anchors.Select((b, i) => new { b.Level, X = b.Tile.X, b.BrickY, Z = b.Tile.Z,
                Weight = weights[i], Summary = summaries[i], SingleSplitCost = choices[(int)Math.Pow(3, i)].Cost,
                DoubleSplitCost = choices[2 * (int)Math.Pow(3, i)].Cost }),
            Rows = requests.Select(r => new { r.Budget, r.Cap, r.Options, r.Method, r.Choice.Code, r.Choice.Depths, r.Choice.Cost }),
            Evaluations = evaluations };
    }

    private static object VerifyEdit(Terrain terrain, VolumeBrick[] anchors, VolumeGainCatalog catalog, VolumeGainCatalog.Summary[] before)
    {
        var p = VolumeGainProbes.FirstProbe(anchors[0], terrain.Bounds) + new Cell(0, 3, 0);
        var coord = SectionCoord.FromCell(p);
        terrain.LoadSection(coord, terrain.GenerateSection(coord));
        var original = terrain.Get(p);
        int rebuilt = 0, reused = 0;
        double invalidateUs = 0, rebuildMs = 0;
        bool valueChanged = false;
        long start = Stopwatch.GetTimestamp();
        void Change(MaterialHandle material)
        {
            long oldRevision = catalog.Revision(0);
            if (terrain.SetSection(p, material, new SectionCoord[4]) == 0) throw new InvalidOperationException("Edit failed.");
            long tick = Stopwatch.GetTimestamp();
            if (catalog.Invalidate(p) != 1 ||
                catalog.TryPublish(0, oldRevision, before[0])) throw new InvalidOperationException("Invalid edit ticket handling.");
            invalidateUs += Stopwatch.GetElapsedTime(tick).TotalMicroseconds;
            var fresh = new VolumeGainGrids(terrain);
            for (int i = 0; i < anchors.Length; i++)
            {
                tick = Stopwatch.GetTimestamp();
                var value = catalog.Get(i, terrain, fresh, out bool hit);
                if (!hit) rebuildMs += Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                valueChanged |= value != before[i];
                if (hit != (i != 0) || value != (i == 0 ? VolumeGainCatalog.Build(terrain, new(terrain), anchors[i]) : before[i]))
                    throw new InvalidOperationException("Local invalidation differs from full summary reconstruction.");
                if (hit) reused++; else rebuilt++;
            }
        }
        Change(original == 0 ? DemoMaterials.Stone : VoxelMaterial.Air);
        Change(checked((byte)original));
        if (catalog.Get(0, terrain, new(terrain), out _) != before[0]) throw new InvalidOperationException("Undo mismatch.");
        return new { Rebuilt = rebuilt, Reused = reused, StaleResultsRejected = 2, ValueChanged = valueChanged,
            InvalidateUs = invalidateUs, LocalRebuildMs = rebuildMs,
            WithIndependentRebuildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds };
    }
}
