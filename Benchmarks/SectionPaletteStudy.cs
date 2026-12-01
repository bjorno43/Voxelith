using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// CPU fixture: resolved wide materials stop at the quad sink.
internal static class SectionPaletteStudy
{
    private static readonly int[] Counts = [1, 2, 17, 255, 256, 257, 2049, 2559, 2560, 4096];

    private sealed class DiverseWorld : ISectionGenerator
    {
        public WorldBounds Bounds => new(-32, 32);
        public byte Sample(Cell cell) => throw new InvalidOperationException("Wide CPU fixture.");
        public uint SampleHandle(Cell cell)
        {
            var coord = SectionCoord.FromCell(cell);
            int k = Counts[((coord.X + 2) + 4 * (coord.Z + 2) + 16 * (coord.Y + 2)) % Counts.Length];
            int i = ((SectionCoord.Index(cell) * 1637) & 4095) % k;
            return i == 1 ? 0u : (uint)(i + 1) << 16 | 7u;
        }
    }

    private sealed class Totals { public int Quads; public ulong Materials; }
    private readonly record struct CountQuads(Totals Totals) : IQuadSink
    {
        public void Quad(uint handle, int side, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            Totals.Quads++;
            Totals.Materials += handle;
        }
    }

    public static int Run()
    {
        Environment.SetEnvironmentVariable("VOXELITH_SECTION_METRICS", "1");
        SectionWorkStudy.Begin();
        var world = new Terrain(new DiverseWorld());
        var coords = new List<SectionCoord>();
        var layouts = new SortedDictionary<int, (int Bits, int Payload, int Sections)>();
        long startBytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int y = -2; y < 2; y++)
        for (int z = -2; z < 2; z++)
        for (int x = -2; x < 2; x++)
        {
            var coord = new SectionCoord(x, y, z);
            var section = world.GenerateSection(coord);
            world.LoadSection(coord, section);
            coords.Add(coord);
            layouts[section.Diversity] = (section.Bits, section.PayloadBytes, layouts.GetValueOrDefault(section.Diversity).Sections + 1);
        }
        double generationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long generationBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        var resident = world.MeasureSectionStorage();
        var sink = new CountQuads(new Totals());
        var snapshots = coords.Select(world.SnapshotSection).ToArray();
        var passes = new List<object>();
        int[] widths = new int[17];
        for (int repeat = 0; repeat < 6; repeat++)
        {
            Array.Clear(widths);
            sink.Totals.Quads = 0;
            sink.Totals.Materials = 0;
            start = Stopwatch.GetTimestamp();
            startBytes = GC.GetAllocatedBytesForCurrentThread();
            foreach (var section in snapshots)
            {
                using var sample = SectionWorkStudy.Measure(SectionWorkStudy.Phase.Mesh);
                widths[SectionMeshWork.Visit(section, sink)]++;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            passes.Add(new { Repeat = repeat, Ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds, Bytes = allocated,
                ByteTasks = widths[8], UshortTasks = widths[16], sink.Totals.Quads, sink.Totals.Materials });
        }

        // Keep 129 versions live. Every edit uses an existing material with many occurrences.
        var versions = new SectionData[129];
        var alternating = new uint[SectionData.Volume];
        for (int i = 0; i < alternating.Length; i++) alternating[i] = 65537u + (uint)(i & 1);
        versions[0] = SectionData.Pack(alternating);
        startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < versions.Length; i++)
            versions[i] = versions[i - 1].WithEdit(i * 2, 65538);
        long versionBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        if (versions[0].Get(256) != 65537 || versions[^1].Get(256) != 65538)
            throw new InvalidDataException("Edit changed a retained snapshot.");
        var result = new
        {
            Sections = coords.Count, Layouts = layouts.Select(p => new { Count = p.Key, p.Value.Bits, p.Value.Payload, p.Value.Sections }),
            GenerationAndInstallMs = generationMs, GenerationAndInstallAllocated = generationBytes,
            resident.VoxelPayloadBytes, resident.ResidentKeyValueBytes,
            DenseUintMixedPayloadBytes = (long)resident.Mixed * SectionData.Volume * sizeof(uint),
            InlineBytes = Unsafe.SizeOf<SectionData>(), NeighborhoodBytes = Unsafe.SizeOf<SectionNeighborhood>(),
            Snapshots = snapshots.Length, VersionCount = versions.Length, VersionEditArraysAllocated = versionBytes,
            VersionDirectoryPayload = versions.Length * Unsafe.SizeOf<SectionData>(), Passes = passes, Work = SectionWorkStudy.Report()
        };
        GC.KeepAlive(versions);
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
