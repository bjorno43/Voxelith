global using Material = System.Byte;

using System.Numerics;

namespace Voxelith.World;

internal static class VoxelMaterial
{
    public const Material Air = 0;
}

internal readonly record struct MaterialDefinition(string Name, Vector3 Top, Vector3 Side, Vector3 Bottom, bool LandscapeTint = false)
{
    public MaterialDefinition(string name, Vector3 color, bool landscapeTint = false) : this(name, color, color, color, landscapeTint) { }
}

internal sealed class MaterialRegistry
{
    private readonly Dictionary<Material, MaterialDefinition> definitions = [];

    public MaterialRegistry Register(Material id, MaterialDefinition definition)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        definitions.Add(id, definition);
        return this;
    }

    public bool Contains(Material id) => id == VoxelMaterial.Air || definitions.ContainsKey(id);
    public string Name(Material id) => id == VoxelMaterial.Air ? "Air" : definitions[id].Name;

    public IReadOnlyDictionary<Material, MaterialDefinition> Entries => definitions;
}
