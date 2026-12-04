using System.Numerics;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class ClusterLightChecks
{
    internal static int Run()
    {
        const int width = 339, height = 187;
        const float near = .1f, far = 4193;
        var origin = new Cell(-1048576, 319, 1048576);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, width / (float)height, near, far);
        projection.M22 = -projection.M22;
        PointLight Lamp(Vector3 p, float r) => new(new(origin.X + (double)p.X, origin.Y + (double)p.Y,
            origin.Z + (double)p.Z), Vector3.One, 10, r);
        static void Check(bool ok) { if (!ok) throw new InvalidDataException("Cluster addressing or membership mismatch."); }
        int checkedSamples = 0, compared = 0;
        foreach (int slices in new[] {4, 8, 16, 32})
        foreach (bool log in new[] {false, true})
        {
            var grid = new TileLightGrid(width, height, 32, 32, new(slices, log, true, true, near, far));
            var cl = grid.Clusters!;
            grid.SetView(origin, Vector3.Zero, Matrix4x4.Identity, projection);
            Check(cl.Slice(0) == 0 && cl.Slice(far) == slices - 1);
            for (int i = 1; i < slices; i++)
                Check(cl.Slice(MathF.BitDecrement(cl.Edges[i])) == i - 1 && cl.Slice(cl.Edges[i]) == i);
            var positions = new List<(Vector3 P, float Radius)>
            {
                (new(0,0,.4f),2), (new(.15f,.02f,-.08f),.2f), (new(11,-1,-10),4), (new(1,-2,-far),8)
            };
            for (int i = 1; i < slices; i++) positions.Add((new(0, 0, -cl.Edges[i]), .03f * cl.Edges[i]));
            var random = new Random(7332);
            foreach (var (position, radius) in positions)
            {
                var registry = new PointLights();
                registry.Add(Lamp(position, radius));
                grid.Build(registry);
                int hits = 0;
                for (int j = 0; j < 2000; j++)
                {
                    var q = new Vector3(random.NextSingle()*2-1, random.NextSingle()*2-1, random.NextSingle()*2-1);
                    if (q.LengthSquared() >= 1) continue;
                    var h = Vector4.Transform(new Vector4(position + q * radius, 1), projection);
                    if (h.W < near || h.W > far || Math.Abs(h.X) >= h.W || Math.Abs(h.Y) >= h.W) continue;
                    int x = (int)((.5f+.5f*h.X/h.W)*width)/32, y = (int)((.5f+.5f*h.Y/h.W)*height)/32;
                    var header = grid.Masks[(cl.Slice(h.W)*grid.Rows+y)*grid.Columns+x];
                    Check(ClusterLightLists.Contains(grid.Masks, header, 0, true));
                    hits++;
                }
                Check(hits > 0);
                checkedSamples += hits;
            }
        }

        // All three dimensions share the immutable stable-ID tie-break. Compare the two real buffer encodings.
        foreach (bool local in new[] {false, true})
        foreach (int cap in new[] {32, 64})
        {
            var registry = new PointLights();
            for (int i = 0; i < 96; i++) registry.Add(Lamp(new(0, 0, -10), 50));
            var grids = new[] {true, false}.Select(packed => new TileLightGrid(width, height, 32, cap,
                new(8, true, local, packed, near, far))).ToArray();
            foreach (var g in grids) { g.SetView(origin, Vector3.Zero, Matrix4x4.Identity, projection); g.Build(registry); }
            Check(grids.All(g => g.Clusters!.PoolDrops == 0 && g.Overflow > 0 && g.MaskWords <= g.Masks.Length));
            for (int i = 0; i < grids[0].Columns * grids[0].Rows * 8; i++)
            for (int rank = 0; rank < 96; rank++)
            {
                uint h = grids[0].Masks[i];
                bool a = ClusterLightLists.Contains(grids[0].Masks, h, rank, true);
                bool b = ClusterLightLists.Contains(grids[1].Masks, grids[1].Masks[i], rank, false);
                Check(a == b && a == (h != 0 && rank < cap)); compared++;
            }
            registry.Clear();
            foreach (var g in grids) { g.Build(registry); Check(g.Pairs == 0 && g.Dropped == 0 && g.Masks[0] == 0); }
        }
        // Replay the configuration that exhausted the original tile SSBO in the offline sweep.
        var dense = new PointLights();
        foreach (var source in OpenLightScene.Sources(new TorchVillage(), 512)) dense.Add(source);
        var tight = new TileLightGrid(1920, 1080, 32, 64, new(32, true, true, true, near, ClusterExperiment.Coverage.FarClip));
        var frame = new PointLightFrame(dense) { Tiles = tight };
        projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, 1920f / 1080, near, ClusterExperiment.Coverage.FarClip);
        projection.M22 = -projection.M22;
        bool exhausted = false;
        foreach (int step in new[] {0, 23, 46, 70, 116, 140})
        {
            var (eye, direction) = OpenLightScene.Camera("settlement", step, true);
            frame.SetCamera(eye, direction, projection);
            frame.BuildTiles();
            if (tight.Clusters!.PoolDrops == 0) continue;
            exhausted = true;
            int headers = tight.Columns * tight.Rows * 32;
            long actual = 0;
            foreach (uint header in tight.Masks.AsSpan(0, headers))
            {
                if (header == 0) continue;
                int n = (int)(header & 127), start = (int)(header >> 7);
                Check(n <= 64 && start >= headers && start + (n + 1) / 2 <= tight.MaskWords);
                actual += n;
            }
            Check(actual == tight.Pairs && tight.Counts.Select((n, i) => (long)n * i).Sum() == actual + tight.Dropped);
            var contents = tight.Masks[..tight.MaskWords];
            int drops = tight.Clusters.PoolDrops;
            frame.BuildTiles();
            Check(drops == tight.Clusters.PoolDrops && contents.AsSpan().SequenceEqual(tight.Masks.AsSpan(0, tight.MaskWords)));
            break;
        }
        Check(exhausted);
        Console.WriteLine($"Cluster smoke passed: {checkedSamples} receiver samples, {compared} membership comparisons, signed origins, near/far, depth edges, stable ties, empty rebuild and deterministic exhaustion of the unchanged SSBO budget.");
        return 0;
    }
}
