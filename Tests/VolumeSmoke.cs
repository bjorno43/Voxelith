using System.Diagnostics;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumeSmoke
{
    public static int Run()
    {
        VerifySeams();
        VolumeSeamGeometrySmoke.Run();
        VolumeLod6Smoke.Run();
#if VOLUME_QUALITY_PILOT
        VolumeErrorSmoke.Run();
#endif
        LegacyVolumeSmoke.Run();
        VerifySampling();
        VerifyPublication();
        VerifySave();
        Console.WriteLine("Volume smoke passed: triangle coverage on six LOD seams, signed bounds, atomic coverage, " +
            "reversals and teleports, stale work, and v2 seam edits.");
        return 0;
    }

    private static void VerifySeams()
    {
        var solid = new Terrain(new SolidGenerator());
        var coarse = VolumeBrick.At(new(0, 0, 0), 1);
        var coarseGrid = VolumeGrid.Generate(solid, coarse, new Dictionary<Cell, MaterialHandle>());
        Require(coarseGrid.State == SectionState.Uniform && coarseGrid.PayloadBytes == 0, "A homogeneous brick used a dense grid.");
        for (int side = 0; side < Mesher.DirectionCount; side++)
        {
            var adjacent = coarse.First.Offset(VolumeSeams.Outside(side, coarse.Span, 0, 0));
            var fine = VolumeBrick.At(adjacent, 0);
            var cells = new Material[SectionData.Volume];
            for (int z = 0; z < 16; z++)
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                if ((x + y + z) % 2 == 0)
                    cells[Terrain.Offset(x, y, z)] = DemoMaterials.Stone;
            var fineGrid = new VolumeGrid(fine, SectionData.Pack(cells));
            var a = VolumeSeams.Build(coarseGrid, Sides(side, fineGrid));
            var b = VolumeSeams.Build(fineGrid, Sides(side ^ 1, coarseGrid));
            int face = (side & 1) == 0 ? coarse.Size : 0;
            var normal = Mesher.FaceNormal(side);
            for (int v = 0; v < 16; v++)
            for (int u = 0; u < 16; u++)
            {
                var plane = coarse.Origin + VolumeSeams.Point(side, face, u, v);
                var outside = coarse.Origin + VolumeSeams.Outside(side, coarse.Size, u, v);
                bool fineSolid = fineGrid.IsSolidAt(outside);
                var point = plane.Position + (Vector3.One - Vector3.Abs(normal.Position)) * .5f;
                int own = FaceCount(a, coarse.Origin, point, side);
                int opposite = FaceCount(b, fine.Origin, point, side ^ 1);
                Require(own == (fineSolid ? 0 : 1) && opposite == 0, "A mixed-resolution interface has a hole or duplicate face.");
            }

            var air = new VolumeGrid(VolumeBrick.At(coarse.First, 0), SectionData.Empty);
            var fineAgainstAir = VolumeSeams.Build(fineGrid, Sides(side ^ 1));
            Require(VolumeSeams.Build(air, Sides(side, fineGrid)).Length == 0, "Known air produced geometry.");
            var first = coarse.Origin + VolumeSeams.Point(side, face, 0, 0);
            var oppositePoint = first.Position + (Vector3.One - Vector3.Abs(normal.Position)) * .5f;
            bool expected = fineGrid.IsSolidAt(coarse.Origin + VolumeSeams.Outside(side, coarse.Size, 0, 0));
            Require(FaceCount(fineAgainstAir, fine.Origin, oppositePoint, side ^ 1) == (expected ? 1 : 0),
                "The finer side did not own its exposed boundary.");
        }
    }

    private static VolumeGrid[][] Sides(int side, params VolumeGrid[] neighbors) =>
        Enumerable.Range(0, Mesher.DirectionCount).Select(index => index == side ? neighbors : []).ToArray();

    private static int FaceCount(Vertex[] mesh, Cell origin, Vector3 world, int side)
    {
        int count = 0;
        Vector3 point = world - origin.Position;
        for (int i = 0; i < mesh.Length; i += 6)
            if ((mesh[i].Surface & 7) == side &&
                Vector3.Clamp(point, Vector3.Min(mesh[i].Position, mesh[i + 2].Position),
                    Vector3.Max(mesh[i].Position, mesh[i + 2].Position)) == point)
                count++;
        return count;
    }

    private static void VerifySampling()
    {
        var plain = new Terrain(new VerticalTerrain(1337));
        var tall = new Terrain(new VerticalTerrain(1337, tall: true));
        var edits = new Dictionary<Cell, MaterialHandle>();
        var platform = VolumeBrick.At(SectionCoord.FromCell(new(0, 320, -8)), 3);
        var grid = VolumeGrid.Generate(plain, platform, edits);
        var repeated = VolumeGrid.Generate(tall, platform, edits);
        Require(grid.IsSolidAt(new(0, 320, -8)) && !grid.IsSolidAt(new(0, 296, -8)),
            "The coarse grid lost the isolated platform.");
        for (int y = 0; y < 16; y++)
        for (int z = 0; z < 16; z++)
        for (int x = 0; x < 16; x++)
        for (int side = 0; side < 6; side++)
            Require(grid.Face(x, y, z, side) == repeated.Face(x, y, z, side), "World height changed local coarse data.");

        var mountain = new Cell(-32, 263, 48);
        var ridge = VolumeGrid.Generate(plain, VolumeBrick.At(SectionCoord.FromCell(mountain), 3), edits);
        Require(ridge.IsSolidAt(mountain) && !ridge.IsSolidAt(mountain with { Y = 300 }),
            "The coarse grid lost the high mountain or filled the air above it.");
        var cave = new Cell(414, -117, -372);
        var tunnel = VolumeGrid.Generate(plain, VolumeBrick.At(SectionCoord.FromCell(cave), 1), edits);
        Require(!tunnel.IsSolidAt(cave) && tunnel.IsSolidAt(cave with { Y = -104 }),
            "The native tunnel filled in at its resolved level or lost the roof.");

        var geology = new Terrain(new LayerFixture());
        var brick = VolumeBrick.At(new(-1, -3, -1), 2);
        var layer = VolumeGrid.Generate(geology, brick, edits);
        var o = brick.Origin;
        Require(!layer.IsSolidAt(o + new Cell(1, 21, 1)) && layer.IsSolidAt(o + new Cell(1, 17, 1)) &&
            layer.IsSolidAt(o + new Cell(1, 25, 1)), "A resolved cave lost its floor or roof.");
        Require(layer.Face(0, 4, 0, 2) == DemoMaterials.Grass &&
            layer.Face(0, 4, 0, 3) == DemoMaterials.Stone, "The coarse cell lost direction-specific surface material.");

        var bounds = new WorldBounds(-131, 147);
        var focus = new SectionCoord(-4, -8, 2);
        var box = Box(focus, 0);
        var clipped = new VolumeCut(focus, box, bounds, false);
        var boundaries = new VolumeWorldBoundary(bounds);
        foreach (var volume in clipped.Leaves)
            if (boundaries.Layout(volume) is { } bands)
                foreach (var band in bands)
                    Require(band.Y >= bounds.MinY && band.End <= bounds.MaxYExclusive,
                        "A coarse cell crossed an explicit world boundary.");
        Require(clipped.At(new(focus.X, bounds.FirstSectionY - 1, focus.Z)) == null,
            "The cut included an out-of-world section.");
        for (int i = 0; i < 8; i++)
        {
            var widest = new SectionCoord(i, 2 + i, -i);
            var wideBox = new SectionBox(ChunkRectangle.Around(widest.Column, SectionStreamer.MaxHorizontalRadius),
                widest.Y - SectionStreamer.MaxVerticalRadius, widest.Y + SectionStreamer.MaxVerticalRadius);
            Require(new VolumeCut(widest, wideBox, tall.Bounds, false).Leaves.Count <= VolumeCut.MaxBricks,
                "The maximum settings exceeded the cut budget.");
        }
    }

    private static void VerifyPublication()
    {
        var terrain = new Terrain(new LayerFixture(), retainUnloadedEdits: true);
        var pending = new Dictionary<VolumeMesh, Vertex[]>();
        var uploaded = new HashSet<VolumeMesh>();
        using var streamer = new VolumeLodStreamer(terrain, (mesh, vertices) => pending[mesh] = vertices);
        var focus = new SectionCoord(1, -5, -1);
        var detail = Box(focus, 0);
        void Tick(bool upload)
        {
            if (upload)
            {
                foreach (var (mesh, vertices) in pending)
                    if (vertices.Length == 0) uploaded.Remove(mesh);
                    else uploaded.Add(mesh);
                pending.Clear();
            }
            streamer.Tick(focus, detail, pending.Count, Math.Max(0, 64 - pending.Count));
            Require(streamer.InFlight <= VolumeLodStreamer.JobLimit && streamer.ResidentGrids <= 2 * VolumeCut.MaxBricks &&
                streamer.DrawList.Volumes!.All(uploaded.Contains), "A frame selected meshes before upload or exceeded a budget.");
        }
        void Wait(Func<bool> done, bool upload = true)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                Tick(upload);
                if (clock.Elapsed > TimeSpan.FromSeconds(45))
                    throw new TimeoutException("Volumetric smoke did not reach the next cut.");
                Thread.Sleep(1);
            }
        }

        Wait(() => streamer.Commits == 1);
        Require(streamer.ActiveCount > streamer.DrawList.Volumes!.Count,
            "The first coarse selection did not publish known empty space as completed coverage.");
        var inherited = streamer.DrawList.Volumes;
        var originalCoverage = Expand(streamer.Coverage!);
        Wait(() => pending.Count > 0, upload: false);
        for (int i = 0; i < 8; i++) Tick(upload: false);
        Require(ReferenceEquals(inherited, streamer.DrawList.Volumes), "The coarse selection disappeared during a delayed upload.");
        Wait(() => streamer.IsSettled(focus, detail));
        Require(streamer.Coverage!.Contains(VolumeBrick.At(focus, 0)) &&
            Expand(streamer.Coverage).SetEquals(originalCoverage), "Refinement changed the footprint or overlapped coverage.");

        var edited = focus.Origin + new Cell(0, 15, 0);
        terrain.LoadSection(focus, terrain.GenerateSection(focus));
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        long before = streamer.Commits;
        Require(terrain.SetSection(edited, DemoMaterials.Marker, affected) > 0, "Could not stage an edit.");
        streamer.Invalidate(edited);
        Tick(upload: true);
        Require(terrain.SetSection(edited, DemoMaterials.Grass, affected) > 0, "Could not revise an in-flight edit.");
        streamer.Invalidate(edited);
        Wait(() => streamer.IsSettled(focus, detail));
        Require(streamer.Discarded > 0 && streamer.Commits == before + 1, "A stale revision was not discarded.");

        var previousDetail = focus;
        focus = focus.Offset(new(4, 0, 0));
        detail = Box(focus, 0);
        var fineSnapshot = streamer.DrawList.Volumes;
        Tick(upload: false);
        Require(ReferenceEquals(fineSnapshot, streamer.DrawList.Volumes), "Coarsening dropped live detail before replacement.");
        Wait(() => streamer.IsSettled(focus, detail));
        Require(!streamer.Coverage!.Contains(VolumeBrick.At(previousDetail, 0)), "The previous fine leaf did not coarsen.");
        Require(Expand(streamer.Coverage).SetEquals(originalCoverage), "Coarsening left a hole or changed the footprint.");

        foreach (var delta in new Cell[] { new(0, 5, 0), new(-4, -4, 3), new(4, 4, -3), new(60, -6, -63) })
        {
            focus = focus.Offset(delta);
            detail = Box(focus, 0);
            Tick(upload: true);
        }
        Wait(() => streamer.IsSettled(focus, detail));
        Require(streamer.Coverage!.Contains(VolumeBrick.At(focus, 0)) && Expand(streamer.Coverage).Count > 0,
            "A reversal or teleport left the destination without a complete cut.");
    }

    private static SectionBox Box(SectionCoord point, int radius) =>
        new(ChunkRectangle.Around(point.Column, radius), point.Y - radius, point.Y + radius);

    private static HashSet<SectionCoord> Expand(IReadOnlySet<VolumeBrick> cut)
    {
        var unique = new HashSet<SectionCoord>();
        foreach (var brick in cut)
        for (int z = 0; z < brick.Span; z++)
        for (int y = 0; y < brick.Span; y++)
        for (int x = 0; x < brick.Span; x++)
            Require(unique.Add(brick.First.Offset(new(x, y, z))), "The selected bricks overlap.");
        return unique;
    }

    private static void VerifySave()
    {
        string path = Path.Combine("obj", $"volume-smoke-{Guid.NewGuid():N}.json");
        var low = new Cell(0, 319, -3);
        var high = low with { Y = 320 };
        try
        {
            using (var session = DemoWorlds.Open(path, 1337, DemoWorlds.Vertical))
            {
                foreach (var cell in new[] { low, high })
                {
                    var coord = SectionCoord.FromCell(cell);
                    session.Terrain.LoadSection(coord, session.Terrain.GenerateSection(coord));
                    Require(session.Terrain.SetSection(cell, VoxelMaterial.Air, new SectionCoord[4]) > 0,
                        "Could not edit each side of the volume seam.");
                }
                Require(session.Flush(), "Could not persist the seam edits.");
            }
            using var reopened = DemoWorlds.Open(path, 0);
            var fine = VolumeBrick.At(SectionCoord.FromCell(low), 0);
            var coarse = VolumeBrick.At(SectionCoord.FromCell(high), 1);
            var cut = new VolumeCut(fine.First, Box(fine.First, 0), reopened.Terrain.Bounds, false);
            Require(cut.At(fine.First) == fine && cut.At(coarse.First) == coarse &&
                !VolumeGrid.Generate(reopened.Terrain, fine, reopened.Terrain.SnapshotVolumeEdits(fine)).IsSolidAt(low) &&
                reopened.Terrain.SnapshotVolumeEdits(coarse).TryGetValue(high, out var saved) && saved == VoxelMaterial.Air,
                "A saved edit was lost on a fine or coarse side of the boundary.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }

    private sealed class SolidGenerator : ISectionGenerator
    {
        public WorldBounds Bounds => new(-512, 512);
        public Material Sample(Cell cell) => DemoMaterials.Stone;
        public bool TryUniformSlab(int minY, int maxYExclusive, out Material material)
        {
            material = DemoMaterials.Stone;
            return true;
        }
    }

    private sealed class LayerFixture : ISectionGenerator
    {
        public WorldBounds Bounds => new(-256, 256);
        public Material Sample(Cell cell) => cell.Y >= 0 ? VoxelMaterial.Air : (cell.Y & 63) switch
        {
            19 => DemoMaterials.Grass,
            >= 24 and < 29 or >= 12 and < 19 => DemoMaterials.Stone,
            _ => VoxelMaterial.Air
        };
        public bool TryUniformSlab(int minY, int maxYExclusive, out Material material)
        {
            material = VoxelMaterial.Air;
            return minY >= 0;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
