using System.Text.Json;
using System.Text.Json.Nodes;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class MaterialSaveSmoke
{
    private static readonly MaterialRegistry Builtins = DemoMaterials.Registry;
    private static readonly WorldDefinition Flat = new(1234, "flat", 1), Vertical = new(-42, "vertical", 1);
    private static readonly WorldBounds SignedBounds = new(-1024, 3072);
    private static readonly MaterialDefinition Ore = new("Ore", new System.Numerics.Vector3(.2f));

    public static int Run()
    {
        var directory = Directory.CreateDirectory(Path.Combine("obj", $"material-save-smoke-{Guid.NewGuid():N}"));
        try
        {
            Catalog(directory.FullName);
            var registered = Registry();
            WideRoundTrip(directory.FullName, registered);
            InteractiveStreams(directory.FullName, registered);
            Conversion(directory.FullName);
            InvalidFiles(directory.FullName);
            Console.WriteLine("M1 passed: immutable 32-bit ranks up to 70008, missing/reinstalled keys, v1/v2 migration, v3 disk roundtrips, interactive/autosave guards and invalid files.");
            return 0;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Catalog(string directory)
    {
        string path = Path.Combine(directory, "materials.json");
        const string definition = """{"key":"demo:koper","name":"Koper","top":[1,0,0],"side":[0,1,0],"bottom":[0,0,1]}""";
        File.WriteAllText(path, $"[{definition}]");
        var catalog = DemoMaterials.LoadCatalog(path);
        var entry = catalog[catalog.HandleOf("demo:koper")];
        Check(entry.Definition.Top == System.Numerics.Vector3.UnitX && entry.Definition.Side == System.Numerics.Vector3.UnitY &&
            entry.Definition.Bottom == System.Numerics.Vector3.UnitZ && !entry.Definition.LandscapeTint, "Interactive catalog face definitions.");
        File.WriteAllText(path, $"[{definition},{definition}]");
        Reject<ArgumentException>(() => DemoMaterials.LoadCatalog(path));
        File.WriteAllText(path, $"[{definition.Replace("[1,0,0]", "[2,0,0]")}]");
        Reject<InvalidDataException>(() => DemoMaterials.LoadCatalog(path));
    }

    private static MaterialRegistry Registry()
    {
        List<KeyValuePair<string, MaterialDefinition>> definitions = Builtins.InteractiveEntries
            .Select(e => new KeyValuePair<string, MaterialDefinition>(e.Key, e.Definition)).ToList();
        foreach (int count in new[] { 400, 4096, 70_000 })
        {
            for (int i = definitions.Count - 8; i < count; i++) definitions.Add(new(Mod(i), Ore));
            var forward = new MaterialRegistry(definitions);
            var reverse = new MaterialRegistry(definitions.AsEnumerable().Reverse());
            for (int i = 0; i < count; i++)
                Check(forward.HandleOf(Mod(i)) == (uint)i + 9 && reverse.HandleOf(Mod(i)) == (uint)i + 9, "Unstable ranks.");
        }
        var frozen = new MaterialRegistry(definitions);
        definitions.Clear();
        for (byte i = 0; i <= 8; i++)
            Check(frozen[i] == Builtins[i] && frozen[i].Key == MaterialRegistry.HistoricalKey(i), "Historical identity changed.");
        Check(frozen[70_008].Key == Mod(69_999), "Mutation leaked or handle truncated.");
        Reject<ArgumentException>(() => new MaterialRegistry([new("test:ore", Ore), new("test:ore", Ore)]));
        Reject<ArgumentException>(() => new MaterialRegistry([new("voxelith:air", Ore)]));
        foreach (string key in new[] { "", ":ore", "mod:", "a:b:c", "a/b:c", "mod:/a", "m:a//b", "m:a/", "M:a", "m:é", "m:a b", "m:" + new string('a', 254) })
            Reject<InvalidDataException>(() => new MaterialRegistry([new(key, Ore)]));
        MaterialRegistry.ValidateKey("ore-1:a_b/c");
        MaterialRegistry.ValidateKey("m:" + new string('a', 253));
        return frozen;
    }

    private static string Mod(int i) => FormattableString.Invariant($"quarry:ore/{i:D5}");

    private static void WideRoundTrip(string directory, MaterialRegistry installed)
    {
        string high = Mod(69_999), low = Mod(0), unused = "other:unused";
        string[] retained = [unused, low, high, "voxelith:air"];
        var worldRegistry = installed.ForWorld(retained);
        var section = new SectionCoord(-2, -3, 5);
        MaterialEdit[] edits = [new(section, 4095, worldRegistry.HandleOf(high)), new(section, 0, 0),
            new(new(1, -64, -1), 31, worldRegistry.HandleOf(low))];
        var original = MaterialWorldSave.Capture(Vertical, SignedBounds, worldRegistry, edits, retained);
        string path = Path.Combine(directory, "wide.json"), second = path + ".copy";
        Save(path, original);
        var loaded = ReadV3(path);
        var absent = Builtins.ForWorld(loaded.MaterialKeys);
        var first = absent[absent.HandleOf(high)];
        var secondMissing = absent[absent.HandleOf(low)];
        Check(first.Handle != secondMissing.Handle && first.Handle != 0 && first.IsMissing && secondMissing.IsMissing &&
            first.Definition == secondMissing.Definition && absent.MissingMaterials.Count() == 3, "Missing identities merged.");
        var nextWorld = absent.ForWorld([high]);
        Check(nextWorld.HandleOf(high) == Builtins.ForWorld([high]).HandleOf(high) && nextWorld.MissingMaterials.Count() == 1,
            "A placeholder from a previous world changed the new ranks.");
        Save(second, MaterialWorldSave.Capture(loaded.World, SignedBounds, absent, loaded.ResolveEdits(absent), loaded.MaterialKeys));
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(second)), "Missing-mod rewrite changed the save.");
        var recovered = ReadV3(second);
        var reinstalled = installed.ForWorld(recovered.MaterialKeys);
        Check(reinstalled[reinstalled.HandleOf(high)].Definition == Ore && !reinstalled[reinstalled.HandleOf(high)].IsMissing &&
            reinstalled.HandleOf(high) > ushort.MaxValue && reinstalled.HandleOf(high) != absent.HandleOf(high) &&
            recovered.ResolveEdits(reinstalled).ToHashSet().SetEquals(edits), "Reinstall changed wide edits.");
        byte[] before = File.ReadAllBytes(path);
        foreach (var registry in new[] { Builtins, installed })
        {
            using var session = WorldSession.Open(path, Flat, null, DemoWorlds.Generators, registry);
            session.Terrain.LoadSection(section, session.Terrain.GenerateSection(section));
            Check(session.Terrain.GetSection(section).Get(4095) == session.Materials.HandleOf(high), "Interactive restore lost identity.");
        }
        Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "Opening the world changed the save.");
        var many = Enumerable.Range(0, 70_000).Select(Mod).ToArray();
        Save(second, MaterialWorldSave.Capture(Vertical, SignedBounds, installed,
            [new(section, 17, installed.HandleOf(high))], many));
        var large = ReadV3(second);
        Check(large.Sections.Single().Voxels.Single().KeyIndex == 69_999 &&
            large.ResolveEdits(installed).Single().Handle == 70_008, "Wide on-disk key index truncated.");
        var shuffled = original with
        {
            MaterialKeys = original.MaterialKeys.Reverse().ToArray(),
            Sections = original.Sections.Reverse().Select(s => s with
            {
                Voxels = s.Voxels.Reverse().Select(v => v with { KeyIndex = original.MaterialKeys.Length - 1 - v.KeyIndex }).ToArray()
            }).ToArray()
        };
        Save(second, shuffled);
        var unordered = ReadV3(second);
        Save(second, MaterialWorldSave.Capture(unordered.World, SignedBounds, worldRegistry,
            unordered.ResolveEdits(worldRegistry), unordered.MaterialKeys));
        Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(second)), "Canonical output depends on input order.");
    }

    private static void InteractiveStreams(string directory, MaterialRegistry installed)
    {
        string path = Path.Combine(directory, "interactive-flat.json");
        var first = new Cell(-16, 44, -15);
        var second = first + new Cell(1, 0, 0);
        var coord = SectionCoord.FromCell(first);
        string high = Mod(69_999), other = Mod(65_535);
        using (var session = WorldSession.Open(path, Flat, "flat", DemoWorlds.Generators, installed, createV3: true))
        {
            var world = session.Terrain;
            world.Load(coord.Column, world.GenerateChunk(coord.Column));
            using var columns = new TerrainStreamer(world, (_, _) => { });
            using var sections = new SectionStreamer(world, null);
            uint a = session.Materials.HandleOf(high), b = session.Materials.HandleOf(other);
            Check(a > 65535 && columns.Edit(first, a) && sections.Edit(second, b), "Interactive wide placement.");
            Check(columns.Edit(first, 0) && columns.Edit(first, a), "Interactive wide removal/replacement.");
            world.Unload(coord.Column);
            world.Load(coord.Column, world.GenerateChunk(coord.Column));
            var vertices = world.BuildMesh(coord.Column);
            Check(world.Get(first) == a && world.Get(second) == b && new[] {a,b}.All(id =>
                vertices.Any(v => (v.Surface >> 3 & Vertex.SlotMask) == session.Materials[id].GpuSlot)), "Reloaded column mesh.");
            Check(session.Flush(), "Interactive v3 flush.");
        }
        foreach (var registry in new[] { Builtins, installed })
        {
            using var session = WorldSession.Open(path, Flat, "flat", DemoWorlds.Generators, registry);
            var world = session.Terrain;
            world.LoadSection(coord, world.GenerateSection(coord));
            uint a = world.Get(first), b = world.Get(second);
            Check(a != b && session.Materials[a].Key == high && session.Materials[b].Key == other, "Lost persistent key.");
            bool absent = registry == Builtins;
            Check((session.Materials[a].GpuSlot == session.Materials[b].GpuSlot) == absent, "Fallback alias.");
            var brick = VolumeBrick.At(coord, 0);
            var grid = VolumeGrid.Generate(world, brick, world.SnapshotVolumeEdits(brick));
            var mesh = VolumeSeams.Build(grid, Enumerable.Range(0, 6).Select(_ => Array.Empty<VolumeGrid>()).ToArray(), session.Materials);
            Check(new[] {a,b}.All(id => mesh.Any(v => (v.Surface >> 3 & Vertex.SlotMask) == session.Materials[id].GpuSlot)),
                "Restored volumetric mesh slot.");
            if (!absent) continue;
            using var stream = new SectionStreamer(world, null);
            Check(stream.Edit(second, a) && stream.Edit(second, b) && session.Flush(), "Resave distinct missing keys.");
        }
    }

    private static void Conversion(string directory)
    {
        string legacy = Path.Combine(directory, "legacy.json"), signed = Path.Combine(directory, "signed.json");
        Save(legacy, new WorldSave(1, Flat, 16, 48, [new(-1, -2, [new(4095, 0), new(4096, 8), new(12287, 0)])]));
        Save(signed, new SectionWorldSave(2, Vertical, 16, -1024, 3072,
            [new(-3, -64, -7, [new(0, 0), new(4095, 4)]), new(0, 191, 1, [new(4095, 8)])]));
        CheckConversion(legacy, Flat, [
            new(new(-1, 0, -2), 4095, 0), new(new(-1, 1, -2), 0, 8), new(new(-1, 2, -2), 4095, 0)]);
        CheckConversion(signed, Vertical, [
            new(new(-3, -64, -7), 0, 0), new(new(-3, -64, -7), 4095, 4), new(new(0, 191, 1), 4095, 8)]);

        string mapped = Path.Combine(directory, "mapped.json");
        File.WriteAllText(mapped, File.ReadAllText(legacy).Replace("\"material\": 8", "\"material\": 241", StringComparison.Ordinal));
        string output = mapped + ".v3", mapPath = mapped + ".map";
        Reject<InvalidDataException>(() => Migrate(mapped, output));
        File.WriteAllText(mapPath, """{"241":"absent:basalt"}""");
        WorldSaveMigration.Convert(mapped, output, DemoWorlds.Generators, Builtins, WorldSaveMigration.ReadMap(mapPath));
        Check(ReadV3(output).MaterialKeys.Contains("absent:basalt"), "Legacy manifest mapping lost.");
        foreach (string map in new[] { """{"01":"a:b"}""", """{"241":"a:b","241":"a:c"}""", """{"256":"a:b"}""",
            """{"1":"a:b"}""", """{"241":"voxelith:air"}""", """{"240":"a:b","241":"a:b"}""" })
        {
            File.WriteAllText(mapPath, map);
            Reject<InvalidDataException>(() => WorldSaveMigration.Convert(mapped, output + ".invalid",
                DemoWorlds.Generators, Builtins, WorldSaveMigration.ReadMap(mapPath)));
        }
        Check(!File.Exists(output + ".invalid"), "Bad map published a destination.");
    }

    private static void CheckConversion(string source, WorldDefinition world, MaterialEdit[] expected)
    {
        string output = source + ".v3";
        byte[] original = File.ReadAllBytes(source);
        Reject<IOException>(() => Migrate(source, source));
        Reject<IOException>(() => WorldSaveMigration.Convert(source, output, DemoWorlds.Generators, Builtins,
            beforeCommit: () => throw new IOException("injected")));
        Check(!File.Exists(output) && !Directory.EnumerateFiles(Path.GetDirectoryName(output)!, "*.tmp").Any(), "Failed transaction residue.");
        Reject<InvalidDataException>(() => WorldSaveMigration.Convert(source, output, DemoWorlds.Generators, Builtins,
            beforeCommit: () =>
            {
                string staged = Directory.GetFiles(Path.GetDirectoryName(output)!, Path.GetFileName(output) + ".*.tmp").Single();
                var json = JsonNode.Parse(File.ReadAllBytes(staged))!;
                json["sections"]![0]!["voxels"]![0]!["keyIndex"] = 1;
                File.WriteAllText(staged, json.ToJsonString());
            }));
        Check(!File.Exists(output), "Failed staged readback published a destination.");
        // A noncooperating writer creates the destination after staging. Rename must never replace it.
        Reject<IOException>(() => WorldSaveMigration.Convert(source, output, DemoWorlds.Generators, Builtins,
            beforeCommit: () => File.WriteAllText(output, "won race")));
        Check(File.ReadAllText(output) == "won race", "Overwrote racing destination.");
        output += ".fresh";
        Migrate(source, output);
        Reject<IOException>(() => Migrate(source, output));
        Check(original.AsSpan().SequenceEqual(File.ReadAllBytes(source)), "Migration changed the original file.");
        var saved = ReadV3(output);
        Check(saved.World == world && saved.ResolveEdits(Builtins).ToHashSet().SetEquals(expected), "Wrong edits after migration.");
        // Preserve unused declarations even when unrelated cells change in an interactive v3 session.
        var extra = saved.MaterialKeys.Append("absent:unused").ToArray();
        Save(output, saved with { MaterialKeys = extra });
        foreach (string file in new[] { output, source })
        {
            var withMod = new MaterialRegistry(Builtins.InteractiveEntries.Select(e =>
                new KeyValuePair<string, MaterialDefinition>(e.Key, e.Definition)).Append(new("quarry:ore", Ore)));
            using var session = WorldSession.Open(file, Flat, null, DemoWorlds.Generators, withMod);
            var terrain = session.Terrain;
            var cell = new Cell(2, 1, 1);
            var coord = SectionCoord.FromCell(cell);
            Check(!terrain.TryGet(cell, out _), "Unloaded section reported resident.");
            terrain.LoadSection(coord, terrain.GenerateSection(coord));
            long revision = terrain.EditRevision;
            uint current = terrain.Get(cell);
            var affected = new SectionCoord[4];
            foreach (uint bad in new uint[] { 255, 256, 65537, uint.MaxValue })
                Reject<InvalidDataException>(() => terrain.SetSection(cell, bad, affected));
            if (file == source)
                Reject<InvalidDataException>(() => terrain.SetSection(cell, session.Materials.HandleOf("quarry:ore"), affected));
            Check(terrain.EditRevision == revision && terrain.Get(cell) == current, "Rejected edit mutated terrain.");
            if (file == output)
                Check(terrain.SetSection(cell, session.Materials.HandleOf("quarry:ore"), affected) > 0 && session.Flush(), "Wide autosave failed.");
            Check(terrain.SetSection(cell, DemoMaterials.Marker, affected) > 0 && session.Flush(), "Interactive save failed.");
        }
        var resaved = ReadV3(output);
        Check(resaved.MaterialKeys.Contains("absent:unused") && resaved.ResolveEdits(Builtins.ForWorld(resaved.MaterialKeys))
            .ToHashSet().IsSupersetOf(expected), "V3 autosave lost a key or explicit override.");
        using var store = new WorldSaveStore(source);
        var savedLegacy = store.Load();
        Check(world == Flat ? savedLegacy is WorldSave : savedLegacy is SectionWorldSave, "Legacy autosave changed schema.");
        byte[] valid = File.ReadAllBytes(source);
        IWorldSnapshot unrepresentable = world == Flat ? new WorldSave(1, world, 16, 48, [new(0, 0, [new(0, 9)])]) :
            new SectionWorldSave(2, world, 16, -1024, 3072, [new(0, 0, 0, [new(0, 255)])]);
        Reject<InvalidDataException>(() => store.Save(unrepresentable));
        Check(valid.AsSpan().SequenceEqual(File.ReadAllBytes(source)), "Unrepresentable legacy write damaged save.");
    }

    private static void InvalidFiles(string directory)
    {
        string path = Path.Combine(directory, "invalid.json");
        var fixture = MaterialWorldSave.Capture(Vertical, SignedBounds, Builtins,
            [new(new(0, -1, 0), 0, 0), new(new(0, -1, 0), 1, 3)]);
        Save(path, fixture);
        string valid = File.ReadAllText(path);
        Action<JsonNode>[] corrupt = [
            root => root["schemaVersion"] = 4,
            root => root.AsObject().Remove("world"),
            root => root["world"]!.AsObject().Remove("seed"),
            root => root["sectionSize"] = 8,
            root => root["maxYExclusive"] = -2000,
            root => root["materialKeys"]![0] = "bad",
            root => root["materialKeys"]![0] = null,
            root => root["materialKeys"]![1] = root["materialKeys"]![0]!.DeepClone(),
            root => root["sections"]![0]!["x"] = int.MaxValue,
            root => root["sections"]![0]!["y"] = -65,
            root => root["sections"]!.AsArray().Add(root["sections"]![0]!.DeepClone()),
            root => root["sections"]![0]!["voxels"]![1]!["index"] = 0,
            root => root["sections"]![0]!["voxels"]![0]!["index"] = 4096,
            root => root["sections"]![0]!["voxels"]![0]!["keyIndex"] = -1,
            root => root["sections"]![0]!["voxels"]![0]!["keyIndex"] = 2,
            root => root["sections"]![0]!["voxels"]![0]!["keyIndex"] = "0",
            root => root["sections"]![0]!["voxels"]![0]!.AsObject().Remove("keyIndex"),
            root => root["sections"]![0]!["voxels"] = new JsonArray(),
            root => root["minY"] = -15 // Index zero in section -1 would reconstruct Y=-16.
        ];
        foreach (var mutate in corrupt)
        {
            var root = JsonNode.Parse(valid)!;
            mutate(root);
            Invalid(root.ToJsonString());
        }
        Invalid(valid.Replace("\"sectionSize\": 16,", "\"sectionSize\": 16,\"sectionSize\": 16,", StringComparison.Ordinal));
        Invalid(valid[..(valid.Length / 2)]);
        File.WriteAllText(path, valid.Replace("\"generatorVersion\": 1", "\"generatorVersion\": 99", StringComparison.Ordinal));
        Reject<InvalidDataException>(() => { using var session = DemoWorlds.Open(path, 0); });
        void Invalid(string text)
        {
            File.WriteAllText(path, text);
            Reject<InvalidDataException>(() => ReadV3(path));
            Check(File.ReadAllText(path) == text, "Invalid input was modified.");
        }
    }

    private static MaterialWorldSave ReadV3(string path)
    {
        using var store = new WorldSaveStore(path);
        return store.Load() as MaterialWorldSave ?? throw new InvalidOperationException("Expected v3.");
    }
    private static void Save(string path, IWorldSnapshot data)
    {
        using var store = new WorldSaveStore(path);
        store.Save(data);
    }
    private static void Migrate(string input, string output) => WorldSaveMigration.Convert(input, output, DemoWorlds.Generators, Builtins);
    private static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
