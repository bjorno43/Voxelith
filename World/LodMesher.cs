using System.Numerics;

namespace Voxelith.World;

internal readonly record struct LodVolume(bool[] Occupancy, Material[] Materials, int Layers, int Width) : IMeshingVolume
{
    public bool IsSolid(int x, int y, int z) =>
        (uint)x < Width && (uint)y < Layers && (uint)z < Width &&
        Occupancy[Terrain.Offset(x, y, z)];

    public Material MaterialOnFace(int x, int y, int z, int direction) =>
        Materials[Terrain.Offset(x, y, z) * Mesher.DirectionCount + direction];
}

internal static class LodMesher
{
    private const int Size = Terrain.ChunkSize;
    private const int MaterialIdCount = byte.MaxValue + 1;

    internal ref struct MaterialVotes
    {
        private readonly Span<int> counts;
        private readonly Span<byte> ids;
        private int used;

        public MaterialVotes(Span<int> counts, Span<byte> ids)
        {
            this.counts = counts;
            this.ids = ids;
        }

        public void Add(Material material)
        {
            byte id = (byte)material;
            if (counts[id]++ == 0)
                ids[used++] = id;
        }

        public Material Winner()
        {
            int bestCount = 0;
            byte bestId = 0;
            foreach (byte id in ids[..used])
            {
                int count = counts[id];
                if (count > bestCount || (count == bestCount && id < bestId))
                {
                    bestCount = count;
                    bestId = id;
                }
            }
            return (Material)bestId;
        }

        public void Reset()
        {
            foreach (byte id in ids[..used])
                counts[id] = 0;
            used = 0;
        }
    }

    public static Vertex[] Build(Terrain terrain, LodTile tile, ChunkEdits[] edits)
    {
        // Boundary faces remain available for neighbors with different occupancy or resolution.
        var mesh = Mesher.Build(Downsample(terrain, tile, edits));
        uint lod = (uint)tile.SamplingLevel << Vertex.LodShift;
        var verticalOrigin = new Vector3(0, tile.BottomY(terrain.WorldHeight), 0);
        for (int i = 0; i < mesh.Length; i++)
        {
            var vertex = mesh[i];
            mesh[i] = new Vertex(vertex.Position * tile.CellSize + verticalOrigin, vertex.Surface | lod);
        }
        return mesh;
    }

    internal static LodVolume Downsample(Terrain terrain, LodTile tile, ChunkEdits[] edits)
    {
        using var source = new LodSource(terrain, tile, edits);
        int height = terrain.WorldHeight;
        var (occupied, representative) = AggregateOccupancy(source, tile, height);
        int layers = (tile.TopY(height) - tile.BottomY(height)) / tile.CellSize;
        var materials = new Material[occupied.Length * Mesher.DirectionCount];
        int width = tile.WidthInCells;
        var volume = new LodVolume(occupied, materials, layers, width);
        Span<int> counts = stackalloc int[2 * MaterialIdCount];
        Span<byte> ids = stackalloc byte[2 * MaterialIdCount];
        counts.Clear();
        var exposedVotes = new MaterialVotes(counts[..MaterialIdCount], ids[..MaterialIdCount]);
        var fallbackVotes = new MaterialVotes(counts[MaterialIdCount..], ids[MaterialIdCount..]);
        var origin = tile.Origin;
        int step = tile.CellSize;
        for (int y = 0; y < layers; y++)
        for (int z = 0; z < width; z++)
        for (int x = 0; x < width; x++)
        {
            if (!volume.IsSolid(x, y, z))
                continue;

            int sampleStep = source.NeedsExactSampling(x, z) ? 1 : Math.Max(1, step / 4);
            var start = new Cell(origin.X + x * step, tile.BottomY(height) + y * step, origin.Z + z * step);
            for (int direction = 0; direction < Mesher.DirectionCount; direction++)
            {
                var normal = Mesher.FaceNormal(direction);
                if (volume.IsSolid(x + normal.X, y + normal.Y, z + normal.Z))
                    continue;

                Material material = SurfaceMaterial(source, start, normal, step, sampleStep, height, representative[Terrain.Offset(x, y, z)],
                    ref exposedVotes, ref fallbackVotes);
                materials[Terrain.Offset(x, y, z) * Mesher.DirectionCount + direction] = material;
                exposedVotes.Reset();
                fallbackVotes.Reset();
            }
        }
        return volume;
    }

