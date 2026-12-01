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
    public MaterialRegistry Materials { get; }
    public bool WideEdits => v3Keys != null;
    private readonly string[]? v3Keys;
    public string Path => store.Path;
    public string? SaveError { get; private set; }

    private WorldSession(WorldSaveStore store, WorldDefinition definition, Terrain terrain, MaterialRegistry materials, IWorldSnapshot? save, bool createV3)
    {
        this.store = store;
        Definition = definition;
        Terrain = terrain;
        Materials = materials;
        v3Keys = (save as MaterialWorldSave)?.MaterialKeys ?? (save == null && createV3 ? [] : null);
        savedRevision = save != null ? Terrain.EditRevision : -1;
    }

    public static WorldSession Open(string path, WorldDefinition fallback, string? requestedGenerator,
        GeneratorRegistry generators, MaterialRegistry materials, Action? beforeCommit = null, bool createV3 = false)
    {
        var store = new WorldSaveStore(path, beforeCommit);
        try
        {
            var save = store.Load();
            if (save != null && requestedGenerator != null && requestedGenerator != save.World.GeneratorId)
                throw new InvalidDataException($"This world uses generator '{save.World.GeneratorId}'.");
            var definition = save?.World ?? fallback;
            if (save is MaterialWorldSave keyed) materials = materials.ForWorld(keyed.MaterialKeys);
            var terrain = new Terrain(generators.CreateSections(definition), retainUnloadedEdits: true, sessionMaterials: materials, legacySave: save is not MaterialWorldSave && (save != null || !createV3));
            save?.Restore(terrain, materials);
            return new WorldSession(store, definition, terrain, materials, save, createV3);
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
        writingRevision = Terrain.EditRevision;
        saveAfter = Environment.TickCount64 + AutosaveIntervalMs;
        if (v3Keys != null)
        {
            var edits = Terrain.CopyMaterialEdits();
            var bounds = Terrain.Bounds;
            saving = Task.Run(() => store.Save(MaterialWorldSave.Capture(Definition, bounds, Materials,
                edits, v3Keys)));
        }
        else
        {
            IWorldSnapshot snapshot = Terrain.RequiresSectionStreaming ? SectionWorldSave.Capture(Definition, Terrain) :
                WorldSave.Capture(Definition, Terrain);
            saving = Task.Run(() => store.Save(snapshot));
        }
    }

    private void CompleteSave()
    {
        try
        {
            saving!.GetAwaiter().GetResult();
            savedRevision = writingRevision;
            SaveError = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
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
