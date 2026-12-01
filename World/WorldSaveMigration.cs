using System.Globalization;
using System.Text.Json;

namespace Voxelith.World;

internal static class WorldSaveMigration
{
    public static void Convert(string source, string destination, GeneratorRegistry generators, MaterialRegistry installed,
        IReadOnlyDictionary<byte, string>? legacyMap = null, Action? beforeCommit = null)
    {
        string input = Path.GetFullPath(source), output = Path.GetFullPath(destination);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (File.Exists(output) || Directory.Exists(output) || string.Equals(input, output, comparison) ||
            string.Equals(input + ".lock", output, comparison) || string.Equals(output + ".lock", input, comparison))
            throw new IOException("Conversion requires a separate, new destination file.");
        if (!File.Exists(input)) throw new FileNotFoundException("Missing source save.", input);
        using var sourceStore = new WorldSaveStore(input);
        var original = sourceStore.Load() ?? throw new FileNotFoundException("Missing source save.", input);
        var generator = generators.CreateSections(original.World);
        var bounds = generator.Bounds;
        switch (original)
        {
            case WorldSave v1 when generator is LegacySectionGenerator && bounds == new WorldBounds(0, v1.ChunkHeight): break;
            case SectionWorldSave v2 when generator is not LegacySectionGenerator && bounds == new WorldBounds(v2.MinY, v2.MaxYExclusive): break;
            case MaterialWorldSave: throw new InvalidDataException("This world is already v3.");
            default: throw new InvalidDataException("Legacy schema or world bounds differ from the generator.");
        }

        var keys = new string?[256];
        for (byte i = 0; MaterialRegistry.IsHistorical(i); i++) keys[i] = MaterialRegistry.HistoricalKey(i);
        if (legacyMap != null)
        {
            var unique = keys.OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var (id, key) in legacyMap)
            {
                MaterialRegistry.ValidateKey(key);
                if (keys[id] != null || !unique.Add(key))
                    throw new InvalidDataException($"Legacy mapping redefines a reserved or duplicate identity at {id}.");
                keys[id] = key;
            }
        }
        var registry = installed.ForWorld(keys.OfType<string>().ToArray());
        string Key(byte id, SectionCoord section, int index) => keys[id] ??
            throw new InvalidDataException($"Legacy material {id} in section {section}, index {index}, needs an explicit compatibility map.");
        var edits = LegacyEdits(original).Select(e => new MaterialEdit(e.Section, e.Index,
            registry.HandleOf(Key(e.Id, e.Section, e.Index))));
        var converted = MaterialWorldSave.Capture(original.World, bounds, registry, edits);
        using var destinationStore = new WorldSaveStore(output, beforeCommit);
        destinationStore.CreateConverted(converted, staged =>
        {
            if (staged.World != original.World || staged.MinY != bounds.MinY || staged.MaxYExclusive != bounds.MaxYExclusive ||
                !staged.MaterialKeys.SequenceEqual(converted.MaterialKeys, StringComparer.Ordinal))
                throw new InvalidDataException("Staged world definition or material dictionary changed during conversion.");
            var restored = staged.ResolveEdits(registry).ToDictionary(e => (e.Section, e.Index), e => registry[e.Handle].Key);
            foreach (var (coord, index, id) in LegacyEdits(original))
                if (!restored.Remove((coord, index), out var actual) || actual != Key(id, coord, index))
                    throw new InvalidDataException("Staged edits differ from the source save.");
            if (restored.Count != 0) throw new InvalidDataException("Extra staged edits.");
        });
    }

    private static IEnumerable<(SectionCoord Section, int Index, byte Id)> LegacyEdits(IWorldSnapshot original)
    {
        if (original is WorldSave v1)
        {
            foreach (var chunk in v1.Chunks)
            foreach (var edit in chunk.Voxels)
            {
                var (y, index) = edit.SectionAddress;
                yield return (new(chunk.X, y, chunk.Z), index, checked((byte)edit.Material));
            }
        }
        else
        {
            foreach (var section in ((SectionWorldSave)original).Sections)
            foreach (var edit in section.Voxels)
                yield return (section.Coord, edit.Index, edit.Material);
        }
    }

    public static Dictionary<byte, string> ReadMap(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > 256 * 1024) throw new InvalidDataException("Legacy material map is too large.");
        try
        {
            using var json = JsonDocument.Parse(input, new() { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a JSON material map.");
            var map = new Dictionary<byte, string>();
            foreach (var item in json.RootElement.EnumerateObject())
            {
                if (!byte.TryParse(item.Name, NumberStyles.None, CultureInfo.InvariantCulture, out byte id) ||
                    item.Name != id.ToString(CultureInfo.InvariantCulture) || item.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Expected a legacy byte ID mapped to a material key.");
                map.Add(id, item.Value.GetString()!);
            }
            return map;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid legacy material map.", ex); }
    }
}
