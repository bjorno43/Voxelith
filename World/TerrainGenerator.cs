using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Voxelith.World;

internal interface ITerrainGenerator
{
    int Height { get; }

    // Sample absolute coordinates independently of chunk boundaries. Return voxels in [0, Height).
    // Calls with the same seed and coordinates must agree on every worker.
    GeneratedColumn SampleColumn(int x, int z);
}

internal interface ISectionGenerator
{
    WorldBounds Bounds { get; }
    Material Sample(Cell cell);
    MaterialHandle SampleHandle(Cell cell) => Sample(cell);

    bool TryUniformSlab(int minY, int maxYExclusive, out Material material)
    {
        material = VoxelMaterial.Air;
        return false;
    }

    bool TryUniformSlabHandle(int minY, int maxYExclusive, out uint handle)
    {
        bool known = TryUniformSlab(minY, maxYExclusive, out var historical);
        handle = historical;
        return known;
    }

    void SampleVerticalLine(int x, int z, int y, int stride, Span<Material> destination)
    {
        for (int i = 0; i < destination.Length; i++)
            destination[i] = Bounds.Contains(y + i * stride) ? Sample(new(x, y + i * stride, z)) : VoxelMaterial.Air;
    }

    SectionData GenerateSection(SectionCoord coord)
    {
        Span<uint> cells = stackalloc uint[SectionData.Volume];
        cells.Clear();
        var origin = coord.Origin;
        for (int y = 0; y < Terrain.ChunkSize; y++)
        {
            if (!Bounds.Contains(origin.Y + y))
                continue;
            for (int z = 0; z < Terrain.ChunkSize; z++)
            for (int x = 0; x < Terrain.ChunkSize; x++)
                cells[Terrain.Offset(x, y, z)] = SampleHandle(origin + new Cell(x, y, z));
        }
        return SectionData.Pack(cells);
    }
}

internal interface IByteSectionGenerator : ISectionGenerator { }

internal sealed class LegacySectionGenerator(ITerrainGenerator generator) : IByteSectionGenerator
{
    public ITerrainGenerator Generator => generator;
    public WorldBounds Bounds => new(0, generator.Height);
    public GeneratedColumn SampleColumn(int x, int z) => generator.SampleColumn(x, z);
    public Material Sample(Cell cell) => (uint)cell.Y < generator.Height ?
        SampleColumn(cell.X, cell.Z).At(cell.Y) : VoxelMaterial.Air;

    public bool TryUniformSlab(int minY, int maxYExclusive, out Material material)
    {
        material = VoxelMaterial.Air;
        return minY >= generator.Height || maxYExclusive <= 0;
    }

    public void SampleVerticalLine(int x, int z, int y, int stride, Span<Material> destination)
    {
        var column = SampleColumn(x, z);
        for (int i = 0; i < destination.Length; i++)
        {
            int height = y + i * stride;
            destination[i] = (uint)height < generator.Height ? column.At(height) : VoxelMaterial.Air;
        }
    }
    public SectionData GenerateSection(SectionCoord coord)
    {
        var origin = coord.Origin;
        Span<Material> cells = stackalloc Material[SectionData.Volume];
        cells.Clear();
        int layers = Math.Min(Terrain.ChunkSize, generator.Height - origin.Y);
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            var column = SampleColumn(origin.X + x, origin.Z + z);
            for (int y = 0; y < layers; y++)
                cells[Terrain.Offset(x, y, z)] = column.At(origin.Y + y);
        }
        return SectionData.Pack(cells);
    }

    public SectionData[] Generate(ChunkCoord coord)
    {
        var buffers = new Material[Bounds.SectionCount][];
        var origin = coord.Origin;
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            var column = SampleColumn(origin.X + x, origin.Z + z);
            ulong solid = column.Solid & GeneratedColumn.Below(Bounds.MaxYExclusive);
            while (solid != 0)
            {
                int y = System.Numerics.BitOperations.TrailingZeroCount(solid);
                var cells = buffers[y >> Terrain.ChunkShift] ??= new Material[SectionData.Volume];
                cells[Terrain.Offset(x, SectionCoord.Local(y), z)] = column.At(y);
                solid &= solid - 1;
            }
        }

        var result = new SectionData[buffers.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = buffers[i] is { } cells ? SectionData.Pack(cells) : SectionData.Empty;
        return result;
    }
}

[InlineArray(Terrain.MaxHeight)]
internal struct ColumnMaterials
{
    private Material value;
}

internal struct GeneratedColumn
{
    private ColumnMaterials materials;
    public ulong Solid { get; private set; }
    private bool layered;
    private int top, surfaceDepth;
    private Material surface, subsurface, baseMaterial;

    public static GeneratedColumn Layered(int top, Material surface, Material subsurface, Material baseMaterial, int surfaceDepth = 3) =>
        new() { layered = true, top = top, surface = surface, subsurface = subsurface, baseMaterial = baseMaterial,
            surfaceDepth = surfaceDepth, Solid = Below(top + 1) };

    public void Set(int y, Material material)
    {
        if (layered)
        {
            for (int level = 0; level <= top; level++)
                materials[level] = At(level);
            layered = false;
        }
        materials[y] = material;
        ulong bit = 1UL << y;
        Solid = material == VoxelMaterial.Air ? Solid & ~bit : Solid | bit;
    }

    public readonly Material At(int y) => layered
        ? y > top ? VoxelMaterial.Air : y == top ? surface : y >= top - surfaceDepth ? subsurface : baseMaterial
        : materials[y];

    public static ulong Below(int y) => y >= 64 ? ulong.MaxValue : (1UL << Math.Max(0, y)) - 1;
}

[method: JsonConstructor]
internal readonly record struct WorldDefinition(int Seed, string GeneratorId, int GeneratorVersion);

internal sealed class GeneratorRegistry
{
    private readonly Dictionary<(string Id, int Version), Func<int, ISectionGenerator>> factories = [];

    public GeneratorRegistry Register(string id, int version, Func<int, ITerrainGenerator> factory)
        => RegisterSections(id, version, seed => new LegacySectionGenerator(factory(seed)));

    public GeneratorRegistry RegisterSections(string id, int version, Func<int, ISectionGenerator> factory)
    {
        factories.Add((id, version), factory);
        return this;
    }

    public ITerrainGenerator Create(WorldDefinition definition) =>
        CreateSections(definition) is LegacySectionGenerator legacy ? legacy.Generator
            : throw new InvalidOperationException("This generator requires section streaming.");

    public ISectionGenerator CreateSections(WorldDefinition definition) =>
        factories.TryGetValue((definition.GeneratorId, definition.GeneratorVersion), out var factory)
            ? factory(definition.Seed)
            : throw new InvalidDataException($"Unsupported terrain generator '{definition.GeneratorId}' version {definition.GeneratorVersion}.");
}
