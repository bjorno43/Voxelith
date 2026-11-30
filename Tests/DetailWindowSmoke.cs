using Voxelith.World;
using Voxelith.Demo;
using System.Diagnostics;
using System.Numerics;

namespace Voxelith.Tests;

internal static class DetailWindowSmoke
{
    public static void Run()
    {
        var terrain = new Terrain(new FlatTerrain(1337));
        var coarseMeshes = new Dictionary<LodTile, Vertex[]>();
        using var lod = new LodStreamer(terrain, (tile, mesh) =>
        {
            if (mesh.Length == 0)
                coarseMeshes.Remove(tile);
            else
                coarseMeshes[tile] = mesh;
        });
        using var near = new TerrainStreamer(terrain, (coord, _) => lod.FineChanged(coord, terrain.IsLoaded(coord)));
        var camera = new Vector3(-17, 42, 19);

        var total = Stopwatch.StartNew();
        foreach (int radius in new[] { 0, 18, 2, TerrainStreamer.DefaultRadius })
        {
            near.SetDetailRadius(radius);
            var timer = Stopwatch.StartNew();
            do
            {
                int uploads = near.Tick(camera);
                lod.Tick(camera, TerrainStreamer.UploadLimit - uploads, near.DetailRadius);
                if (near.IsSettled && lod.IsSettled)
                    break;
                Thread.Sleep(1);
            } while (timer.Elapsed < TimeSpan.FromSeconds(35));

            if (!near.IsSettled || !lod.IsSettled)
                throw new TimeoutException($"Radius {radius} did not settle. Detail chunks {terrain.LoadedCount}/{near.ResidentLimit}, " +
                    $"active detail jobs {near.InFlight}, dirty detail {near.DirtyCount}, LOD tiles {lod.TileCount}/{lod.PlannedTiles.Count}, active LOD jobs {lod.InFlight}.");

            var center = ChunkCoord.FromCell(new Cell((int)camera.X, 0, (int)camera.Z));
            var expected = new HashSet<ChunkCoord>();
            for (int z = -radius; z <= radius; z++)
            for (int x = -radius; x <= radius; x++)
                expected.Add(center.Offset(x, z));

            if (terrain.LoadedCount != expected.Count || !expected.SetEquals(lod.VisibleChunks) ||
                lod.VisibleTiles.Any(tile => tile.DistanceInChunks(center) <= radius))
                throw new InvalidOperationException($"The full-detail and coarse cuts disagree at radius {radius}.");

            int edge = radius + 1;
            for (int i = -edge; i <= edge; i++)
            {
                CheckCoarse(center.Offset(-edge, i));
                CheckCoarse(center.Offset(edge, i));
                CheckCoarse(center.Offset(i, -edge));
                CheckCoarse(center.Offset(i, edge));
            }
        }
        Console.WriteLine($"Detail window smoke test passed: 1x1, 37x37, 5x5 and 7x7 at the same negative world position ({total.Elapsed.TotalSeconds:F1} s).");

        void CheckCoarse(ChunkCoord coord)
        {
            var tile = lod.VisibleTiles.Single(candidate => candidate.Contains(coord));
            if (terrain.IsLoaded(coord) || tile.SamplingLevel != 1 ||
                !coarseMeshes.TryGetValue(tile, out var mesh) ||
                mesh.Any(vertex => vertex.Surface >> Vertex.LodShift != 1))
                throw new InvalidOperationException($"LOD 1 did not begin immediately beyond the detail window at {coord}.");
        }
    }
}
