using System.Numerics;
using Voxelith.World;
using Voxelith.Graphics;

namespace Voxelith.Benchmarks;

internal static class TileLightChecks
{
    internal static PointLight[] Fixture(PointLight[] sources, string fixture)
    {
        for (int i = 0; i < sources.Length; i++)
            sources[i] = fixture switch
            {
                "large" when sources.Length == 1 => sources[i] with { Position = new(-5, 15, -12), Range = 160, Intensity = 180 },
                "overlap" => sources[i] with { Position = new(-6 + i % 6, 12 + i % 3, -12 - i % 5), Range = 38, Intensity = 2 },
                "sparse" => sources[i] with { Range = 5, Intensity = 12 },
                _ => throw new ArgumentException("Invalid tile fixture.")
            };
        return sources;
    }

    internal static int Run()
    {
        static void Check(bool good) { if (!good) throw new InvalidDataException("Tile light coverage or budget mismatch."); }
        const int width = 339, height = 187;
        var random = new Random(7332);
        foreach (int size in new[] { 16, 32 })
        {
            var grid = new TileLightGrid(width, height, size, 32);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, width / (float)height, .1f, 200);
            projection.M22 = -projection.M22;
            var origin = new Cell(-1048576, 320, 1048576);
            grid.SetView(origin, Vector3.Zero, Matrix4x4.Identity, projection);
            PointLight Lamp(Vector3 p, float r) => new(new(origin.X + (double)p.X, origin.Y + (double)p.Y,
                origin.Z + (double)p.Z), Vector3.One, 10, r);
            var registry = new PointLights();
            // Includes an eye-enclosing sphere, a near-plane sliver, an offscreen center and a rear-facing sphere.
            foreach (var (p, r) in new (Vector3, float)[] { (new(0,0,.4f),2), (new(.2f,0,-.08f),.18f),
                (new(11,-1,-10),4), (new(0,0,10),1), (new(-5,2,-31),2), (new(0,0,-3),1) })
            {
                registry.Clear();
                registry.Add(Lamp(p, r)); grid.Build(registry);
                int hits = 0;
                for (int i = 0; i < 12000; i++)
                {
                    var q = new Vector3(random.NextSingle()*2-1, random.NextSingle()*2-1, random.NextSingle()*2-1);
                    if (q.LengthSquared() >= 1) continue;
                    var h = Vector4.Transform(new Vector4(p + r*q, 1), projection);
                    if (h.W <= 0 || h.Z < 0 || h.Z >= h.W || Math.Abs(h.X) >= h.W || Math.Abs(h.Y) >= h.W) continue;
                    int x = (int)((.5f+.5f*h.X/h.W)*width)/size, y = (int)((.5f+.5f*h.Y/h.W)*height)/size;
                    Check(grid.Count == 1 && grid.Masks[y*grid.Columns+x] == 1);
                    hits++;
                }
                Check(p.Z == 10 ? grid.Count == 0 && hits == 0 : hits > 0);
            }
            registry.Clear();
            for (int i = 0; i < 512; i++) registry.Add(Lamp(new(-6, 0, -10), 1));
            int weak = registry.Add(Lamp(new(6, 0, -10), 1) with { Intensity = .1f });
            grid.Build(registry);
            Check(grid.Count == 513 && grid.Id(512) == weak);
            var clip = Vector4.Transform(new Vector4(6, 0, -10, 1), projection);
            int remoteTile = (height / 2 / size) * grid.Columns + (int)((.5f + .5f * clip.X / clip.W) * width) / size;
            Check((grid.Masks[remoteTile * grid.Words + 16] & 1u) != 0);

            registry.Clear();
            int first = registry.Add(Lamp(Vector3.Zero, 50));
            for (int i = 1; i < PointLights.Capacity; i++) registry.Add(Lamp(Vector3.Zero, 50));
            grid.Build(registry);
            Check(grid.Count == PointLights.Capacity && grid.Id(0) == first && grid.Id(31) == first+31 &&
                grid.Overflow == grid.Rows*grid.Columns && grid.Dropped == (PointLights.Capacity-32)*grid.Overflow);
            for (int w = 0; w < grid.MaskWords; w++) Check(grid.Masks[w] == (w % grid.Words == 0 ? uint.MaxValue : 0));
            registry.Clear(); grid.Build(registry);
            Check(grid.Words == 0 && grid.Overflow == 0 && grid.Counts[0] == grid.Rows*grid.Columns);
        }
        Console.WriteLine("Tile smoke passed: signed positions, projected spheres, eye/near/offscreen, partial tiles, 513th isolated source, 4096 overlaps, deterministic overflow and empty rebuild.");
        return 0;
    }
}
