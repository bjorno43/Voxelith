namespace Voxelith.World;

internal sealed class WorldSession : IDisposable
{
    private const int AutosaveIntervalMs = 1000;
    private const int RetryIntervalMs = 5000;
    private readonly WorldSaveStore store;
    private Task? saving;
    private long writingRevision;
    private long savedRevision;
    private long saveAfter = Environment.TickCount64 + AutosaveIntervalMs;

    public WorldDefinition Definition { get; }
    public Terrain Terrain { get; }
    public string Path => store.Path;
    public string? SaveError { get; private set; }

    private WorldSession(WorldSaveStore store, WorldDefinition definition, ITerrainGenerator generator, WorldSave? save)
    {
        this.store = store;
        Definition = definition;
        Terrain = new Terrain(generator, retainUnloadedEdits: true, save?.Chunks);
        savedRevision = save == null ? -1 : Terrain.EditRevision;
    }

    public static WorldSession Open(string path, WorldDefinition fallback, string? requestedGenerator,
        GeneratorRegistry generators, MaterialRegistry materials, Action? beforeCommit = null)
    {
        var store = new WorldSaveStore(path, beforeCommit);
        try
        {
            var save = store.Load();
            if (save != null && requestedGenerator != null && requestedGenerator != save.World.GeneratorId)
                throw new InvalidDataException($"This world uses generator '{save.World.GeneratorId}'.");
            var definition = save?.World ?? fallback;
            var generator = generators.Create(definition);
            if (save != null && (save.ChunkHeight != generator.Height ||
                save.Chunks.Any(chunk => chunk.Voxels.Any(voxel => !materials.Contains(voxel.Material)))))
                throw new InvalidDataException("The save uses a different world height or contains an unregistered material.");
            return new WorldSession(store, definition, generator, save);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    public void Update()
    {
        if (saving is { IsCompleted: true })
            CompleteSave();
        if (saving == null && savedRevision != Terrain.EditRevision && Environment.TickCount64 >= saveAfter)
            StartSave();
    }

    public void RequestSave()
    {
        if (saving is { IsCompleted: true })
            CompleteSave();
        saveAfter = Environment.TickCount64;
        if (saving == null && savedRevision != Terrain.EditRevision)
            StartSave();
    }

    public bool Flush()
    {
        if (saving != null)
            CompleteSave();
        if (savedRevision != Terrain.EditRevision)
        {
            StartSave();
            CompleteSave();
        }
        return savedRevision == Terrain.EditRevision;
    }

    private void StartSave()
    {
        var snapshot = WorldSave.Capture(Definition, Terrain);
        writingRevision = Terrain.EditRevision;
        saveAfter = Environment.TickCount64 + AutosaveIntervalMs;
        saving = Task.Run(() => store.Save(snapshot));
    }

    private void CompleteSave()
    {
        try
        {
            saving!.GetAwaiter().GetResult();
            savedRevision = writingRevision;
            SaveError = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (SaveError != exception.Message)
                Console.Error.WriteLine($"Could not save '{Path}': {exception.Message}");
            SaveError = exception.Message;
            saveAfter = Environment.TickCount64 + RetryIntervalMs;
        }
        finally
        {
            saving = null;
        }
    }

    public void Dispose()
    {
        try
        {
            if (saving != null)
                CompleteSave();
        }
        finally
        {
            store.Dispose();
        }
    }
}
