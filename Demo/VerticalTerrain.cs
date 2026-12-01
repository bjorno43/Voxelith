using System.Numerics;
using Voxelith.World;

namespace Voxelith.Demo;

internal sealed class VerticalTerrain(int seed, bool tall = false) : IByteSectionGenerator
{
    public static readonly Vector3 Spawn = new(1, 326, 15);
    public WorldBounds Bounds { get; } = tall ? new(-32768, 32768) : new(-1024, 3072);

    private readonly record struct Column(int Summit, int Shelf, bool HasShelf, float CaveCenter, float CaveWidth,
        float LowerCaveCenter, float LowerCaveWidth, int PlatformX, int PlatformZ);

    public Material Sample(Cell cell) => Bounds.Contains(cell.Y) ? Sample(Profile(cell.X, cell.Z), cell.Y) :
        VoxelMaterial.Air;

    public bool TryUniformSlab(int minY, int maxYExclusive, out Material material)
    {
        material = maxYExclusive <= -272 && minY >= Bounds.MinY ? DemoMaterials.Slate : VoxelMaterial.Air;
        return minY >= 352 || material == DemoMaterials.Slate;
    }

    public void SampleVerticalLine(int x, int z, int y, int stride, Span<Material> destination)
    {
        var profile = Profile(x, z);
        for (int i = 0; i < destination.Length; i++)
        {
            int height = y + i * stride;
            destination[i] = Bounds.Contains(height) ? Sample(profile, height) : VoxelMaterial.Air;
        }
    }

    public SectionData GenerateSection(SectionCoord coord)
    {
        var origin = coord.Origin;
        if (origin.Y >= 352)
            return SectionData.Empty;
        if (origin.Y + Terrain.ChunkSize <= -272 && origin.Y >= Bounds.MinY)
            return SectionData.Filled(DemoMaterials.Slate);

        Span<Material> cells = stackalloc Material[SectionData.Volume];
        cells.Clear();
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            var profile = Profile(origin.X + x, origin.Z + z);
            for (int y = 0; y < Terrain.ChunkSize; y++)
                if (Bounds.Contains(origin.Y + y))
                    cells[Terrain.Offset(x, y, z)] = Sample(profile, origin.Y + y);
        }
        return SectionData.Pack(cells);
    }

    private Column Profile(int x, int z)
    {
        float phase = (seed & 2047) * .014f;
        float winding = MathF.Sin(z * .023f + phase);
        float ridge = 1 - MathF.Abs(MathF.Sin(x * .018f + .72f * winding + phase));
        int summit = 23 + (int)(243 * ridge * ridge + 18 * MathF.Sin(z * .034f - phase) +
            11 * MathF.Sin(x * .092f - z * .063f));
        int shelf = 142 + (int)(16 * winding);
        float tunnelX = MathF.Sin(x * .062f + .77f * winding);
        float tunnelZ = MathF.Sin(z * .057f + .8f * MathF.Sin(x * .024f + phase));
        return new(summit, shelf, ridge is > .54f and < .81f,
            -104 + 19 * winding, 1 - Square(tunnelX * 3.9f),
            -223 + 22 * MathF.Sin(x * .033f - phase), 1 - Square(tunnelZ * 4.1f),
            ((x + 64) & 127) - 64, ((z + 72) & 127) - 64);
    }

    private static Material Sample(Column column, int y)
    {
        int x = Math.Abs(column.PlatformX), z = Math.Abs(column.PlatformZ);
        if (y is >= 319 and <= 321 && x <= 9 && z <= 5 ||
            y is >= 313 and < 319 && x + z + (319 - y) <= 10 ||
            y is >= 322 and <= 332 && x is >= 7 and <= 9 && z is >= 3 and <= 5)
            return DemoMaterials.Slate;

        bool shelf = column.HasShelf && y >= column.Shelf && y <= column.Shelf + 6;
        if (!shelf && y > column.Summit)
            return VoxelMaterial.Air;
        if (Square((y - column.CaveCenter) / 10) < column.CaveWidth ||
            Square((y - column.LowerCaveCenter) / 8) < column.LowerCaveWidth)
            return VoxelMaterial.Air;
        if (y == column.Summit)
            return y >= 194 ? DemoMaterials.Snow : y < 70 ? DemoMaterials.Grass : DemoMaterials.Stone;
        return y < -64 || shelf ? DemoMaterials.Slate : DemoMaterials.Stone;
    }

    private static float Square(float value) => value * value;
}
