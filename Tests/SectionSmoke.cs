using System.Diagnostics;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class SectionSmoke
{
    public static int Run()
    {
        var terrain = new Terrain(new SignedWorld(), retainUnloadedEdits: true);
        foreach (var (world, section, local) in new[] { (-17, -2, 15), (-16, -1, 0), (-1, -1, 15), (0, 0, 0), (16, 1, 0) })
        {
            var cell = new Cell(world, world, world);
            Require(SectionCoord.FromCell(cell) == new SectionCoord(section, section, section) &&
                SectionCoord.Local(world) == local, "Signed section address");
        }

        var below = new SectionCoord(0, -1, 0);
        var above = new SectionCoord(0, 0, 0);
        Require(terrain.GetSection(below).State == SectionState.Unknown &&
            !terrain.TryGet(new(0, -1, 0), out _) && terrain.TryGet(new(0, -18, 0), out var air) &&
            air == VoxelMaterial.Air, "Unknown and out-of-world air");
        terrain.LoadSection(below, terrain.GenerateSection(below));
        terrain.LoadSection(above, terrain.GenerateSection(above));
        Require(terrain.GetSection(below).State == SectionState.Uniform &&
            terrain.GetSection(above).State == SectionState.Empty &&
            terrain.TryGet(new(0, 0, 0), out _), "Uniform and known empty storage");

        var corner = new Cell(0, -1, 0);
        var west = new SectionCoord(-1, -1, 0);
        var north = new SectionCoord(0, -1, -1);
        terrain.LoadSection(west, terrain.GenerateSection(west));
        terrain.LoadSection(north, terrain.GenerateSection(north));
        var snapshot = terrain.SnapshotSection(below);
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        int count = terrain.SetSection(corner, VoxelMaterial.Air, affected);
        Require(count == 4 && affected[0] == below &&
            affected[..count].ToArray().ToHashSet().SetEquals([below, above, west, north]), "Three axial corner dependencies");
        Require(snapshot.IsSolid(0, 15, 0) && !terrain.SnapshotSection(above).IsSolid(0, -1, 0) &&
            terrain.GetSection(below).State == SectionState.Mixed, "Immutable snapshots and updated lower halo");
        Require(terrain.UnloadSection(below) && terrain.GetSection(below).State == SectionState.Unknown,
            "Independent section eviction");
        terrain.LoadSection(below, terrain.GenerateSection(below));
        Require(terrain.Get(corner) == VoxelMaterial.Air, "Signed section edit survives eviction");
        terrain.SetSection(corner, DemoMaterials.Stone, affected);
        Require(terrain.GetSection(below).State == SectionState.Uniform, "Reverted section becomes uniform again");

        var full = new Terrain(new SignedWorld());
        foreach (var coord in new ChunkCoord[] { new(0, 0), new(-1, 0), new(0, -1) })
            full.Load(coord, full.GenerateChunk(coord));
        MeshingSmoke.CheckCoverage(DenseChunkReference.Read(full, new(0, 0)), full.BuildMesh(new(0, 0)), full.Bounds.MinY);
        CheckLegacyGenerators();
        CheckStaleMeshPublication();
        Console.WriteLine("Section smoke passed: signed addresses, sparse states, legacy reference coverage and stale mesh rejection.");
        return 0;
    }

    private static void CheckLegacyGenerators()
    {
        foreach (ITerrainGenerator generator in new ITerrainGenerator[] { new Hills(1337), new FlatTerrain(1337), new AlpineTerrain(1337) })
        {
            var terrain = new Terrain(generator);
            ChunkCoord[] coords = [new(-1, -1), new(0, -1), new(-1, 0), new(0, 0), new(8, -9)];
            var reference = coords.ToDictionary(coord => coord, coord => DenseChunkReference.Generate(generator, coord));
            var generated = new SectionData[coords.Length][];
            Parallel.For(0, coords.Length, i => generated[i] = terrain.GenerateChunk(coords[i]));
            for (int i = coords.Length - 1; i >= 0; i--)
                terrain.Load(coords[i], generated[i]);

            foreach (var coord in coords)
            {
                var actual = DenseChunkReference.Read(terrain, coord);
                var expected = new ChunkNeighborhood(coord, reference[coord], reference.GetValueOrDefault(coord.Offset(-1, 0)),
                    reference.GetValueOrDefault(coord.Offset(1, 0)), reference.GetValueOrDefault(coord.Offset(0, -1)),
                    reference.GetValueOrDefault(coord.Offset(0, 1)), generator.Height);
                Require(actual.Center.AsSpan().SequenceEqual(expected.Center), $"Legacy voxel data for {generator.GetType().Name}");
                MeshingSmoke.CheckCoverage(expected, terrain.BuildMesh(coord));
            }
        }
    }

    private static void CheckStaleMeshPublication()
    {
        var terrain = new Terrain(new FlatTerrain(1337), retainUnloadedEdits: true);
        var eye = new Vector3(8, 24, 8);
        Dictionary<ChunkCoord, Vertex[]>? expected = null;
        HashSet<ChunkCoord> verified = [];
        using var streamer = new TerrainStreamer(terrain, (coord, mesh) =>
        {
            if (expected == null)
                return;
            Require(expected.TryGetValue(coord, out var current) && mesh.AsSpan().SequenceEqual(current),
                "A stale own or neighbor mesh was published");
            verified.Add(coord);
        }, incremental: true, batched: true);
        streamer.SetDetailRadius(1);
        StepUntil(() => streamer.IsSettled, TerrainStreamer.UploadLimit);

        var corner = new Cell(15, 15, 15);
        Require(streamer.Edit(corner, VoxelMaterial.Air), "First edit");
        StepUntil(() => streamer.ReadyUploads == 3, 0);
        Require(streamer.Edit(corner with { Y = 16 }, VoxelMaterial.Air), "Edit across the vertical boundary");
        Require(streamer.Edit(corner with { X = 16 }, VoxelMaterial.Air), "Edit in the adjacent column");
        expected = new ChunkCoord[] { new(0, 0), new(1, 0), new(0, 1), new(1, 1) }
            .ToDictionary(coord => coord, terrain.BuildMesh);
        StepUntil(() => streamer.IsSettled, TerrainStreamer.UploadLimit);
        Require(verified.SetEquals(expected.Keys), "All affected columns were republished");

        void StepUntil(Func<bool> done, int budget)
        {
            var timer = Stopwatch.StartNew();
            FramePhases phases = default;
            while (!done())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(10))
                    throw new TimeoutException("Section streaming smoke did not reach its target state.");
                streamer.Tick(eye, ref phases, budget);
                Thread.Sleep(1);
            }
        }
    }

    private static void Require(bool condition, string subject)
    {
        if (!condition)
            throw new InvalidOperationException($"Section smoke failed: {subject}.");
    }

    private sealed class SignedWorld : ISectionGenerator
    {
        public WorldBounds Bounds => new(-17, 19);
        public Material Sample(Cell cell) => cell.Y is >= -16 and < 0 ? DemoMaterials.Stone : VoxelMaterial.Air;
    }
}