    private static (bool[] Occupied, Material[] Representative) AggregateOccupancy(LodSource source, LodTile tile, int height)
    {
        int step = tile.CellSize;
        int bottom = tile.BottomY(height);
        int layers = (tile.TopY(height) - bottom) / step;
        var origin = tile.Origin;
        var counts = new int[Size * Size * layers];
        var representative = new Material[counts.Length];
        Span<ulong> bands = stackalloc ulong[layers];
        for (int y = 0; y < layers; y++)
        {
            int low = bottom + y * step;
            bands[y] = HeightMask(low, low + step, height);
        }
        int width = tile.WidthInCells;
        for (int z = 0; z < width; z++)
        for (int x = 0; x < width; x++)
        {
            int stride = source.NeedsExactSampling(x, z) ? 1 : Math.Max(1, step / 4);
            int weight = stride * stride;
            for (int dz = stride / 2; dz < step; dz += stride)
            for (int dx = stride / 2; dx < step; dx += stride)
            {
                var column = source.ColumnAt(origin.X + x * step + dx, origin.Z + z * step + dz);
                for (int y = 0; y < layers; y++)
                {
                    ulong band = column.Solid & bands[y];
                    if (band == 0)
                        continue;

                    int i = Terrain.Offset(x, y, z);
                    counts[i] += BitOperations.PopCount(band) * weight;
                    if (representative[i] == VoxelMaterial.Air)
                        representative[i] = column.MaterialAt(BitOperations.TrailingZeroCount(band));
                }
            }
        }

        var occupied = new bool[counts.Length];
        for (int y = 0; y < layers; y++)
        {
            int low = bottom + y * step;
            int capacity = step * step * (low + step - Math.Max(0, low));
            for (int z = 0; z < width; z++)
            for (int x = 0; x < width; x++)
            {
                int i = Terrain.Offset(x, y, z);
                occupied[i] = counts[i] * 2 >= capacity;
            }
        }
        return (occupied, representative);
    }

    private static Material SurfaceMaterial(LodSource source, Cell start, Cell normal, int size, int stride,
        int height, Material representative, ref MaterialVotes exposed, ref MaterialVotes fallback)
    {
        if (normal.Y != 0)
            VoteVertical(source, start, normal.Y, size, stride, height, ref exposed, ref fallback);
        else
            VoteHorizontal(source, start, normal, size, stride, height, ref exposed, ref fallback);

        Material winner = exposed.Winner();
        if (winner == VoxelMaterial.Air)
            winner = fallback.Winner();
        return winner == VoxelMaterial.Air ? representative : winner;
    }

    private static void VoteVertical(LodSource source, Cell start, int facing, int size, int stride, int height,
        ref MaterialVotes exposed, ref MaterialVotes fallback)
    {
        int plane = Math.Clamp(facing > 0 ? start.Y + size - 1 : start.Y, 0, height - 1);
        ulong interior = HeightMask(start.Y, start.Y + size, height);
        // Rounding occupancy can put the coarse plane on either side of its real surface.
        ulong search = HeightMask(start.Y - size, start.Y + 2 * size, height);
        for (int z = stride / 2; z < size; z += stride)
        for (int x = stride / 2; x < size; x += stride)
        {
            var column = source.ColumnAt(start.X + x, start.Z + z);
            ulong faces = column.Solid & ~(facing > 0 ? column.Solid >> 1 : column.Solid << 1);
            int surface = Nearest(faces & search, plane, facing > 0);
            if (surface >= 0)
                exposed.Add(column.MaterialAt(surface));
            else
            {
                int solid = Nearest(column.Solid & interior, plane, facing > 0);
                if (solid >= 0)
                    fallback.Add(column.MaterialAt(solid));
            }
        }
    }

    private static void VoteHorizontal(LodSource source, Cell start, Cell normal, int size, int stride, int height,
        ref MaterialVotes exposed, ref MaterialVotes fallback)
    {
        ulong band = HeightMask(start.Y, start.Y + size, height);
        bool alongX = normal.X != 0;
        int facing = alongX ? normal.X : normal.Z;
        for (int tangent = stride / 2; tangent < size; tangent += stride)
        {
            ulong missingExposure = band, missingFallback = band;
            for (int depth = 0; depth < size && missingExposure != 0; depth += stride)
            {
                // Visit the same sample lattice as the occupancy pass, front to back.
                int offset = facing > 0 ? size - stride + stride / 2 - depth : stride / 2 + depth;
                int x = start.X + (alongX ? offset : tangent);
                int z = start.Z + (alongX ? tangent : offset);
                var column = source.ColumnAt(x, z);
                ulong candidates = column.Solid & missingExposure;
                if (candidates == 0)
                    continue;

                var neighbor = source.ColumnAt(x + normal.X, z + normal.Z);
                ulong visible = candidates & ~neighbor.Solid;
                AddVotes(column, visible, ref exposed);
                AddVotes(column, column.Solid & missingFallback, ref fallback);
                missingExposure &= ~visible;
                missingFallback &= ~column.Solid;
            }
        }
    }

    private static void AddVotes(SourceColumn column, ulong mask, ref MaterialVotes votes)
    {
        while (mask != 0)
        {
            int y = BitOperations.TrailingZeroCount(mask);
            votes.Add(column.MaterialAt(y));
            mask &= mask - 1;
        }
    }

    private static ulong HeightMask(int low, int high, int height) =>
        GeneratedColumn.Below(Math.Clamp(high, 0, height)) & ~GeneratedColumn.Below(Math.Clamp(low, 0, height));

    private static int Nearest(ulong mask, int y, bool preferAbove)
    {
        if (mask == 0)
            return -1;
        ulong below = mask & ((1UL << y) - 1);
        ulong above = mask & ~((1UL << y) - 1);
        int lower = 63 - BitOperations.LeadingZeroCount(below);
        int upper = BitOperations.TrailingZeroCount(above);
        if (lower < 0)
            return upper;
        if (upper == 64)
            return lower;
        return upper - y < y - lower || (preferAbove && upper - y == y - lower) ? upper : lower;
    }

}
