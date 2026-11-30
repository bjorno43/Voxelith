using System.Numerics;

namespace Voxelith.World;

internal readonly record struct Cell(int X, int Y, int Z)
{
    public static Cell operator +(Cell a, Cell b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public Vector3 Position => new(X, Y, Z);
}

internal readonly record struct ChunkCoord(int X, int Z)
{
    public static ChunkCoord FromCell(Cell cell) => new(cell.X >> Terrain.ChunkShift, cell.Z >> Terrain.ChunkShift);
    public Cell Origin => new(X << Terrain.ChunkShift, 0, Z << Terrain.ChunkShift);
    public ChunkCoord Offset(int x, int z) => new(X + x, Z + z);
}

internal readonly record struct ChunkNeighborhood(
    ChunkCoord Coord, Material[] Center, Material[]? West, Material[]? East, Material[]? North, Material[]? South, int Height) : IMeshingVolume
{
    public int Layers => Height;
    public bool IsSolid(int x, int y, int z) => Get(x, y, z) != VoxelMaterial.Air;
    public Material MaterialOnFace(int x, int y, int z, int direction) => Get(x, y, z);
    public Material Get(int x, int y, int z)
    {
        if ((uint)y >= Height)
            return VoxelMaterial.Air;
        var data = x < 0 ? West : x >= Terrain.ChunkSize ? East :
            z < 0 ? North : z >= Terrain.ChunkSize ? South : Center;
        return data == null ? VoxelMaterial.Air : data[Terrain.Offset(x, y, z)];
    }
}

internal sealed class Terrain
{
    public const int ChunkShift = 4;
    public const int ChunkSize = 1 << ChunkShift;
    public const int MaxHeight = 64;
    public int WorldHeight => generator.Height;
    private readonly Dictionary<ChunkCoord, Material[]> chunks = [];
    private readonly Dictionary<ChunkCoord, Dictionary<int, Material>> edits = [];
    private readonly ITerrainGenerator generator;
    private readonly bool retainUnloadedEdits;

    public Terrain(ITerrainGenerator generator, bool retainUnloadedEdits = false, ChunkEdits[]? savedEdits = null)
    {
        if (generator.Height is < 1 or > MaxHeight)
            throw new ArgumentOutOfRangeException(nameof(generator), "World height must be between 1 and 64.");
        this.generator = generator;
        this.retainUnloadedEdits = retainUnloadedEdits;
        if (savedEdits != null)
            foreach (var chunk in savedEdits)
                edits.Add(chunk.Coord, chunk.Voxels.ToDictionary(voxel => voxel.Offset, voxel => voxel.Material));
    }

    public long EditRevision { get; private set; }
    public int LoadedCount => chunks.Count;
    public bool IsLoaded(ChunkCoord coord) => chunks.ContainsKey(coord);
    public bool Unload(ChunkCoord coord) => chunks.Remove(coord);

    public Material[] GenerateChunk(ChunkCoord coord)
    {
        var data = new Material[ChunkSize * ChunkSize * WorldHeight];
        var origin = coord.Origin;
        for (int z = 0; z < ChunkSize; z++)
        for (int x = 0; x < ChunkSize; x++)
        {
            var column = SampleColumn(origin.X + x, origin.Z + z);
            ulong solid = column.Solid;
            while (solid != 0)
            {
                int y = BitOperations.TrailingZeroCount(solid);
                data[Offset(x, y, z)] = column.At(y);
                solid &= solid - 1;
            }
        }
        return data;
    }

    // A generated array belongs to the loading thread until publication. Loaded arrays
    // are then replaced on edits so worker snapshots can retain the previous version.
    public void Load(ChunkCoord coord, Material[] generated)
    {
        if (edits.TryGetValue(coord, out var changes))
            foreach (var (index, material) in changes)
                generated[index] = material;
        chunks.Add(coord, generated);
    }

    public ChunkNeighborhood Snapshot(ChunkCoord coord) => new(coord, chunks[coord],
        chunks.GetValueOrDefault(coord.Offset(-1, 0)), chunks.GetValueOrDefault(coord.Offset(1, 0)),
        chunks.GetValueOrDefault(coord.Offset(0, -1)), chunks.GetValueOrDefault(coord.Offset(0, 1)), WorldHeight);

    public Material Get(Cell cell) =>
        (uint)cell.Y < WorldHeight && chunks.TryGetValue(ChunkCoord.FromCell(cell), out var data) ?
            data[Offset(cell.X, cell.Y, cell.Z)] : VoxelMaterial.Air;

    public int Set(Cell cell, Material material, Span<ChunkCoord> affected)
    {
        var coord = ChunkCoord.FromCell(cell);
        if ((uint)cell.Y >= WorldHeight || !chunks.TryGetValue(coord, out var data))
            return 0;
        int index = Offset(cell.X, cell.Y, cell.Z);
        if (data[index] == material)
            return 0;

        if (retainUnloadedEdits)
        {
            RememberEdit(coord, cell, index, material);
            EditRevision++;
        }
        data = (Material[])data.Clone();
        data[index] = material;
        chunks[coord] = data;

        affected[0] = coord;
        int count = 1;
        foreach (var neighbor in HorizontalNeighbors)
        {
            var adjacent = ChunkCoord.FromCell(cell + neighbor);
            if (adjacent != coord && IsLoaded(adjacent))
                affected[count++] = adjacent;
        }
        return count;
    }

    // Called by the world thread. The resulting arrays may be serialized by a worker.
    public ChunkEdits[] CopyEdits() => edits.Select(chunk => CopyChunkEdits(chunk.Key, chunk.Value)).ToArray();

    public ChunkEdits[] CopyLodEdits(LodTile tile)
    {
        var snapshot = new List<ChunkEdits>();
        const int halo = 1;
        int span = tile.ChunkSpan + 2 * halo;
        if (span * span <= edits.Count)
        {
            var origin = tile.OriginChunk;
            for (int z = -halo; z < tile.ChunkSpan + halo; z++)
            for (int x = -halo; x < tile.ChunkSpan + halo; x++)
            {
                var coord = origin.Offset(x, z);
                if (edits.TryGetValue(coord, out var changes))
                    snapshot.Add(CopyChunkEdits(coord, changes));
            }
        }
        else
        {
            foreach (var (coord, changes) in edits)
                if (tile.DistanceInChunks(coord) <= halo)
                    snapshot.Add(CopyChunkEdits(coord, changes));
        }
        return snapshot.ToArray();
    }

    private static ChunkEdits CopyChunkEdits(ChunkCoord coord, Dictionary<int, Material> changes) =>
        new(coord.X, coord.Z, changes.Select(voxel => new VoxelEdit(voxel.Key, voxel.Value)).ToArray());

    private void RememberEdit(ChunkCoord coord, Cell cell, int index, Material material)
    {
        if (SampleColumn(cell.X, cell.Z).At(cell.Y) == material)
        {
            if (edits.TryGetValue(coord, out var changes) && changes.Remove(index) && changes.Count == 0)
                edits.Remove(coord);
            return;
        }

        if (!edits.TryGetValue(coord, out var chunkEdits))
            edits.Add(coord, chunkEdits = []);
        chunkEdits[index] = material;
    }

    internal GeneratedColumn SampleColumn(int x, int z) => generator.SampleColumn(x, z);
    internal int GeneratedHeight(int x, int z) => 63 - BitOperations.LeadingZeroCount(SampleColumn(x, z).Solid);

    public (Cell Hit, Cell? Previous)? Cast(Vector3 origin, Vector3 direction, float reach)
    {
        var cell = new Cell((int)MathF.Floor(origin.X), (int)MathF.Floor(origin.Y), (int)MathF.Floor(origin.Z));
        int x = Math.Sign(direction.X), y = Math.Sign(direction.Y), z = Math.Sign(direction.Z);
        var step = new Vector3(Interval(direction.X), Interval(direction.Y), Interval(direction.Z));
        var next = new Vector3(
            Boundary(origin.X, cell.X, x, step.X),
            Boundary(origin.Y, cell.Y, y, step.Y),
            Boundary(origin.Z, cell.Z, z, step.Z));

        Cell? previous = null;
        float distance = 0;
        while (distance <= reach)
        {
            if (Get(cell) != VoxelMaterial.Air)
                return (cell, previous);
            previous = cell;
            if (next.X <= next.Y && next.X <= next.Z)
            {
                distance = next.X;
                next.X += step.X;
                cell = cell with { X = cell.X + x };
            }
            else if (next.Y <= next.Z)
            {
                distance = next.Y;
                next.Y += step.Y;
                cell = cell with { Y = cell.Y + y };
            }
            else
            {
                distance = next.Z;
                next.Z += step.Z;
                cell = cell with { Z = cell.Z + z };
            }
        }
        return null;
    }

    private static float Interval(float direction) =>
        direction == 0 ? float.PositiveInfinity : MathF.Abs(1 / direction);

    private static float Boundary(float origin, int cell, int step, float interval) =>
        step > 0 ? (cell + 1 - origin) * interval :
        step < 0 ? (origin - cell) * interval : float.PositiveInfinity;

    internal static int Offset(int x, int y, int z) =>
        (y * ChunkSize + (z & (ChunkSize - 1))) * ChunkSize + (x & (ChunkSize - 1));

    private static readonly Cell[] HorizontalNeighbors = [new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)];
}
