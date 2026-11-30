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

// Section-native generators are usable by detail storage without the legacy LOD or v1 save path.
internal interface ISectionGenerator
{
    WorldBounds Bounds { get; }
    Material Sample(Cell cell);
}

internal sealed class LegacySectionGenerator(ITerrainGenerator generator) : ISectionGenerator
{
    public WorldBounds Bounds => new(0, generator.Height);
    public GeneratedColumn SampleColumn(int x, int z) => generator.SampleColumn(x, z);
    public Material Sample(Cell cell) => SampleColumn(cell.X, cell.Z).At(cell.Y);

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
            result[i] = buffers[i] is { } cells ? SectionData.TakeOwnership(cells) : SectionData.Empty;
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
    private readonly Dictionary<(string Id, int Version), Func<int, ITerrainGenerator>> factories = [];

    public GeneratorRegistry Register(string id, int version, Func<int, ITerrainGenerator> factory)
    {
        factories.Add((id, version), factory);
        return this;
    }

    public ITerrainGenerator Create(WorldDefinition definition) =>
        factories.TryGetValue((definition.GeneratorId, definition.GeneratorVersion), out var factory)
            ? factory(definition.Seed)
            : throw new InvalidDataException($"Unsupported terrain generator '{definition.GeneratorId}' version {definition.GeneratorVersion}.");
}
