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
internal sealed record WorldSave(int SchemaVersion, WorldDefinition World, int ChunkSize, int ChunkHeight, ChunkEdits[] Chunks)
{
    public const int CurrentVersion = 1;

    public static WorldSave Capture(WorldDefinition world, Terrain terrain) =>
        new(CurrentVersion, world, Terrain.ChunkSize, terrain.WorldHeight, terrain.CopyEdits());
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

    public WorldSave? Load()
    {
        try
        {
            using var input = File.OpenRead(Path);
            var save = JsonSerializer.Deserialize<WorldSave>(input, JsonOptions)
                ?? throw new InvalidDataException("The world save is empty.");
            Validate(save);
            return save;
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
        if (save.SchemaVersion != WorldSave.CurrentVersion)
            throw new InvalidDataException($"Unsupported world save version {save.SchemaVersion}.");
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

    public void Save(WorldSave snapshot)
    {
        string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(output, snapshot, JsonOptions);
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
