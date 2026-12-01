using System.Runtime.InteropServices;
using System.Text.Json;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Offline witnesses for the proposed boundaries. The production registry and save dispatch stay independent.
internal static class MaterialContractStudy
{
    private static readonly string[] Builtins = ["voxelith:air", "voxelith:grass", "voxelith:soil", "voxelith:stone",
        "voxelith:slate", "voxelith:snow", "voxelith:bark", "voxelith:leaves", "voxelith:marker"];
    private sealed record KeyedEdit(SectionCoord Section, int Index, int KeyIndex);
    private sealed record KeyedEdits(string[] Keys, KeyedEdit[] Edits);

    public static void Check()
    {
        var mods = Enumerable.Range(0, 400).Select(i => FormattableString.Invariant($"test:ore_{i:D3}")).ToArray();
        var registry = Freeze(mods);
        var reversed = Freeze(mods.Reverse());
        if (registry.Any(p => reversed[p.Key] != p.Value) || registry[mods[^1]] <= byte.MaxValue)
            throw new InvalidDataException("Registration order leaked into material IDs.");
        var shifted = Freeze(mods.Append("other:first"));
        if (shifted[mods[^1]] == registry[mods[^1]]) throw new InvalidDataException("Expected a transient ID change.");
        CheckLegacyEdits(mods[^1], shifted);
        CheckSurfaceWords();
        foreach (int distinct in new[] { 4, 32, 255, 400 }) CompareVotes(distinct);
        Console.WriteLine("Verified key order, missing-key recovery, v1/v2 edit addresses and packed surface fields.");
    }

    private static Dictionary<string, uint> Freeze(IEnumerable<string> modKeys)
    {
        var ids = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (string key in Builtins.Concat(modKeys.Order(StringComparer.Ordinal))) ids.Add(key, (uint)ids.Count);
        return ids;
    }

    // The disk dictionary indexes canonical strings. A missing definition can share a visual fallback,
    // while the per-key identity in an edit survives unload, serialization and reinstallation.
    private static void CheckLegacyEdits(string modKey, Dictionary<string, uint> reinstalled)
    {
        var legacy = new ChunkEdits(-4, 5, [new(4095, 0), new(4096, 8)]);
        var signed = new SectionEdits(-2, -3, 7, [new(17, 0), new(4095, 4)]);
        var diskKeys = new[] { Builtins[0], Builtins[4], Builtins[8], modKey, "absent:other" };
        var edits = new List<KeyedEdit>();
        foreach (var edit in legacy.Voxels)
        {
            var (y, index) = edit.SectionAddress;
            edits.Add(new(new(legacy.X, y, legacy.Z), index, Array.IndexOf(diskKeys, Builtins[edit.Material])));
        }
        edits.AddRange(signed.Voxels.Select(e => new KeyedEdit(signed.Coord, e.Index, Array.IndexOf(diskKeys, Builtins[e.Material]))));
        edits.Add(new(signed.Coord, 18, 3));
        edits.Add(new(signed.Coord, 19, 4));
        var data = new KeyedEdits(diskKeys, edits.ToArray());
        var missingWorld = JsonSerializer.Deserialize<KeyedEdits>(JsonSerializer.SerializeToUtf8Bytes(data))!;
        // Recreate a session with both missing names assigned different opaque placeholder handles.
        var missingRegistry = Freeze(missingWorld.Keys.Except(Builtins, StringComparer.Ordinal));
        string[] namesByHandle = missingRegistry.OrderBy(p => p.Value).Select(p => p.Key).ToArray();
        var installed = Freeze([]);
        const uint missingVisual = 0xff;
        uint VisualSlot(uint handle) => installed.GetValueOrDefault(namesByHandle[handle], missingVisual);
        if (missingRegistry[modKey] == missingRegistry["absent:other"] ||
            VisualSlot(missingRegistry[modKey]) != missingVisual || VisualSlot(missingRegistry["absent:other"]) != missingVisual ||
            VisualSlot(missingRegistry[Builtins[0]]) != 0)
            throw new InvalidDataException("Missing materials lost their identity or air semantics.");
        var roundTrip = missingWorld.Edits.Select(edit =>
        {
            uint id = missingRegistry[missingWorld.Keys[edit.KeyIndex]];
            return (edit.Section, edit.Index, Key: namesByHandle[id]);
        }).ToArray();
        (SectionCoord, int, string)[] expected = [
            (new(-4, 0, 5), 4095, Builtins[0]), (new(-4, 1, 5), 0, Builtins[8]),
            (signed.Coord, 17, Builtins[0]), (signed.Coord, 4095, Builtins[4]),
            (signed.Coord, 18, modKey), (signed.Coord, 19, "absent:other")];
        if (!roundTrip.SequenceEqual(expected) || reinstalled[roundTrip[4].Key] <= byte.MaxValue)
            throw new InvalidDataException("Changed edit identity after key dictionary roundtrip.");
    }

