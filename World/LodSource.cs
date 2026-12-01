using System.Buffers;

namespace Voxelith.World;

internal sealed class LodSource : IDisposable
{
    private const int CacheBits = 12;
    private const int CacheSize = 1 << CacheBits;
    private readonly record struct ColumnKey(int X, int Z, bool Valid);

    private readonly Terrain terrain;
    private readonly ColumnKey[] keys = ArrayPool<ColumnKey>.Shared.Rent(CacheSize);
    private readonly GeneratedColumn[] columns = ArrayPool<GeneratedColumn>.Shared.Rent(CacheSize);
    private readonly Dictionary<(int X, int Z), Dictionary<int, MaterialHandle>>? changes;
    private readonly bool[]? editedCells;

    public LodSource(Terrain terrain, LodTile tile, ChunkEdits[] chunks)
    {
        this.terrain = terrain;
        Array.Clear(keys, 0, CacheSize);
        if (chunks.Length == 0)
            return;

        changes = [];
        editedCells = new bool[Terrain.ChunkSize * Terrain.ChunkSize];
        var origin = tile.Origin;
        foreach (var chunk in chunks)
        {
            var start = chunk.Coord.Origin;
            foreach (var edit in chunk.Voxels)
            {
                var cell = DecodeEdit(start, edit.Offset);
                var key = (cell.X, cell.Z);
                if (!changes.TryGetValue(key, out var column))
                    changes.Add(key, column = []);
                column.Add(cell.Y, edit.Material);

                // A changed column can expose an adjacent one, including at a tile boundary.
                Mark(cell.X, cell.Z);
                Mark(cell.X - 1, cell.Z);
                Mark(cell.X + 1, cell.Z);
                Mark(cell.X, cell.Z - 1);
                Mark(cell.X, cell.Z + 1);
            }
        }

        void Mark(int worldX, int worldZ)
        {
            int x = worldX - origin.X, z = worldZ - origin.Z;
            int width = tile.ChunkSpan * Terrain.ChunkSize;
            if ((uint)x < width && (uint)z < width)
                editedCells[z / tile.CellSize * Terrain.ChunkSize + x / tile.CellSize] = true;
        }
    }

    public bool NeedsExactSampling(int x, int z) => editedCells?[z * Terrain.ChunkSize + x] == true;

    public SourceColumn ColumnAt(int x, int z)
    {
        var generated = Sample(x, z);
        ulong solid = generated.Solid;
        var column = changes?.GetValueOrDefault((x, z));
        if (column != null)
        {
            foreach (var (y, material) in column)
            {
                ulong bit = 1UL << y;
                solid = material == VoxelMaterial.Air ? solid & ~bit : solid | bit;
            }
        }
        return new SourceColumn(generated, solid, column);
    }

    private GeneratedColumn Sample(int x, int z)
    {
        uint hash = unchecked((uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u);
        int index = (int)(hash >> (32 - CacheBits));
        ref var entry = ref keys[index];
        if (!entry.Valid || entry.X != x || entry.Z != z)
        {
            columns[index] = terrain.SampleColumn(x, z);
            entry = new ColumnKey(x, z, true);
        }
        return columns[index];
    }

    public void Dispose()
    {
        ArrayPool<ColumnKey>.Shared.Return(keys);
        ArrayPool<GeneratedColumn>.Shared.Return(columns);
    }

    public static Cell DecodeEdit(Cell chunkOrigin, int offset) => new(
        chunkOrigin.X + offset % Terrain.ChunkSize,
        offset / (Terrain.ChunkSize * Terrain.ChunkSize),
        chunkOrigin.Z + offset / Terrain.ChunkSize % Terrain.ChunkSize);
}

internal readonly record struct SourceColumn(GeneratedColumn Generated, ulong Solid, Dictionary<int, MaterialHandle>? Edits)
{
    public MaterialHandle MaterialAt(int y) =>
        Edits != null && Edits.TryGetValue(y, out var material) ? material : Generated.At(y);
}
