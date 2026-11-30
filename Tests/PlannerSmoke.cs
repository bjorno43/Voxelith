using Voxelith.World;
using Voxelith.Demo;
using System.Diagnostics;
using System.Numerics;

namespace Voxelith.Tests;

internal static class PlannerSmoke
{
    public static int Run()
    {
        using (var expected = new Scenario(false))
        using (var actual = new Scenario(true))
        {
            // Cross root boundaries, negative coordinates, split/merge hysteresis and radius fallbacks.
            var origin = new ChunkCoord(63, -65);
            for (int i = 0; i < 140; i++)
            {
                int radius = i switch { < 26 => 3, < 64 => 51, < 94 => 50, < 109 => 52, _ => 0 };
                if (i is 11 or 98)
                    origin = origin.Offset(-170, 131);
                else
                    origin = origin.Offset(i % 3 - 1, (i + 1) % 4 - 1);
                var retained = actual.Lod.PlannedTiles.ToDictionary();
                expected.Tick(origin, radius, budget: 0);
                actual.Tick(origin, radius, budget: 0);
                if (actual.Lod.PlannedTiles.Count != expected.Lod.PlannedTiles.Count ||
                    expected.Lod.PlannedTiles.Keys.Any(tile => !actual.Lod.PlannedTiles.ContainsKey(tile)))
                    throw new InvalidOperationException($"LOD planning differs at step {i}, center {origin}, radius {radius}.");
                foreach (var (tile, revision) in retained)
                    if (actual.Lod.PlannedTiles.TryGetValue(tile, out long current) && current != revision)
                        throw new InvalidOperationException($"A retained LOD tile acquired a new revision at step {i}: {tile}.");
                for (int z = -radius - 3; z <= radius + 3; z++)
                for (int x = -radius - 3; x <= radius + 3; x++)
                {
                    var coord = origin.Offset(x, z);
                    if (expected.Near.Wants(coord) != actual.Near.Wants(coord))
                        throw new InvalidOperationException($"Detail window differs at step {i}, chunk {coord}.");
                }
            }
        }

        using (var expected = new Scenario(false))
        using (var actual = new Scenario(true))
        {
            foreach (var (center, radius) in new (ChunkCoord, int)[] { (new(-1, -1), 2), (new(0, -1), 3), (new(0, 0), 2) })
            {
                Settle(expected, actual, center, radius);
                if (center == new ChunkCoord(0, -1))
                {
                    var edge = new Cell(0, 30, -1);
                    if (!expected.Near.Edit(edge, DemoMaterials.Stone) || !actual.Near.Edit(edge, DemoMaterials.Stone))
                        throw new InvalidOperationException("Could not apply the boundary edit in the planner smoke test.");
                    expected.Tick(center, radius, TerrainStreamer.UploadLimit);
                    actual.Tick(center, radius, TerrainStreamer.UploadLimit);
                    if (!expected.Near.Edit(edge, DemoMaterials.Soil) || !actual.Near.Edit(edge, DemoMaterials.Soil))
                        throw new InvalidOperationException("Could not supersede the boundary edit while jobs were pending.");
                    Settle(expected, actual, center, radius);
                }
            }
        }

        Console.WriteLine("Planner smoke passed: 140 reference comparisons, retained revisions, settled cuts and meshes after a boundary edit.");
        return 0;
    }

    private static void Settle(Scenario expected, Scenario actual, ChunkCoord center, int radius)
    {
        var deadline = Stopwatch.StartNew();
        while (!expected.Settled || !actual.Settled || expected.Lod.VisibleChunks.Count != (2 * radius + 1) * (2 * radius + 1))
        {
            expected.Tick(center, radius, TerrainStreamer.UploadLimit);
            actual.Tick(center, radius, TerrainStreamer.UploadLimit);
            if (deadline.Elapsed > TimeSpan.FromSeconds(30))
                throw new TimeoutException("The planner smoke test did not settle.");
            Thread.Sleep(1);
        }
        Compare();

        void Compare()
        {
            if (!expected.Lod.VisibleChunks.SetEquals(actual.Lod.VisibleChunks) ||
                !expected.Lod.VisibleTiles.SequenceEqual(actual.Lod.VisibleTiles))
                throw new InvalidOperationException("The incremental planner selected a different settled cut.");
            foreach (var coord in expected.Lod.VisibleChunks)
                if (!expected.Fine[coord].AsSpan().SequenceEqual(actual.Fine[coord]))
                    throw new InvalidOperationException($"The detail mesh changed at {coord}.");
            foreach (var tile in expected.Lod.PlannedTiles.Keys)
                if (!expected.Coarse[tile].AsSpan().SequenceEqual(actual.Coarse[tile]))
                    throw new InvalidOperationException($"The LOD mesh changed at {tile}.");
        }
    }

    private sealed class Scenario : IDisposable
    {
        public readonly TerrainStreamer Near;
        public readonly LodStreamer Lod;
        public readonly Dictionary<ChunkCoord, Vertex[]> Fine = [];
        public readonly Dictionary<LodTile, Vertex[]> Coarse = [];
        public bool Settled => Near.IsSettled && Lod.IsSettled;

        public Scenario(bool incremental)
        {
            var terrain = new Terrain(new FlatTerrain(1337), retainUnloadedEdits: true);
            Lod = new LodStreamer(terrain, (tile, mesh) => Coarse[tile] = mesh, incremental: incremental);
            Near = new TerrainStreamer(terrain, (coord, mesh) =>
            {
                Fine[coord] = mesh;
                Lod.FineChanged(coord, terrain.IsLoaded(coord));
            }, Lod.Invalidate, incremental: incremental);
        }

        public void Tick(ChunkCoord center, int radius, int budget)
        {
            Near.SetDetailRadius(radius);
            var eye = new Vector3(center.X * Terrain.ChunkSize + 1, 42, center.Z * Terrain.ChunkSize + 1);
            Graphics.FramePhases phases = default;
            int uploaded = Near.Tick(eye, ref phases, budget);
            Lod.Tick(eye, budget - uploaded, radius, ref phases);
        }

        public void Dispose()
        {
            Near.Dispose();
            Lod.Dispose();
        }
    }
}
