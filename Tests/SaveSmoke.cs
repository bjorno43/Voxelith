using Voxelith.World;
using Voxelith.Demo;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Voxelith.Tests;

internal static class SaveSmoke
{
    private static readonly Cell CoarseCube = new(2, 42, 2);
    private const int TestSeed = 19925;
    private const int InterruptedExit = 42;
    private const string TempPrefix = "Voxelith-save-smoke-";
    private static readonly Vector3 AtEdits = new(0, 42, 0);
    private static readonly Vector3 Away = new(384, 42, -256);
    private static string TestRoot => Path.GetFullPath("obj");

    public static int Run()
    {
        var testDirectory = Directory.CreateDirectory(Path.Combine(TestRoot, TempPrefix + Guid.NewGuid().ToString("N")));
        try
        {
            string hills = Path.Combine(testDirectory.FullName, "hills.json");
            string flat = Path.Combine(testDirectory.FullName, "flat.json");
            Child("write", hills);
            Child("write", flat);
            Child("read", flat);

            byte[] before = Hash(hills);
            Child("fail", hills);
            if (!before.AsSpan().SequenceEqual(Hash(hills)) || testDirectory.GetFiles("*.tmp").Length != 0)
                throw new InvalidOperationException("A failed write changed the last save or left a temporary file.");

            Child("interrupt", hills, InterruptedExit);
            if (!before.AsSpan().SequenceEqual(Hash(hills)) || testDirectory.GetFiles("*.tmp").Length != 1)
                throw new InvalidOperationException("The interruption did not preserve the committed save and staged file.");
            Child("read", hills);
            string converted = hills + ".v3";
            Child("interrupt-conversion", hills, InterruptedExit);
            if (File.Exists(converted) || !before.AsSpan().SequenceEqual(Hash(hills)) ||
                testDirectory.GetFiles("hills.json.v3.*.tmp").Length != 1)
                throw new InvalidOperationException("An interrupted conversion published its destination or changed the source.");
            WorldSaveMigration.Convert(hills, converted, DemoWorlds.Generators, DemoMaterials.Registry);
            using (var recovered = DemoWorlds.Open(converted, 0))
                if (recovered.Definition.GeneratorId != "hills" || recovered.Terrain.CopySectionEdits().Length == 0)
                    throw new InvalidOperationException("Conversion failed to recover after process interruption.");
            CheckVersionOneSections(testDirectory.FullName);

            CheckInvalidSave(testDirectory.FullName, "bad.json", "{\"schemaVersion\":1,");
            string world = File.ReadAllText(hills);
            CheckInvalidSave(testDirectory.FullName, "incompatible.json", world.Replace(
                "\"generatorVersion\": 1", "\"generatorVersion\": 99", StringComparison.Ordinal));
            CheckInvalidSave(testDirectory.FullName, "missing-seed.json", world.Replace(
                $"\"seed\": {TestSeed},", "", StringComparison.Ordinal));
            Console.WriteLine("Save smoke test passed: independent processes, both generators, cross-chunk edits, failed write and abrupt interruption.");
            return 0;
        }
        finally
        {
            testDirectory.Delete(recursive: true);
        }
    }

