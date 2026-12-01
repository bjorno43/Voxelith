using System.Text.Json;
using System.Text.Json.Serialization;

namespace Voxelith.World;

[method: JsonConstructor]
internal readonly record struct VoxelEdit(int Offset, MaterialHandle Material)
{
    [JsonIgnore]
    public (int SectionY, int Index) SectionAddress => (Offset / SectionData.Volume, Offset % SectionData.Volume);

    public static VoxelEdit FromSectionAddress(int sectionY, int index, MaterialHandle material) =>
        new(sectionY * SectionData.Volume + index, material);
}
[method: JsonConstructor]
internal readonly record struct ChunkEdits(int X, int Z, VoxelEdit[] Voxels)
{
    [JsonIgnore]
    public ChunkCoord Coord => new(X, Z);
}
internal interface IWorldSnapshot
{
    WorldDefinition World { get; }
    void Restore(Terrain terrain, MaterialRegistry materials);
}

internal sealed record WorldSave(int SchemaVersion, WorldDefinition World, int ChunkSize, int ChunkHeight, ChunkEdits[] Chunks)
    : IWorldSnapshot
{
    public const int CurrentVersion = 1;

    public static WorldSave Capture(WorldDefinition world, Terrain terrain) =>
        new(CurrentVersion, world, Terrain.ChunkSize, terrain.WorldHeight, terrain.CopyEdits());

    public void Restore(Terrain terrain, MaterialRegistry materials)
    {
        if (terrain.RequiresSectionStreaming || ChunkHeight != terrain.WorldHeight ||
            Chunks.Any(chunk => chunk.Voxels.Any(voxel => !MaterialRegistry.IsHistorical(voxel.Material) || materials[voxel.Material].IsMissing)))
            throw new InvalidDataException("The legacy save does not match the generator height or registered materials.");
        terrain.RestoreEdits(Chunks);
    }
}

[method: JsonConstructor]
internal readonly record struct SectionVoxelEdit(int Index, Material Material);

[method: JsonConstructor]
internal readonly record struct SectionEdits(int X, int Y, int Z, SectionVoxelEdit[] Voxels)
{
    [JsonIgnore]
    public SectionCoord Coord => new(X, Y, Z);
}

internal sealed record SectionWorldSave(int SchemaVersion, WorldDefinition World, int SectionSize, int MinY,
    int MaxYExclusive, SectionEdits[] Sections) : IWorldSnapshot
{
    public const int Version = 2;

    public static SectionWorldSave Capture(WorldDefinition world, Terrain terrain) => new(Version, world,
        Terrain.ChunkSize, terrain.Bounds.MinY, terrain.Bounds.MaxYExclusive, terrain.CopySectionEdits());

    public void Restore(Terrain terrain, MaterialRegistry materials)
    {
        if (!terrain.RequiresSectionStreaming || terrain.Bounds != new WorldBounds(MinY, MaxYExclusive) ||
            Sections.Any(section => section.Voxels.Any(voxel => !MaterialRegistry.IsHistorical(voxel.Material) || materials[voxel.Material].IsMissing)))
            throw new InvalidDataException("The section save does not match the generator bounds or registered materials.");
        terrain.RestoreEdits(Sections);
    }
}

