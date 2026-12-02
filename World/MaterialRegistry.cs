global using Material = System.Byte;
global using MaterialHandle = System.UInt32;

using System.Collections.Frozen;
using System.Numerics;

namespace Voxelith.World;

internal static class VoxelMaterial
{
    public const Material Air = 0;
}

// Face order matches the mesher. Null selects the existing solid face color.
internal sealed record FaceTextures(string? East = null, string? West = null, string? Top = null,
    string? Bottom = null, string? South = null, string? North = null)
{
    public string? this[int face] => face switch
    {
        0 => East, 1 => West, 2 => Top, 3 => Bottom, 4 => South, 5 => North,
        _ => throw new ArgumentOutOfRangeException(nameof(face))
    };
    public static FaceTextures All(string key) => new(key, key, key, key, key, key);
}

internal readonly record struct MaterialDefinition(string Name, Vector3 Top, Vector3 Side, Vector3 Bottom, bool LandscapeTint = false, FaceTextures? Textures = null)
{
    public Vector3 Emission { get; init; }

    public MaterialDefinition(string name, Vector3 color, bool landscapeTint = false, FaceTextures? textures = null)
        : this(name, color, color, color, landscapeTint, textures) { }
}

internal sealed class MaterialRegistry
{
    private static readonly string[] Historical = ["voxelith:air", "voxelith:grass", "voxelith:soil", "voxelith:stone",
        "voxelith:slate", "voxelith:snow", "voxelith:bark", "voxelith:leaves", "voxelith:marker"];
    private static readonly MaterialDefinition Missing = new("Missing material", new Vector3(1, 0, 1));
    internal readonly record struct Entry(MaterialHandle Handle, string Key, MaterialDefinition Definition, bool IsMissing, uint GpuSlot);

    private readonly FrozenDictionary<string, MaterialDefinition> installed;
    private readonly FrozenDictionary<string, MaterialHandle> handles;
    private readonly Entry[] entries;
    public int RenderSlotCount { get; }
    public ReadOnlySpan<Entry> Entries => entries;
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
        uint nextSlot = 1;
        uint? missingSlot = null;
        entries = Historical.Concat(extensions).Select((key, index) =>
        {
            if (index == 0) return new Entry(0, key, new("Air", Vector3.Zero), false, 0);
            bool present = installed.TryGetValue(key, out var definition);
            if (present && !(definition.Emission.X is >= 0 and <= 10000 &&
                definition.Emission.Y is >= 0 and <= 10000 && definition.Emission.Z is >= 0 and <= 10000))
                throw new InvalidDataException($"Invalid linear emission for {key}.");
            if (present && definition.Textures is { } textures)
                for (int face = 0; face < 6; face++)
                    if (textures[face] is { } asset) ValidateKey(asset);
            uint slot = present ? nextSlot++ : (missingSlot ??= nextSlot++);
            return new Entry((uint)index, key, present ? definition : Missing, !present, slot);
        }).ToArray();
        RenderSlotCount = checked((int)nextSlot);
        handles = entries.ToFrozenDictionary(e => e.Key, e => e.Handle, StringComparer.Ordinal);
        hasWorldPlaceholders = entries.Skip(Historical.Length).Any(e => e.IsMissing);
    }

    public MaterialRegistry ForWorld(string[] required) =>
        !hasWorldPlaceholders && required.All(handles.ContainsKey) ? this : new(installed, required);
    public int Count => entries.Length;
    public bool Contains(MaterialHandle handle) => handle < entries.Length;
    public Entry this[MaterialHandle handle] => Contains(handle) ? entries[handle] :
        throw new InvalidDataException($"Unknown material handle {handle} in this session.");
    public MaterialHandle HandleOf(string key) => handles.TryGetValue(key, out var handle) ? handle :
        throw new InvalidDataException($"Unknown material key '{key}' in this session.");
    public string Name(MaterialHandle id) => this[id].Definition.Name;
    public IEnumerable<Entry> MissingMaterials => entries.Where(e => e.IsMissing);
    public IEnumerable<Entry> InteractiveEntries => entries.Skip(1);

    public static bool IsHistorical(MaterialHandle handle) => handle < Historical.Length;
    public static string HistoricalKey(MaterialHandle handle) => IsHistorical(handle) ? Historical[handle] :
        throw new InvalidDataException($"Legacy material {handle} needs an explicit compatibility map.");

    public MaterialHandle InteractiveMaterial(MaterialHandle handle) => this[handle].Handle;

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
