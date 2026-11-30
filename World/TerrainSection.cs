namespace Voxelith.World;

internal readonly record struct SectionCoord(int X, int Y, int Z)
{
    public static SectionCoord FromCell(Cell cell) =>
        new(cell.X >> Terrain.ChunkShift, cell.Y >> Terrain.ChunkShift, cell.Z >> Terrain.ChunkShift);

    public Cell Origin => new(X << Terrain.ChunkShift, Y << Terrain.ChunkShift, Z << Terrain.ChunkShift);
    public ChunkCoord Column => new(X, Z);
    public SectionCoord Offset(Cell direction) => new(X + direction.X, Y + direction.Y, Z + direction.Z);
    public static int Local(int coordinate) => coordinate & (Terrain.ChunkSize - 1);
    public static int Index(Cell cell) => Terrain.Offset(cell.X, Local(cell.Y), cell.Z);
}

internal readonly record struct WorldBounds(int MinY, int MaxYExclusive)
{
    public int FirstSectionY => MinY >> Terrain.ChunkShift;
    public int LastSectionY => (MaxYExclusive - 1) >> Terrain.ChunkShift;
    public int SectionCount => LastSectionY - FirstSectionY + 1;
    public bool Contains(int y) => y >= MinY && y < MaxYExclusive;
}

internal enum SectionState : byte { Unknown, Empty, Uniform, Mixed }

internal readonly record struct SectionStorageMetrics(int Empty, int Uniform, int Mixed, long VoxelPayloadBytes,
    long ResidentKeyValueBytes);

// Only the creator can write a mixed array. Published copies share it with worker snapshots.
internal readonly struct SectionData
{
    public const int Volume = Terrain.ChunkSize * Terrain.ChunkSize * Terrain.ChunkSize;
    private readonly Material[]? cells;
    private readonly Material uniform;
    public SectionState State { get; }
    public static SectionData Empty => new(VoxelMaterial.Air);

    private SectionData(Material material)
    {
        uniform = material;
        State = material == VoxelMaterial.Air ? SectionState.Empty : SectionState.Uniform;
    }

    private SectionData(Material[] cells)
    {
        this.cells = cells;
        State = SectionState.Mixed;
    }

    public Material Get(int index) => cells == null ? uniform : cells[index];

    public static SectionData TakeOwnership(Material[] cells) =>
        cells.AsSpan().ContainsAnyExcept(cells[0]) ? new(cells) : new(cells[0]);

    public SectionData WithEdit(int index, Material material)
    {
        var copy = cells == null ? new Material[Volume] : (Material[])cells.Clone();
        if (cells == null && uniform != VoxelMaterial.Air)
            Array.Fill(copy, uniform);
        copy[index] = material;
        return TakeOwnership(copy);
    }
}

internal readonly record struct SectionNeighborhood(SectionData Center, SectionData West, SectionData East,
    SectionData Below, SectionData Above, SectionData North, SectionData South) : IMeshingVolume
{
    private const int Size = Terrain.ChunkSize;
    public int Layers => Size;
    public bool IsSolid(int x, int y, int z) => MaterialOnFace(x, y, z, 0) != VoxelMaterial.Air;

    // A missing horizontal neighbor exposes the loaded edge, as in the legacy detail window.
    // The streamer remeshes that edge when the neighbor arrives or leaves.
    public Material MaterialOnFace(int x, int y, int z, int direction)
    {
        var data = x < 0 ? West : x >= Size ? East : y < 0 ? Below :
            y >= Size ? Above : z < 0 ? North : z >= Size ? South : Center;
        return data.Get(Terrain.Offset(x, SectionCoord.Local(y), z));
    }
}

internal static class DetailColumnMesh
{
    // Keep one publication per XZ column for the legacy renderer and quadtree.
    public static Vertex[] Build(SectionNeighborhood[] sections, int firstSectionY)
    {
        var vertices = new List<Vertex>();
        for (int i = 0; i < sections.Length; i++)
        {
            var section = sections[i];
            if (section.Center.State is SectionState.Empty or SectionState.Unknown)
                continue;
            int y = (firstSectionY + i) << Terrain.ChunkShift;
            Mesher.Append(section, vertices, y);
        }
        return vertices.ToArray();
    }
}