internal sealed class WorldSaveStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };
    private static readonly JsonSerializerOptions V3Json = new(JsonOptions)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly FileStream sessionLock;
    private readonly Action? beforeCommit;
    public string Path { get; }

    public WorldSaveStore(string path, Action? beforeCommit = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        this.beforeCommit = beforeCommit;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        sessionLock = new FileStream(Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private sealed record SaveHeader(int SchemaVersion);

    public IWorldSnapshot? Load()
    {
        try
        {
            return ReadFile(Path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static IWorldSnapshot ReadFile(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            // Legacy files retain their original size range. Avoid a DOM allocation for oversized v3 files.
            if (input.Length > MaterialWorldSave.MaxFileBytes)
            {
                if (JsonSerializer.Deserialize<SaveHeader>(input, JsonOptions)?.SchemaVersion == MaterialWorldSave.Version)
                    throw new InvalidDataException("V3 save exceeds the 256 MiB file limit.");
                input.Position = 0;
            }
            using var document = JsonDocument.Parse(input, new() { AllowDuplicateProperties = false });
            var root = document.RootElement;
            int version = (root.Deserialize<SaveHeader>(JsonOptions)
                ?? throw new InvalidDataException("The world save is empty.")).SchemaVersion;
            switch (version)
            {
                case WorldSave.CurrentVersion:
                    var legacy = root.Deserialize<WorldSave>(JsonOptions)!;
                    Validate(legacy);
                    return legacy;
                case SectionWorldSave.Version:
                    var sections = root.Deserialize<SectionWorldSave>(JsonOptions)!;
                    Validate(sections);
                    return sections;
                case MaterialWorldSave.Version:
                    if (!root.TryGetProperty("materialKeys", out var keys) || keys.ValueKind != JsonValueKind.Array ||
                        keys.GetArrayLength() > MaterialWorldSave.MaxKeys ||
                        !root.TryGetProperty("sections", out var groups) || groups.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("Invalid v3 key table or section list.");
                    foreach (var group in groups.EnumerateArray())
                        if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("voxels", out var voxels) ||
                            voxels.ValueKind != JsonValueKind.Array || voxels.GetArrayLength() is < 1 or > SectionData.Volume)
                            throw new InvalidDataException("Invalid v3 edit count.");
                    var keyed = root.Deserialize<MaterialWorldSave>(V3Json)!;
                    keyed.Validate();
                    return keyed;
                default:
                    throw new InvalidDataException($"Unsupported world save version {version}.");
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The world save contains invalid or incomplete JSON.", exception);
        }
    }

    private static void Validate(WorldSave save)
    {
        if (save.SchemaVersion != WorldSave.CurrentVersion || save.ChunkSize != Terrain.ChunkSize || save.ChunkHeight is < 1 or > Terrain.MaxHeight)
            throw new InvalidDataException("The save uses incompatible chunk dimensions.");
        if (save.Chunks == null)
            throw new InvalidDataException("The save is missing its chunk edits.");

        const int minChunk = int.MinValue >> Terrain.ChunkShift;
        const int maxChunk = int.MaxValue >> Terrain.ChunkShift;
        var chunks = new HashSet<ChunkCoord>();
        int chunkVoxels = Terrain.ChunkSize * Terrain.ChunkSize * save.ChunkHeight;
        foreach (var chunk in save.Chunks)
        {
            if (chunk.Coord.X is < minChunk or > maxChunk || chunk.Coord.Z is < minChunk or > maxChunk ||
                !chunks.Add(chunk.Coord) || chunk.Voxels is not { Length: > 0 } || chunk.Voxels.Length > chunkVoxels)
                throw new InvalidDataException($"Invalid or duplicate save chunk {chunk.Coord}.");

            var offsets = new HashSet<int>();
            foreach (var voxel in chunk.Voxels)
            {
                if (voxel.Material > byte.MaxValue)
                    throw new InvalidDataException($"V1 material {voxel.Material} exceeds the legacy byte range.");
                if ((uint)voxel.Offset >= chunkVoxels || !offsets.Add(voxel.Offset))
                    throw new InvalidDataException($"Invalid or duplicate voxel offset {voxel.Offset} in chunk {chunk.Coord}.");
            }
        }
    }

    private static void Validate(SectionWorldSave save)
    {
        if (save.SchemaVersion != SectionWorldSave.Version || save.Sections == null) throw new InvalidDataException("Invalid section save header.");
        var addresses = new SaveSectionValidator(save.SectionSize, save.MinY, save.MaxYExclusive);
        foreach (var section in save.Sections)
        {
            addresses.Begin(section.Coord, section.Voxels?.Length ?? 0);
            foreach (var voxel in section.Voxels!) addresses.CheckIndex(voxel.Index);
        }
    }

    public void Save(IWorldSnapshot snapshot) => Write(snapshot, true, null);

    internal void CreateConverted(MaterialWorldSave snapshot, Action<MaterialWorldSave> verify) =>
        Write(snapshot, false, verify);

    private void Write(IWorldSnapshot snapshot, bool overwrite, Action<MaterialWorldSave>? verify)
    {
        switch (snapshot)
        {
            case MaterialWorldSave keyed: keyed.Validate(); break;
            case WorldSave legacy:
                Validate(legacy);
                foreach (var chunk in legacy.Chunks)
                foreach (var edit in chunk.Voxels) MaterialRegistry.HistoricalKey(edit.Material);
                break;
            case SectionWorldSave sections:
                Validate(sections);
                foreach (var section in sections.Sections)
                foreach (var edit in section.Voxels) MaterialRegistry.HistoricalKey(edit.Material);
                break;
            default: throw new InvalidDataException("Unsupported snapshot type.");
        }
        string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(output, snapshot, snapshot.GetType(), snapshot is MaterialWorldSave ? V3Json : JsonOptions);
                if (snapshot is MaterialWorldSave && output.Length > MaterialWorldSave.MaxFileBytes)
                    throw new InvalidDataException("V3 save exceeds the 256 MiB file limit.");
                output.Flush(flushToDisk: true);
            }

            // The old name stays live until the complete file is ready for a same-directory rename.
            beforeCommit?.Invoke();
            if (verify != null) verify(ReadFile(temp) as MaterialWorldSave ??
                throw new InvalidDataException("Staged conversion has an unexpected schema."));
            File.Move(temp, Path, overwrite);
        }
        catch
        {
            try { if (created) File.Delete(temp); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Dispose() => sessionLock.Dispose();
}
