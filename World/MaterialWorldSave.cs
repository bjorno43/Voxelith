using System.Text.Json.Serialization;

namespace Voxelith.World;

// Wide in-memory edits carry handles from one frozen registry. On disk only key indices are meaningful.
internal readonly record struct MaterialEdit(SectionCoord Section, int Index, MaterialHandle Handle);
[method: JsonConstructor]
internal readonly record struct KeyedVoxelEdit(int Index, int KeyIndex);
[method: JsonConstructor]
internal readonly record struct KeyedSection(int X, int Y, int Z, KeyedVoxelEdit[] Voxels)
{
    [JsonIgnore] public SectionCoord Coord => new(X, Y, Z);
}

internal sealed record MaterialWorldSave(int SchemaVersion, WorldDefinition World, int SectionSize, int MinY,
    int MaxYExclusive, string[] MaterialKeys, KeyedSection[] Sections) : IWorldSnapshot
{
    public const int Version = 3;
    internal const int MaxKeys = 1 << 20;
    internal const int MaxFileBytes = 256 << 20;

    public static MaterialWorldSave Capture(WorldDefinition world, WorldBounds bounds, MaterialRegistry registry,
        IEnumerable<MaterialEdit> edits, IEnumerable<string>? retainedKeys = null)
    {
        var groups = edits.ToLookup(e => e.Section);
        var keys = new SortedSet<string>(retainedKeys ?? [], StringComparer.Ordinal);
        foreach (var group in groups)
        foreach (var edit in group)
            keys.Add(registry[edit.Handle].Key);
        string[] dictionary = keys.ToArray();
        var indices = dictionary.Select((key, index) => (handle: registry.HandleOf(key), index))
            .ToDictionary(p => p.handle, p => p.index);
        var sections = groups.OrderBy(g => g.Key.X).ThenBy(g => g.Key.Y).ThenBy(g => g.Key.Z)
            .Select(g => new KeyedSection(g.Key.X, g.Key.Y, g.Key.Z, g.OrderBy(e => e.Index)
                .Select(e => new KeyedVoxelEdit(e.Index, indices[e.Handle])).ToArray())).ToArray();
        var save = new MaterialWorldSave(Version, world, Terrain.ChunkSize, bounds.MinY, bounds.MaxYExclusive, dictionary, sections);
        save.Validate();
        return save;
    }

    public IEnumerable<MaterialEdit> ResolveEdits(MaterialRegistry worldRegistry)
    {
        var handles = MaterialKeys.Select(worldRegistry.HandleOf).ToArray();
        foreach (var section in Sections)
        foreach (var edit in section.Voxels)
            yield return new(section.Coord, edit.Index, handles[edit.KeyIndex]);
    }

    public void Restore(Terrain terrain, MaterialRegistry materials)
    {
        if (terrain.Bounds != new WorldBounds(MinY, MaxYExclusive))
            throw new InvalidDataException("The v3 save bounds differ from the generator.");
        // Build and check the whole restore before modifying the interactive (currently byte-based) terrain.
        var handles = MaterialKeys.Select(materials.HandleOf).ToArray();
        var sections = Sections.Select(s => new SectionEdits(s.X, s.Y, s.Z, s.Voxels.Select(v =>
            new SectionVoxelEdit(v.Index, materials.InteractiveMaterial(handles[v.KeyIndex]))).ToArray())).ToArray();
        terrain.RestoreEdits(sections);
    }

    internal void Validate()
    {
        if (SchemaVersion != Version || string.IsNullOrWhiteSpace(World.GeneratorId) || World.GeneratorVersion < 1 ||
            MaterialKeys == null || MaterialKeys.Length > MaxKeys || Sections == null)
            throw new InvalidDataException("Invalid v3 world, key table or sections.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in MaterialKeys)
        {
            MaterialRegistry.ValidateKey(key);
            if (!keys.Add(key)) throw new InvalidDataException($"Duplicate material key '{key}'.");
        }
        var addresses = new SaveSectionValidator(SectionSize, MinY, MaxYExclusive);
        foreach (var section in Sections)
        {
            addresses.Begin(section.Coord, section.Voxels?.Length ?? 0);
            foreach (var edit in section.Voxels!)
            {
                addresses.CheckIndex(edit.Index);
                if ((uint)edit.KeyIndex >= MaterialKeys.Length) throw new InvalidDataException("Invalid material key index.");
            }
        }
    }
}

internal sealed class SaveSectionValidator
{
    private readonly WorldBounds bounds;
    private readonly HashSet<SectionCoord> sections = [];
    private readonly HashSet<int> indices = [];
    private SectionCoord current;

    public SaveSectionValidator(int size, int minY, int maxYExclusive)
    {
        if (size != Terrain.ChunkSize || minY >= maxYExclusive || (long)maxYExclusive - minY > int.MaxValue)
            throw new InvalidDataException("Incompatible saved section dimensions.");
        bounds = new(minY, maxYExclusive);
    }

    public void Begin(SectionCoord coord, int length)
    {
        const int min = int.MinValue >> Terrain.ChunkShift, max = int.MaxValue >> Terrain.ChunkShift;
        if (coord.X is < min or > max || coord.Z is < min or > max ||
            coord.Y < bounds.FirstSectionY || coord.Y > bounds.LastSectionY || !sections.Add(coord) ||
            length is < 1 or > SectionData.Volume)
            throw new InvalidDataException($"Invalid or duplicate save section {coord}.");
        current = coord;
        indices.Clear();
    }

    public void CheckIndex(int index)
    {
        if ((uint)index >= SectionData.Volume || !indices.Add(index) ||
            !bounds.Contains(current.Origin.Y + index / (Terrain.ChunkSize * Terrain.ChunkSize)))
            throw new InvalidDataException($"Invalid or duplicate index {index} in section {current}.");
    }
}