    private static void CheckVersionOneSections(string directory)
    {
        string path = Path.Combine(directory, "legacy-sections.json");
        File.WriteAllText(path, """
            {"schemaVersion":1,"world":{"seed":1337,"generatorId":"flat","generatorVersion":1},
             "chunkSize":16,"chunkHeight":48,"chunks":[{"x":-1,"z":-2,"voxels":[
               {"offset":4095,"material":0},{"offset":4096,"material":0},{"offset":8191,"material":7},
               {"offset":8192,"material":6},{"offset":12287,"material":8}]}]}
            """);
        using (var session = DemoWorlds.Open(path, defaultSeed: 0))
        {
            var terrain = session.Terrain;
            var coord = new ChunkCoord(-1, -2);
            terrain.Load(coord, terrain.GenerateChunk(coord));
            if (terrain.Get(new(-1, 15, -17)) != VoxelMaterial.Air ||
                terrain.Get(new(-16, 16, -32)) != VoxelMaterial.Air ||
                terrain.Get(new(-1, 31, -17)) != DemoMaterials.Leaves ||
                terrain.Get(new(-16, 32, -32)) != DemoMaterials.Bark ||
                terrain.Get(new(-1, 47, -17)) != DemoMaterials.Marker)
                throw new InvalidOperationException("Version-one edits did not reach their expected section cells.");
            terrain.Unload(coord);
            terrain.Load(coord, terrain.GenerateChunk(coord));
            if (terrain.Get(new(-16, 16, -32)) != VoxelMaterial.Air)
                throw new InvalidOperationException("An explicit air override was lost during unload and reload.");

            var changes = terrain.CopyEdits().Single().Voxels;
            using var exported = new WorldSaveStore(Path.Combine(directory, "rewritten-v1.json"));
            exported.Save(WorldSave.Capture(session.Definition, terrain));
            if (!changes.Select(edit => edit.Offset).Order().SequenceEqual([4095, 4096, 8191, 8192, 12287]) ||
                exported.Load() is not WorldSave { SchemaVersion: 1 } save ||
                !save.Chunks.Single().Voxels.AsSpan().SequenceEqual(changes))
                throw new InvalidOperationException("Version-one offsets and materials did not round-trip.");
            using var json = JsonDocument.Parse(File.ReadAllText(exported.Path));
            var voxel = json.RootElement.GetProperty("chunks")[0].GetProperty("voxels")[0];
            if (voxel.EnumerateObject().Count() != 2 || !voxel.TryGetProperty("offset", out _) ||
                !voxel.TryGetProperty("material", out _))
                throw new InvalidOperationException("The version-one voxel format changed.");
        }
    }

