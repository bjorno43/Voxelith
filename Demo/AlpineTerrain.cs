using Voxelith.World;

namespace Voxelith.Demo;

internal sealed class AlpineTerrain(int seed) : ITerrainGenerator
{
    private const int TreeSpacing = 13;
    public int Height => 64;
    private float SeedOffset => (seed & 1023) * .013f;

    public GeneratedColumn SampleColumn(int x, int z)
    {
        var column = new GeneratedColumn();
        int top = Surface(x, z);
        float ridge = Ridge(x, z);
        float alongRidge = MathF.Sin(z * .041f + SeedOffset + x * .017f);

        // A shelf follows the cliff, attached to the higher part of the ridge.
        int shelf = 39 + (int)(4 * alongRidge);
        int shelfTop = shelf + 4 + (int)(3 * ridge);
        bool hasShelf = ridge > .55f && ridge < .86f && alongRidge > -.12f;

        // Two winding tube families intersect at different depths. One can daylight into a valley.
        float tunnelX = MathF.Sin(x * .083f + .8f * MathF.Sin(z * .047f) + SeedOffset);
        float tunnelZ = MathF.Sin(z * .07f + .9f * MathF.Sin(x * .033f) - SeedOffset);
        float tunnelY1 = 12 + 6 * MathF.Sin(z * .026f + SeedOffset);
        float tunnelY2 = 21 + 7 * MathF.Sin(x * .038f - SeedOffset);
        float caveWidth1 = 1 - Square(tunnelX * 4.1f);
        float caveWidth2 = 1 - Square(tunnelZ * 4.4f);

        int limit = hasShelf ? Math.Max(top, shelfTop) : top;
        for (int y = 0; y <= limit; y++)
        {
            bool shelfRock = hasShelf && y >= shelf && y <= shelfTop;
            if ((!shelfRock && y > top) || (y > 2 && (Square((y - tunnelY1) / 3.4f) < caveWidth1 ||
                Square((y - tunnelY2) / 4.2f) < caveWidth2)))
                continue;

            Material rock = (y + (int)(alongRidge * 4)) % 13 < 5 ? DemoMaterials.Slate : DemoMaterials.Stone;
            Material material = shelfRock ? rock : y == top ? SurfaceMaterial(top, ridge) :
                y >= top - 2 && top < 39 && ridge < .68f ? DemoMaterials.Soil : rock;
            column.Set(y, material);
        }

        AddTrees(x, z, ref column);
        return column;
    }

    private int Surface(int x, int z)
    {
        float ridge = Ridge(x, z);
        float flank = Math.Clamp((ridge - .38f) / .36f, 0, 1);
        float ridgeDetail = MathF.Sin(x * .111f + z * .068f + SeedOffset) * 2.7f;
        float foothills = 5 * MathF.Sin(z * .018f - x * .029f) + 4 * MathF.Sin(x * .037f + z * .027f);
        return Math.Clamp(12 + (int)(flank * flank * 36 + foothills + ridgeDetail), 4, 58);
    }

    private float Ridge(int x, int z) => 1 - MathF.Abs(MathF.Sin(x * .027f +
        .80f * MathF.Sin(z * .022f + SeedOffset) + .44f * MathF.Sin((x + (float)z) * .016f)));

    private static Material SurfaceMaterial(int height, float ridge) => height >= 47 ? DemoMaterials.Snow :
        height >= 37 || ridge > .72f ? DemoMaterials.Stone : height <= 8 ? DemoMaterials.Soil : DemoMaterials.Grass;

    private void AddTrees(int worldX, int worldZ, ref GeneratedColumn column)
    {
        int regionX = FloorDiv(worldX, TreeSpacing), regionZ = FloorDiv(worldZ, TreeSpacing);
        for (int z = regionZ - 1; z <= regionZ + 1; z++)
        for (int x = regionX - 1; x <= regionX + 1; x++)
        {
            uint hash = Hash(x, z);
            if ((hash & 3) == 0)
                continue;
            int treeX = x * TreeSpacing + (int)(hash >> 4 & 7) + 2;
            int treeZ = z * TreeSpacing + (int)(hash >> 8 & 7) + 2;
            int dx = worldX - treeX, dz = worldZ - treeZ;
            if (Math.Abs(dx) > 4 || Math.Abs(dz) > 4)
                continue;

            int ground = Surface(treeX, treeZ);
            if (ground is < 14 or > 34 || SurfaceMaterial(ground, Ridge(treeX, treeZ)) != DemoMaterials.Grass ||
                Math.Abs(Surface(treeX + 2, treeZ) - ground) > 2 || Math.Abs(Surface(treeX, treeZ + 2) - ground) > 2)
                continue;

            int crown = ground + 7 + (int)(hash >> 12 & 3);
            // Branches spread along one axis and step upwards from the trunk.
            int arm = (hash & 16) == 0 ? dx : dz;
            int across = (hash & 16) == 0 ? dz : dx;
            for (int y = crown - 4; y <= crown + 3; y++)
            {
                int dy = y - crown;
                int shifted = Math.Abs(arm) - 2;
                bool leaves = dx * dx + dz * dz + 3 * dy * dy <= 13 ||
                    shifted * shifted + across * across + 2 * (dy + 1) * (dy + 1) <= 5;
                if (leaves && column.At(y) == VoxelMaterial.Air)
                    column.Set(y, DemoMaterials.Leaves);
            }
            if (dx == 0 && dz == 0)
                for (int y = ground + 1; y <= crown; y++)
                    column.Set(y, DemoMaterials.Bark);
            if (across == 0 && Math.Abs(arm) is 1 or 2)
            {
                int y = crown - 4 + Math.Abs(arm);
                if (column.At(y) is VoxelMaterial.Air or DemoMaterials.Leaves)
                    column.Set(y, DemoMaterials.Bark);
                // Keep the stepped branch connected by a vertical voxel.
                if (column.At(y - 1) is VoxelMaterial.Air or DemoMaterials.Leaves)
                    column.Set(y - 1, DemoMaterials.Bark);
            }
        }
    }

    private uint Hash(int x, int z)
    {
        uint h = unchecked((uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u ^ (uint)seed);
        h = unchecked((h ^ (h >> 16)) * 0x7feb352du);
        return h ^ (h >> 15);
    }

    private static int FloorDiv(int value, int divisor) => value / divisor - (value % divisor < 0 ? 1 : 0);
    private static float Square(float value) => value * value;
}
