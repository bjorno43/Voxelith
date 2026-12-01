using System.Runtime.CompilerServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// One fixture owns one generator/seed/aggregation version. The retained array contains only value types.
internal sealed class VolumeGainCatalog(VolumeBrick[] bricks)
{
    internal readonly record struct Summary(VolumeGainProbes.Loss Parent, VolumeGainProbes.Loss Children,
        VolumeGainProbes.Loss Grandchildren)
    {
        public VolumeGainProbes.Loss At(int depth) => depth switch { 0 => Parent, 1 => Children, 2 => Grandchildren,
            _ => throw new ArgumentOutOfRangeException(nameof(depth)) };
    }

    private struct Slot(VolumeBrick brick)
    {
        public VolumeBrick Brick = brick;
        public long Revision;
        public bool Available;
        public Summary Value;
    }

    private readonly Slot[] slots = Array.ConvertAll(bricks, b => new Slot(b));
    public int PayloadBytes => slots.Length * Unsafe.SizeOf<Slot>();
    public long Revision(int slot) => slots[slot].Revision;
    public bool TryPublish(int slot, long revision, Summary value)
    {
        if (revision != slots[slot].Revision) return false;
        slots[slot].Value = value;
        slots[slot].Available = true;
        return true;
    }

    public int Invalidate(Cell edit)
    {
        int dirty = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            var b = slots[i].Brick;
            if (VolumeBrick.At(SectionCoord.FromCell(edit), b.Level) != b) continue;
            slots[i].Revision++;
            slots[i].Available = false;
            dirty++;
        }
        return dirty;
    }

    public Summary Get(int slot, Terrain terrain, VolumeGainGrids grids, out bool hit)
    {
        hit = slots[slot].Available;
        if (hit) return slots[slot].Value;
        long revision = Revision(slot);
        var value = Build(terrain, grids, slots[slot].Brick);
        if (!TryPublish(slot, revision, value)) throw new InvalidOperationException("Superseded in single-threaded experiment.");
        return value;
    }

    public static Summary Build(Terrain terrain, VolumeGainGrids grids, VolumeBrick b)
    {
        var readers = Enumerable.Range(0, 3).Select(depth => grids.Reader(cell =>
            VolumeBrick.At(SectionCoord.FromCell(cell), b.Level - depth))).ToArray();
        var loss = VolumeGainProbes.Measure(terrain, b, readers, evaluation: false);
        return new(loss[0], loss[1], loss[2]);
    }
}
