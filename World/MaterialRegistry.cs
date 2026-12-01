global using Material = System.Byte;
global using MaterialHandle = System.UInt32;

using System.Collections.Frozen;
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
    private static readonly string[] Historical = ["voxelith:air", "voxelith:grass", "voxelith:soil", "voxelith:stone",
        "voxelith:slate", "voxelith:snow", "voxelith:bark", "voxelith:leaves", "voxelith:marker"];
    private static readonly MaterialDefinition Missing = new("Missing material", new Vector3(1, 0, 1));
    internal readonly record struct Entry(MaterialHandle Handle, string Key, MaterialDefinition Definition, bool IsMissing);

    private readonly FrozenDictionary<string, MaterialDefinition> installed;
    private readonly FrozenDictionary<string, MaterialHandle> handles;
    private readonly Entry[] entries;
    private readonly bool hasWorldPlaceholders;

    public MaterialRegistry(IEnumerable<KeyValuePair<string, MaterialDefinition>> definitions)
        : this(definitions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal), []) { }

    private MaterialRegistry(FrozenDictionary<string, MaterialDefinition> installed, IEnumerable<string> required)
    {
        this.installed = installed;
        if (installed.ContainsKey(Historical[0])) throw new ArgumentException("Air is reserved.");
        var extensions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in installed.Keys.Concat(required))
        {
            ValidateKey(key);
            if (Array.IndexOf(Historical, key) < 0) extensions.Add(key);
        }
        entries = Historical.Concat(extensions).Select((key, index) =>
        {
            if (index == 0) return new Entry(0, key, new("Air", Vector3.Zero), false);
            bool present = installed.TryGetValue(key, out var definition);
            return new Entry((uint)index, key, present ? definition : Missing, !present);
        }).ToArray();
        handles = entries.ToFrozenDictionary(e => e.Key, e => e.Handle, StringComparer.Ordinal);
        hasWorldPlaceholders = entries.Skip(Historical.Length).Any(e => e.IsMissing);
    }

    public MaterialRegistry ForWorld(string[] required) =>
        !hasWorldPlaceholders && required.All(handles.ContainsKey) ? this : new(installed, required);
    public bool Contains(MaterialHandle handle) => handle < entries.Length;
    public Entry this[MaterialHandle handle] => Contains(handle) ? entries[handle] :
        throw new InvalidDataException($"Unknown material handle {handle} in this session.");
    public MaterialHandle HandleOf(string key) => handles.TryGetValue(key, out var handle) ? handle :
        throw new InvalidDataException($"Unknown material key '{key}' in this session.");
    public string Name(MaterialHandle id) => this[id].Definition.Name;
    public IEnumerable<Entry> MissingMaterials => entries.Where(e => e.IsMissing);
    public IEnumerable<Entry> InteractiveEntries => entries.Take(Historical.Length).Skip(1);

    public static bool IsHistorical(MaterialHandle handle) => handle < Historical.Length;
    public static string HistoricalKey(MaterialHandle handle) => IsHistorical(handle) ? Historical[handle] :
        throw new InvalidDataException($"Legacy material {handle} needs an explicit compatibility map.");

    public Material InteractiveMaterial(MaterialHandle handle)
    {
        var entry = this[handle];
        if (!IsHistorical(handle) || entry.IsMissing)
            throw new InvalidDataException($"Material '{entry.Key}' needs the wide material path. M1 can preserve it in v3; interactive edits and rendering require installed historical materials.");
        return (Material)handle;
    }

    public static void ValidateKey(string? key)
    {
        if (key is { Length: > 0 and <= 255 })
        {
            bool colon = false, inSegment = false;
            foreach (char c in key)
            {
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-') inSegment = true;
                else if (inSegment && ((c == ':' && !colon) || (c == '/' && colon)))
                {
                    if (c == ':') colon = true;
                    inSegment = false;
                }
                else throw new InvalidDataException($"Invalid namespaced material key '{key}'.");
            }
            if (colon && inSegment) return;
        }
        throw new InvalidDataException("A material key requires a namespace and a path within 255 ASCII bytes.");
    }
}
