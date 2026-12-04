using System.Numerics;
using Voxelith.World;
using Voxelith.Demo;

namespace Voxelith.Benchmarks;

internal sealed class ShadowRooms(byte ember) : ISectionGenerator
{
    public WorldBounds Bounds => new(0, 32);
    internal static readonly Cell Door = new(0, 3, 1);
    public byte Sample(Cell p)
    {
        if (p.X is < -24 or > 23 || p.Z is < -24 or > 23 || p.Y is < 0 or > 16) return 0;
        if (p.Y is 0 or 16 || p.X is -24 or 23 || p.Z is -24 or 23) return DemoMaterials.Slate;
        if (p.X == 0 && !(p.Z is >= 0 and < 3 && p.Y <= 8)) return DemoMaterials.Stone;
        if (p.Z == -12 && !(p.X is >= 6 and < 10 && p.Y <= 6)) return DemoMaterials.Bark;
        if (p.X is >= 7 and < 14 && p.Z is >= 4 and < 12 && p.Y == 8) return DemoMaterials.Stone;
        if (p.X == 8 && p.Z == 4 && p.Y == 1) return ember;
        return 0;
    }
}

internal static class ShadowScene
{
    internal static int Top(ISectionGenerator generator, int x, int z)
    {
        for (int y = generator.Bounds.MaxYExclusive - 1; y >= generator.Bounds.MinY; y--)
            if (generator.Sample(new(x, y, z)) != 0) return y;
        return generator.Bounds.MinY;
    }
    internal static PointLight[] Lamps(ISectionGenerator generator, bool room)
    {
        var result = new PointLight[8];
        for (int i = 0; i < 8; i++)
        {
            double x = i == 0 ? -4.5 : -8.5 + (i % 4) * 5, z = i == 0 ? 1.5 : -9.5 + (i / 4) * 15 + i % 3;
            double y = room ? 6.5 + i % 2 : Top(generator, (int)Math.Floor(x), (int)Math.Floor(z)) + 5.5;
            result[i] = new(new(x, y, z), i == 0 ? new(1, .68f, .36f) : i % 2 == 0 ? new(.2f, .45f, 1) : new(.3f, 1, .32f),
                i == 0 ? 65 : 16, room ? 26 : 30);
        }
        return result;
    }
    internal static (Vector3 Eye, Vector3 Target, Cell Edit) Camera(ISectionGenerator generator, bool room)
    {
        if (room) return (new(1.7f, 7.2f, 1.5f), new(5.4f, 1, 1.5f), ShadowRooms.Door);
        int y = Top(generator, 2, -3);
        return (new(4.5f, Math.Max(y + 14, Top(generator, 4, 12) + 4), 12.5f), new(2, y, -3), new(2, Top(generator, 2, 3) + 1, 3));
    }
}