    private static void CheckSurfaceWords()
    {
        foreach (uint slot in new uint[] { 0, 1, 255, 256, 65535, 65536, 0xffffff })
        for (uint level = 0; level < 16; level++)
        for (uint face = 0; face < Mesher.DirectionCount; face++)
        {
            uint surface = level << 27 | slot << 3 | face;
            if ((surface & 7) != face || ((surface >> 3) & 0xffffff) != slot || ((surface >> 27) & 15) != level ||
                (surface & Vertex.CrosshairOutline) != 0)
                throw new InvalidDataException("Terrain surface fields collided.");
        }
    }

    private static void CompareVotes(int distinct)
    {
        // Use the same non-air votes in both orders. The affine mapping preserves the baseline tie rank.
        int sampleCount = Math.Max(64, distinct * 2);
        var wide = new uint[sampleCount];
        for (int i = 0; i < wide.Length; i++) wide[i] = (uint)(i % distinct + 1) * 65537;
        uint reference = wide.GroupBy(id => id).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        var counts = new Dictionary<uint, int>(distinct);
        long Sparse()
        {
            counts.Clear();
            int best = 0;
            uint winner = 0;
            foreach (uint id in wide)
            {
                ref int value = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, id, out _);
                value++;
                if (value > best || (value == best && id < winner)) (winner, best) = (id, value);
            }
            return winner;
        }
        if (Sparse() != reference) throw new InvalidDataException("Wide vote mismatch.");
        Array.Reverse(wide);
        if (Sparse() != reference) throw new InvalidDataException("Tie depends on sample order.");
        double sparseUs = MaterialStorageStudy.MedianMicroseconds(Sparse, 1024);
        string legacyNs = "n/a";
        if (distinct <= byte.MaxValue)
        {
            var narrow = wide.Select(id => checked((byte)(id / 65537))).ToArray();
            int[] oldCounts = new int[256];
            byte[] touched = new byte[256];
            long Legacy()
            {
                int used = 0;
                foreach (byte id in narrow)
                    if (oldCounts[id]++ == 0) touched[used++] = id;
                int best = 0;
                byte winner = 0;
                foreach (byte id in touched.AsSpan(0, used))
                {
                    if (oldCounts[id] > best || (oldCounts[id] == best && id < winner)) (best, winner) = (oldCounts[id], id);
                    oldCounts[id] = 0;
                }
                return winner;
            }
            if (Legacy() * 65537 != reference) throw new InvalidDataException("Legacy tie changed.");
            legacyNs = FormattableString.Invariant($"{1000 * MaterialStorageStudy.MedianMicroseconds(Legacy, 1024) / wide.Length:F2}");
        }
        Console.WriteLine(FormattableString.Invariant($"votes {distinct} IDs, {wide.Length} samples: legacy/sparse {legacyNs}/{1000 * sparseUs / wide.Length:F2} ns/vote"));
    }
}