    private static void Child(string phase, string path, int expectedExit = 0)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate the current process.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--save-smoke-child");
        start.ArgumentList.Add(phase);
        start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start a save test process.");
        if (!process.WaitForExit(30_000))
        {
            process.Kill();
            process.WaitForExit();
            throw new TimeoutException($"Save test phase '{phase}' timed out.");
        }
        if (process.ExitCode != expectedExit)
            throw new InvalidOperationException($"Save test phase '{phase}' exited with {process.ExitCode}, expected {expectedExit}.");
    }

    public static int RunChild(string phase, string path)
    {
        string absolute = Path.GetFullPath(path);
        string parent = Path.GetDirectoryName(absolute)!;
        string generator = Path.GetFileNameWithoutExtension(absolute);
        if (!string.Equals(Path.GetDirectoryName(parent), TestRoot, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(parent).StartsWith(TempPrefix, StringComparison.Ordinal) || generator is not ("hills" or "flat"))
            throw new InvalidOperationException("A save smoke child requires a test world in a temporary directory.");

        if (phase == "interrupt-conversion")
        {
            WorldSaveMigration.Convert(absolute, absolute + ".v3", DemoWorlds.Generators, DemoMaterials.Registry,
                beforeCommit: () => Environment.Exit(InterruptedExit));
            throw new InvalidOperationException("Expected a process interruption.");
        }
        Action? beforeCommit = phase switch
        {
            "fail" => () => throw new IOException("Simulated save write failure after staging."),
            "interrupt" => () => Environment.Exit(InterruptedExit),
            _ => null
        };
        using var session = phase == "write" ? DemoWorlds.Open(absolute, TestSeed, generator) :
            DemoWorlds.Open(absolute, defaultSeed: 0, beforeCommit: beforeCommit);
        if (session.Definition != new WorldDefinition(TestSeed, generator, 1))
            throw new InvalidOperationException("Save metadata did not select its original seed and generator.");

        var terrain = session.Terrain;
        var published = new Dictionary<ChunkCoord, Vertex[]>();
        using var streamer = new TerrainStreamer(terrain, (coord, vertices) =>
        {
            if (vertices.Length == 0)
                published.Remove(coord);
            else
                published[coord] = vertices;
        });
        Settle(streamer, AtEdits);

        var heightSource = DemoWorlds.Generators.Create(session.Definition);
        var removed = new Cell(-1, ((LayeredTerrain)heightSource).HeightAt(-1, 0), 0);
        var placed = new Cell(0, ((LayeredTerrain)heightSource).HeightAt(0, 0) + 1, 0);

        switch (phase)
        {
            case "write":
                if (terrain.Get(removed) != DemoMaterials.Grass || terrain.Get(placed) != VoxelMaterial.Air ||
                    !streamer.Edit(removed, VoxelMaterial.Air))
                    throw new InvalidOperationException("Save fixtures did not match generated terrain.");
                if (generator == "hills")
                    session.RequestSave();
                if (!streamer.Edit(placed, DemoMaterials.Stone))
                    throw new InvalidOperationException("Could not place the second save fixture.");
                for (int y = 0; y < 2; y++)
                for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    if (!streamer.Edit(CoarseCube + new Cell(x, y, z), DemoMaterials.Stone))
                        throw new InvalidOperationException("Could not build the coarse save fixture.");
                Settle(streamer, Away);
                if (terrain.IsLoaded(ChunkCoord.FromCell(removed)) || terrain.IsLoaded(ChunkCoord.FromCell(placed)))
                    throw new InvalidOperationException("Save fixtures did not unload.");
                Settle(streamer, AtEdits);
                VerifyEdits(terrain, published, removed, placed);
                if (generator == "flat")
                {
                    var timer = Stopwatch.StartNew();
                    while (!File.Exists(absolute) && timer.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        session.Update();
                        Thread.Sleep(5);
                    }
                    if (!File.Exists(absolute))
                        throw new InvalidOperationException("Automatic save did not publish.");
                }
                if (!session.Flush())
                    throw new IOException("Could not finish saving the fixtures.");
                CheckSecondWriter(absolute);
                Console.WriteLine($"Saved and reloaded in session ({generator}).");
                break;
            case "read":
                VerifyEdits(terrain, published, removed, placed);
                Console.WriteLine($"Restart restored both voxel edits ({generator}).");
                break;
            case "fail":
            case "interrupt":
                VerifyEdits(terrain, published, removed, placed);
                if (!streamer.Edit(placed, VoxelMaterial.Air) || session.Flush() || session.SaveError == null)
                    throw new InvalidOperationException("The failed writer did not report its failure.");
                break;
            default:
                throw new InvalidOperationException($"Unknown save test phase '{phase}'.");
        }
        return 0;
    }

    private static void VerifyEdits(Terrain terrain, Dictionary<ChunkCoord, Vertex[]> published, Cell removed, Cell placed)
    {
        if (terrain.Get(removed) != VoxelMaterial.Air || terrain.Get(placed) != DemoMaterials.Stone)
            throw new InvalidOperationException("A cross-boundary edit was missing after loading.");
        foreach (var cell in new[] { removed, placed })
        {
            var coord = ChunkCoord.FromCell(cell);
            if (!published.TryGetValue(coord, out var mesh) ||
                !mesh.AsSpan().SequenceEqual(terrain.BuildMesh(coord)))
                throw new InvalidOperationException("A mesh was published without applying saved edits.");
        }
        var tile = LodTile.At(ChunkCoord.FromCell(CoarseCube), 1);
        var origin = tile.Origin;
        int x = (CoarseCube.X - origin.X) / 2, y = CoarseCube.Y / 2, z = (CoarseCube.Z - origin.Z) / 2;
        var unedited = LodMesher.Downsample(terrain, tile, []);
        var edited = LodMesher.Downsample(terrain, tile, terrain.CopyLodEdits(tile));
        if (unedited.IsSolid(x, y, z) || !edited.IsSolid(x, y, z) || edited.MaterialOnFace(x, y, z, 2) != DemoMaterials.Stone)
            throw new InvalidOperationException("The saved 2 × 2 × 2 block did not survive in coarse LOD.");
    }

    private static void Settle(TerrainStreamer streamer, Vector3 position)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            streamer.Tick(position);
            if (streamer.IsSettled)
                return;
            Thread.Sleep(1);
        } while (timer.Elapsed < TimeSpan.FromSeconds(5));
        throw new TimeoutException("Chunks did not settle during the save test.");
    }

    private static void CheckSecondWriter(string path)
    {
        try
        {
            using var second = DemoWorlds.Open(path, TestSeed);
        }
        catch (IOException)
        {
            return;
        }
        throw new InvalidOperationException("The same save could be opened for writing twice.");
    }

    private static void CheckInvalidSave(string directory, string name, string content)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        try
        {
            using var session = DemoWorlds.Open(path, TestSeed);
        }
        catch (InvalidDataException) when (File.ReadAllText(path) == content)
        {
            return;
        }
        throw new InvalidOperationException("An invalid world save was accepted or changed.");
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
