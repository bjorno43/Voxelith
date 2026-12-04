using System.Numerics;
using Voxelith.World;

namespace Voxelith.Demo;

internal readonly record struct SolarDay(DirectionalLight Sun, float Ambient, Vector3 Sky)
{
    internal static SolarDay At(double hours, float azimuth = 0)
    {
        float a = (float)((hours - 6) * Math.Tau / 24);
        var d = new Vector3(MathF.Cos(a), .86f * MathF.Sin(a), .51f * MathF.Sin(a));
        d = Vector3.Transform(d, Quaternion.CreateFromAxisAngle(Vector3.UnitY, azimuth));
        static float Ramp(float a, float b, float v)
        {
            float t = Math.Clamp((v - a) / (b - a), 0, 1);
            return t * t * (3 - 2 * t);
        }
        float twilight = Ramp(-.16f, .10f, d.Y), day = Ramp(.03f, .55f, d.Y);
        var warm = Vector3.Lerp(new(.85f, .20f, .07f), new(.99f, .42f, .17f), .5f + .5f * MathF.Cos(a));
        var sky = Vector3.Lerp(new(.005f, .009f, .023f), warm * .48f, twilight);
        return new(new(d, Vector3.Lerp(warm, new(1, .95f, .86f), day), .96f * Ramp(0, .27f, d.Y)),
            .025f + .08f * twilight + .15f * day, Vector3.Lerp(sky, new(.30f, .54f, .77f), day));
    }
}

internal sealed class SolarHut(byte ember) : ISectionGenerator
{
    public WorldBounds Bounds => new(-64, 64);
    internal static readonly Cell Shutter = new(7, 5, 0);
    public byte Sample(Cell p)
    {
        if (!Bounds.Contains(p.Y)) return 0;
        if (p.Y < 0) return DemoMaterials.Soil;
        if (p.Y == 0) return DemoMaterials.Grass;
        if (Math.Abs(p.X) <= 7 && Math.Abs(p.Z) <= 7 && p.Y <= 9)
        {
            if (p.Y == 9) return DemoMaterials.Slate;
            if (p == Shutter) return 0;
            if (p.Z == -7 && p.X is >= -4 and < -2 && p.Y is 4 or 5) return DemoMaterials.Slate; // Closed shutters on the north wall.
            if (Math.Abs(p.X) == 7 || Math.Abs(p.Z) == 7) return DemoMaterials.Bark;
            if (p == new Cell(-2, 1, -2)) return ember;
            if (p.Y == 1) return DemoMaterials.Stone;
        }
        if (p.X is >= -14 and <= -8 && Math.Abs(p.Z) <= 5 && p.Y == 8) return DemoMaterials.Slate;
        if (p.X is >= 24 and <= 26 && p.Z is >= 9 and <= 12 && p.Y <= 37) return DemoMaterials.Stone;
        int x = (p.X & 31) - 17, z = (p.Z & 31) - 16;
        if (x == 0 && z == 0 && p.Y <= 8) return DemoMaterials.Bark;
        if (Math.Abs(x) <= 2 && Math.Abs(z) <= 2 && p.Y is >= 7 and <= 11) return DemoMaterials.Leaves;
        return 0;
    }
}
