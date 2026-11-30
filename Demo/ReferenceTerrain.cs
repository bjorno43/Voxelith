using Voxelith.World;

namespace Voxelith.Demo;

internal abstract class LayeredTerrain : ITerrainGenerator
{
    public const int ReferenceHeight = 48;
    public int Height => ReferenceHeight;
    public abstract int HeightAt(int x, int z);
    public GeneratedColumn SampleColumn(int x, int z) => GeneratedColumn.Layered(
        Math.Clamp(HeightAt(x, z), 0, Height - 1), DemoMaterials.Grass, DemoMaterials.Soil, DemoMaterials.Stone);
}

internal sealed class FlatTerrain(int seed) : LayeredTerrain
{
    public override int HeightAt(int x, int z) => 18 + (seed & 7);
}

internal sealed class Hills(int seed) : LayeredTerrain
{
    public override int HeightAt(int x, int z)
    {
        float broad = Noise(x / 34f, z / 34f);
        float detail = Noise(x / 11f + 30, z / 11f - 30);
        return 10 + (int)(broad * 23 + detail * 7);
    }

    private float Noise(float x, float z)
    {
        int left = (int)MathF.Floor(x);
        int near = (int)MathF.Floor(z);
        float u = Smooth(x - left);
        float v = Smooth(z - near);
        return float.Lerp(
            float.Lerp(Hash(left, near), Hash(left + 1, near), u),
            float.Lerp(Hash(left, near + 1), Hash(left + 1, near + 1), u), v);
    }

    private float Hash(int x, int z)
    {
        uint bits = unchecked((uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u ^ (uint)seed);
        bits = unchecked((bits ^ (bits >> 16)) * 0x7feb352du);
        bits = unchecked((bits ^ (bits >> 15)) * 0x846ca68bu);
        return ((bits ^ (bits >> 16)) >> 8) / 16777215f;
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);
}

