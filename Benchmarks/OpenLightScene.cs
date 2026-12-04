using System.Numerics;
using Voxelith.World;
using Voxelith.Demo;

namespace Voxelith.Benchmarks;

// Open square with lanes, roofed buildings and grass beyond the village.
internal sealed class TorchVillage : ISectionGenerator
{
    public WorldBounds Bounds => new(0, 32);
    public byte Sample(Cell p)
    {
        if (p.Y < 0 || p.Y >= 15) return 0;
        int x = (p.X + 512) & 31, z = (p.Z + 512) & 31;
        if (p.Y <= 3) return x < 5 || z < 5 ? DemoMaterials.Stone : DemoMaterials.Grass;
        if (Math.Abs(p.X) > 95 || Math.Abs(p.Z) > 110 || x is < 11 or > 22 || z is < 10 or > 21) return 0;
        if (p.Y == 12) return DemoMaterials.Slate;
        if (p.Y < 12 && (x is 12 or 21 && z is >= 11 and <= 20 || z is 11 or 20 && x is >= 12 and <= 21))
            return x is 16 or 17 && p.Y < 8 ? (byte)0 : DemoMaterials.Bark;
        return 0;
    }
}

internal static class OpenLightScene
{
    internal static PointLight[] Sources(ISectionGenerator generator, int count, bool scatteredOnly = false)
    {
        var random = new Random(7331);
        Span<byte> column = stackalloc byte[352];
        var result = new PointLight[count];
        for (int i = 0; i < count; i++)
        {
            // Alternating coverage of the streets and dense groups at eight gathering places.
            int cluster = (i / 2) % 8;
            bool scattered = scatteredOnly || i % 2 == 0;
            float x = scattered ? random.Next(-96, 97) : (cluster % 4 - 1.5f) * 23 + random.Next(-8, 9);
            float z = scattered ? random.Next(-108, 61) : (cluster / 4) * 43 - 33 + random.Next(-8, 9);
            var line = column[..Math.Min(generator.Bounds.MaxYExclusive, column.Length)];
            generator.SampleVerticalLine((int)x, (int)z, 0, 1, line);
            int top = line.Length - 1;
            while (top > 0 && line[top] == 0) top--;
            var tint = (i % 5) switch { 0 => new Vector3(.16f, .52f, 1), 1 => new(.45f, 1, .24f), _ => new(1, .39f, .12f) };
            result[i] = new(new(x + .5, top + 2.5 + random.Next(3), z + .5), tint, 24 + random.Next(22), 12 + random.Next(12));
        }
        return result;
    }

    internal static (Vector3 Eye, Vector3 Direction) Camera(string world, int step, bool quality)
    {
        float t = step / 191f;
        float x = quality ? -9 + .32f * (step <= 70 ? step : 140 - step) :
            -20 + 55 * MathF.Sin(t * MathF.PI);
        float z = quality ? 18 + .6f * MathF.Sin(step * .12f) : 26 - 30 * t;
        float angle = quality ? .12f * MathF.Sin(step * .065f) : .25f * MathF.Sin(t * MathF.Tau);
        float y = world switch { "alpine" => 69, "vertical" => 340, _ => 20 };
        return (new(x, y, z), Vector3.Normalize(new Vector3(angle, world == "settlement" ? -.32f : -.82f, -1)));
    }
}
