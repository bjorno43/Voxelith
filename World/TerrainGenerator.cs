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
