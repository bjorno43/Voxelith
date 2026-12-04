using Voxelith.World;

namespace Voxelith.Demo;

internal sealed class ShadowRooms(byte ember, bool construction = false) : ISectionGenerator
{
    public WorldBounds Bounds => new(0, 32);
    internal static readonly Cell Door = new(0, 3, 1);
    public byte Sample(Cell p)
    {
        if (p.X is < -24 or > 23 || p.Z is < -24 or > 23 || p.Y is < 0 or > 16) return 0;
        if (p.Y is 0 or 16 || p.X is -24 or 23 || p.Z is -24 or 23) return DemoMaterials.Slate;
        if (construction && p.X == 0 && p.Z is >= 0 and < 3 && p.Y <= 8)
            return p == Door ? DemoMaterials.Marker : DemoMaterials.Stone;
        if (p.X == 0 && !(p.Z is >= 0 and < 3 && p.Y <= 8)) return DemoMaterials.Stone;
        if (p.Z == -12 && !(p.X is >= 6 and < 10 && p.Y <= 6)) return DemoMaterials.Bark;
        if (p.X is >= 7 and < 14 && p.Z is >= 4 and < 12 && p.Y == 8) return DemoMaterials.Stone;
        if (p.X == 8 && p.Z == 4 && p.Y == 1) return ember;
        return 0;
    }
}
