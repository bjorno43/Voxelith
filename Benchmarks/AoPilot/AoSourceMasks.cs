using System.Diagnostics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Optional ground-truth occupancy for the bounded near-field experiment only.
internal sealed class AoSourceMasks
{
    private readonly ulong[][] blocks;
    internal double BuildMs { get; }
    internal int PayloadBytes => blocks.Length * 64 * sizeof(ulong);

    internal AoSourceMasks(Terrain world)
    {
        long start = Stopwatch.GetTimestamp();
        blocks = new ulong[32][];
        for (int y = 0; y < 2; y++)
        for (int z = -2; z < 2; z++)
        for (int x = -2; x < 2; x++)
        {
            var coord = new SectionCoord(x, y, z);
            var data = world.GenerateSection(coord);
            var bits = new ulong[64];
            for (int i = 0; i < 4096; i++)
                if (data.Get(i) != 0) bits[i >> 6] |= 1UL << (i & 63);
            blocks[AoScene.Index(coord)] = bits;
        }
        BuildMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    internal AoSourceMasks(AoSourceMasks previous, Cell edit, bool solid)
    {
        BuildMs = previous.BuildMs;
        blocks = (ulong[][])previous.blocks.Clone();
        int section = AoScene.Index(SectionCoord.FromCell(edit));
        int index = SectionCoord.Index(edit);
        var bits = (ulong[])blocks[section].Clone();
        ulong bit = 1UL << (index & 63);
        if (solid) bits[index >> 6] |= bit;
        else bits[index >> 6] &= ~bit;
        blocks[section] = bits;
    }

    internal bool Solid(SectionCoord section, Cell cell)
    {
        int index = SectionCoord.Index(cell);
        return (blocks[AoScene.Index(section)][index >> 6] & (1UL << (index & 63))) != 0;
    }
}
