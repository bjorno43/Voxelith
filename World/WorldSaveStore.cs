using System.Text.Json;
using System.Text.Json.Serialization;

namespace Voxelith.World;

[method: JsonConstructor]
internal readonly record struct VoxelEdit(int Offset, Material Material)
{
    [JsonIgnore]
    public (int SectionY, int Index) SectionAddress => (Offset / SectionData.Volume, Offset % SectionData.Volume);

    public static VoxelEdit FromSectionAddress(int sectionY, int index, Material material) =>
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
            Chunks.Any(chunk => chunk.Voxels.Any(voxel => !materials.Contains(voxel.Material))))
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
            Sections.Any(section => section.Voxels.Any(voxel => !materials.Contains(voxel.Material))))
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
            using var input = File.OpenRead(Path);
            using var document = JsonDocument.Parse(input);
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
                default:
                    throw new InvalidDataException($"Unsupported world save version {version}.");
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The world save contains invalid or incomplete JSON.", exception);
        }
    }

    private static void Validate(WorldSave save)
    {
        if (save.ChunkSize != Terrain.ChunkSize || save.ChunkHeight is < 1 or > Terrain.MaxHeight)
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
                if ((uint)voxel.Offset >= chunkVoxels || !offsets.Add(voxel.Offset))
                    throw new InvalidDataException($"Invalid or duplicate voxel offset {voxel.Offset} in chunk {chunk.Coord}.");
            }
        }
    }

    private static void Validate(SectionWorldSave save)
    {
        if (save.SectionSize != Terrain.ChunkSize || save.MinY >= save.MaxYExclusive ||
            (long)save.MaxYExclusive - save.MinY > int.MaxValue || save.Sections == null)
            throw new InvalidDataException("The save uses incompatible section dimensions or is missing its edits.");

        var bounds = new WorldBounds(save.MinY, save.MaxYExclusive);
        const int minSection = int.MinValue >> Terrain.ChunkShift;
        const int maxSection = int.MaxValue >> Terrain.ChunkShift;
        var sections = new HashSet<SectionCoord>();
        foreach (var section in save.Sections)
        {
            if (section.X is < minSection or > maxSection || section.Z is < minSection or > maxSection ||
                section.Y < bounds.FirstSectionY || section.Y > bounds.LastSectionY || !sections.Add(section.Coord) ||
                section.Voxels is not { Length: > 0 and <= SectionData.Volume })
                throw new InvalidDataException($"Invalid or duplicate save section {section.Coord}.");

            var indices = new HashSet<int>();
            foreach (var voxel in section.Voxels)
                if ((uint)voxel.Index >= SectionData.Volume || !indices.Add(voxel.Index) ||
                    !bounds.Contains(section.Coord.Origin.Y + voxel.Index / (Terrain.ChunkSize * Terrain.ChunkSize)))
                    throw new InvalidDataException($"Invalid or duplicate voxel index {voxel.Index} in section {section.Coord}.");
        }
    }

    public void Save(IWorldSnapshot snapshot)
    {
        string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(output, snapshot, snapshot.GetType(), JsonOptions);
                output.Flush(flushToDisk: true);
            }

            // The old name stays live until the complete file is ready for a same-directory rename.
            beforeCommit?.Invoke();
            File.Move(temp, Path, overwrite: true);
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
