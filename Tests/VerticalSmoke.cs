using System.Diagnostics;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VerticalSmoke
{
    private const int Seed = 1337;
    private static readonly Cell Lower = new(0, 319, -3);
    private static readonly Cell Upper = Lower with { Y = 320 };
    private static readonly Vector3 AtSeam = new(1, 320, 3);
    private static readonly Vector3 Below = new(1, -115, 3);

    public static int Run()
    {
        VerifyGenerator();
        VerifyWindow();
        VerifySave();
        Console.WriteLine("Vertical smoke passed: deterministic terrain, signed bounds, hysteresis, fast XYZ travel, " +
            "unknown faces, stale work, vertical seam edits, residency limits and v2 save recovery.");
        return 0;
    }

    private static void VerifyGenerator()
    {
        ISectionGenerator generator = new VerticalTerrain(Seed);
        ISectionGenerator other = new VerticalTerrain(Seed);
        var first = new Terrain(generator);
        var second = new Terrain(other);
        var expected = new[] { SectionState.Uniform, SectionState.Mixed, SectionState.Mixed, SectionState.Empty };
        var samples = new[] { new SectionCoord(-1, -55, 0), SectionCoord.FromCell(Lower),
            SectionCoord.FromCell(Upper), new SectionCoord(-1, 60, 0) };
        for (int section = 0; section < samples.Length; section++)
        {
            var coord = samples[section];
            var data = first.GenerateSection(coord);
            var repeated = second.GenerateSection(coord);
            Require(data.State == expected[section], "Unexpected generated storage state.");
            var origin = coord.Origin;
            for (int y = 0; y < Terrain.ChunkSize; y++)
            for (int z = 0; z < Terrain.ChunkSize; z++)
            for (int x = 0; x < Terrain.ChunkSize; x++)
            {
                var cell = origin + new Cell(x, y, z);
                int index = SectionCoord.Index(cell);
                Require(data.Get(index) == repeated.Get(index) && data.Get(index) == generator.Sample(cell),
                    "Section generation disagrees with direct or repeated sampling.");
            }
        }

        int summits = 0, caves = 0, overhangs = 0;
        for (int z = -96; z <= 96; z += 4)
        for (int x = -96; x <= 96; x += 4)
        {
            if (generator.Sample(new(x, 220, z)) != VoxelMaterial.Air) summits++;
            if (generator.Sample(new(x, -224, z)) == VoxelMaterial.Air) caves++;
            for (int y = 126; y <= 164; y++)
                if (generator.Sample(new(x, y, z)) != VoxelMaterial.Air &&
                    generator.Sample(new(x, y - 1, z)) == VoxelMaterial.Air)
                    overhangs++;
        }
        Require(summits > 0 && caves > 0 && overhangs > 0 && generator.Sample(new(0, 300, -3)) == VoxelMaterial.Air &&
            generator.Sample(Upper) == DemoMaterials.Slate, "The technical world missed a required feature.");

        var exposed = SectionCoord.FromCell(Lower);
        first.LoadSection(exposed, first.GenerateSection(exposed));
        Require(first.GetSection(exposed.Offset(new(0, 1, 0))).State == SectionState.Unknown &&
            !first.TryGet(Upper, out _) && first.TryGet(new(0, generator.Bounds.MinY - 1, 0), out var outside) &&
            outside == VoxelMaterial.Air, "Unknown data and the world boundary were conflated.");
        var originAbove = Upper.Position + new Vector3(.5f, .5f, .5f);
        Require(first.Cast(originAbove, -Vector3.UnitY, 8, stopAtUnknown: true) == null &&
            first.Cast(originAbove, -Vector3.UnitY, 8)?.Hit == Lower, "Raycast did not stop at an unknown section.");
        Require(!HasFace(Mesher.Build(first.SnapshotSection(exposed) with { HideUnknownFaces = true }), exposed, Lower, 2),
            "An unknown upper neighbor exposed a false +Y face.");

        foreach (string id in new[] { DemoWorlds.Reference, DemoWorlds.Alpine })
        {
            var legacy = new Terrain(DemoWorlds.Generators.Create(new(Seed, id, 1)));
            var coord = new ChunkCoord(-2, -3);
            var column = legacy.GenerateChunk(coord);
            for (int y = 0; y < column.Length; y++)
            {
                var section = legacy.GenerateSection(new(coord.X, y, coord.Z));
                Require(section.State == column[y].State, "Section storage changed the legacy generator classification.");
                for (int i = 0; i < SectionData.Volume; i++)
                    Require(section.Get(i) == column[y].Get(i), "The opt-in section window changed a legacy voxel.");
            }
        }
    }

    private static void VerifyWindow()
    {
        foreach (bool tall in new[] { false, true })
        {
            var world = new Terrain(new VerticalTerrain(Seed, tall), retainUnloadedEdits: true);
            var geometry = new Dictionary<SectionCoord, Vertex[]>();
            using var streamer = new SectionStreamer(world, (coord, vertices) =>
            {
                if (vertices.Length == 0) geometry.Remove(coord);
                else geometry[coord] = vertices;
            });
            streamer.SetRadii(1, 1);
            Settle(world, streamer, AtSeam + new Vector3(0, -1, 0));
            Require(world.ResidentSections == 27 && streamer.PublishedCount == 27 &&
                geometry.Count < streamer.PublishedCount, "Voxel residency and render publication do not agree.");
            long loaded = streamer.Loaded, evicted = streamer.Evicted;
            for (int i = 0; i < 10; i++)
                Tick(world, streamer, AtSeam + new Vector3(0, i % 2 == 0 ? 1 : -1, 0));
            Require(streamer.Loaded == loaded && streamer.Evicted == evicted, "Vertical hysteresis thrashed at a seam.");
            Settle(world, streamer, AtSeam + new Vector3(0, 3, 0));
            Require(streamer.Loaded == loaded + 9 && streamer.Evicted == evicted + 9,
                "A one-layer move did not retain the overlapping slab.");

            var lowerCoord = SectionCoord.FromCell(Lower);
            var upperCoord = SectionCoord.FromCell(Upper);
            Require(!HasFace(geometry.GetValueOrDefault(lowerCoord, []), lowerCoord, Lower, 2),
                "An internal vertical face was exposed.");
            Require(streamer.Edit(Upper, VoxelMaterial.Air), "Could not remove the upper seam voxel.");
            Tick(world, streamer, AtSeam, budget: 0);
            Require(streamer.MeshJobs > 0 && !streamer.IsCurrent(lowerCoord) && !streamer.IsCurrent(upperCoord),
                "The edit did not dirty both sections and schedule a mesh.");
            long discarded = streamer.DiscardedMeshes;
            Require(streamer.Edit(Upper, DemoMaterials.Marker), "Could not replace the fixture during meshing.");
            Settle(world, streamer, AtSeam);
            Require(streamer.DiscardedMeshes > discarded && world.Get(Upper) == DemoMaterials.Marker &&
                !HasFace(geometry.GetValueOrDefault(lowerCoord, []), lowerCoord, Lower, 2),
                "A stale asynchronous mesh survived an adjacent edit.");
            Require(streamer.Edit(Upper, VoxelMaterial.Air), "Could not clear the seam voxel.");
            Settle(world, streamer, AtSeam);
            Require(HasFace(geometry.GetValueOrDefault(lowerCoord, []), lowerCoord, Lower, 2),
                "Removing the upper voxel failed to expose the lower face.");
            var expectedLowerMesh = geometry[lowerCoord];

            for (int i = 1; i <= 12; i++)
            {
                Tick(world, streamer, AtSeam with { X = i * 36 });
                Tick(world, streamer, AtSeam with { Y = -i * 34 });
                Tick(world, streamer, new(-i * 49, 700 + i * 34, i * 51));
            }
            Settle(world, streamer, Below);
            Require(!world.TryGet(Upper, out _) && !geometry.ContainsKey(upperCoord), "An old section survived eviction.");
            Settle(world, streamer, AtSeam);
            Require(world.TryGet(Upper, out var air) && air == VoxelMaterial.Air &&
                expectedLowerMesh.AsSpan().SequenceEqual(geometry.GetValueOrDefault(lowerCoord, [])),
                "Unload/reload lost the edit or adjacent coverage.");

            streamer.SetRadii(1, 3);
            Settle(world, streamer, new(1, world.Bounds.MinY + 1, 3));
            Require(world.ResidentSections == 36, "Lower bound did not clip the requested vertical slab.");
            Settle(world, streamer, new(1, world.Bounds.MaxYExclusive + 100, 3));
            Require(world.ResidentSections == 0 && geometry.Count == 0, "Outside the world still retained sections.");
        }
    }

    private static void VerifySave()
    {
        string path = Path.Combine("obj", $"vertical-smoke-{Guid.NewGuid():N}.json");
        var deep = new Cell(-1, -513, -1);
        try
        {
            using (var session = DemoWorlds.Open(path, Seed, DemoWorlds.Vertical))
            using (var streamer = new SectionStreamer(session.Terrain, (_, _) => { }))
            {
                streamer.SetRadii(0, 1);
                Settle(session.Terrain, streamer, Upper.Position);
                Require(streamer.Edit(Upper, VoxelMaterial.Air), "Could not record explicit air.");
                Settle(session.Terrain, streamer, deep.Position);
                Require(streamer.Edit(deep, DemoMaterials.Marker) && session.Flush(), "Could not save the world.");
            }
            byte[] written = File.ReadAllBytes(path);
            using (var store = new WorldSaveStore(path))
            {
                Require(store.Load() is SectionWorldSave { MinY: -1024, MaxYExclusive: 3072 } saved &&
                    saved.Sections.Any(section => section.Y < 0) && saved.Sections.Any(section => section.Y > 0),
                    "v2 did not store explicit signed section addresses and world bounds.");
                // Inject invalid disk input directly; the writer also refuses duplicate sections.
                var invalid = System.Text.Json.Nodes.JsonNode.Parse(written)!;
                var sections = invalid["sections"]!.AsArray();
                sections.Add(sections[0]!.DeepClone());
                File.WriteAllText(path, invalid.ToJsonString());
                try
                {
                    store.Load();
                    throw new InvalidOperationException("The loader accepted a duplicate v2 section.");
                }
                catch (InvalidDataException) { }
            }
            File.WriteAllBytes(path, written);
            using (var session = DemoWorlds.Open(path, 0, beforeCommit: () => throw new IOException("Simulated v2 write failure.")))
            using (var streamer = new SectionStreamer(session.Terrain, (_, _) => { }))
            {
                Require(session.Definition.Seed == Seed, "The restored generator seed was lost.");
                streamer.SetRadii(0, 1);
                Settle(session.Terrain, streamer, deep.Position);
                Require(session.Terrain.Get(deep) == DemoMaterials.Marker, "The negative section edit was lost.");
                Settle(session.Terrain, streamer, Upper.Position);
                Require(session.Terrain.Get(Upper) == VoxelMaterial.Air && streamer.Edit(Upper, DemoMaterials.Stone) &&
                    !session.Flush(), "Explicit air or the interrupted save was not recovered.");
            }
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(written), "A failed v2 write changed the previous save.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }

    private static bool HasFace(Vertex[] vertices, SectionCoord section, Cell cell, int face)
    {
        Vector3 point = cell.Position - section.Origin.Position + new Vector3(.5f) + Mesher.FaceNormal(face).Position * .5f;
        for (int i = 0; i < vertices.Length; i += 6)
        {
            if ((vertices[i].Surface & 7) != face) continue;
            var a = vertices[i].Position;
            var b = vertices[i + 2].Position;
            var lo = Vector3.Min(a, b);
            var hi = Vector3.Max(a, b);
            if (Vector3.Clamp(point, lo, hi) == point) return true;
        }
        return false;
    }

    private static void Settle(Terrain world, SectionStreamer streamer, Vector3 eye)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Tick(world, streamer, eye);
            if (streamer.IsSettled) return;
            Thread.Sleep(1);
        } while (timer.Elapsed < TimeSpan.FromSeconds(15));
        throw new TimeoutException("Vertical detail did not settle.");
    }

    private static void Tick(Terrain world, SectionStreamer streamer, Vector3 eye, int budget = SectionStreamer.PublishLimit)
    {
        FramePhases phases = default;
        int published = streamer.Tick(eye, ref phases, budget);
        Require(world.ResidentSections <= streamer.TargetCount && streamer.PublishedCount <= world.ResidentSections &&
            streamer.InFlight <= SectionStreamer.JobLimit && published <= budget, "Section budget was exceeded.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
