using System.Numerics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumeSeamGeometrySmoke
{
    public static void Run()
    {
        foreach (var (level, neighborLevel) in new (int, int)[] { (2, 1), (3, 2), (1, 0), (1, 1), (3, 3), (6, 5) })
        for (int side = 0; side < Mesher.DirectionCount; side++)
        {
            var brick = VolumeBrick.At(new(-8, -8, -8), level);
            var adjacent = brick.First.Offset(VolumeSeams.Outside(side, brick.Span, 0, 0));
            var neighbor = VolumeBrick.At(adjacent, neighborLevel);
            int scale = 1 << Math.Max(0, neighborLevel - 2);
            var terrain = new Terrain(new SteppedCliff(brick, side, scale));
            var grid = VolumeGrid.Generate(terrain, brick, new Dictionary<Cell, MaterialHandle>());
            var other = VolumeGrid.Generate(terrain, neighbor, new Dictionary<Cell, MaterialHandle>());
            VerifyInterface(grid, other, side);
        }

        var mountain = new Terrain(new VerticalTerrain(1337));
        var west = VolumeBrick.At(SectionCoord.FromCell(new(-33, 200, 40)), 1);
        var east = VolumeBrick.At(west.First.Offset(new(west.Span, 0, 0)), 1);
        VerifyInterface(VolumeGrid.Generate(mountain, west, new Dictionary<Cell, MaterialHandle>()),
            VolumeGrid.Generate(mountain, east, new Dictionary<Cell, MaterialHandle>()), 0, needsBothOwners: false);
    }

    private static void VerifyInterface(VolumeGrid a, VolumeGrid b, int side, bool needsBothOwners = true)
    {
        int size = b.Brick.Size;
        var origin = a.Brick.Origin;
        bool positive = (side & 1) == 0;
        int boundary = positive ? a.Brick.Size : 0;
        var front = Rasterize(a, b, side, origin, boundary, size);
        var back = Rasterize(b, a, side ^ 1, origin, boundary, size);

        int aFaces = 0, bFaces = 0, sharedSolid = 0;
        for (int v = 0; v < size; v++)
        for (int u = 0; u < size; u++)
        {
            var outside = origin + VolumeSeams.Outside(side, a.Brick.Size, u, v);
            var inside = origin + VolumeSeams.Point(side, positive ? boundary - 1 : 0, u, v);
            bool aSolid = a.IsSolidAt(inside);
            bool bSolid = b.IsSolidAt(outside);
            int expectedFront = aSolid && !bSolid ? 1 : 0;
            int expectedBack = bSolid && !aSolid ? 1 : 0;
            aFaces += expectedFront;
            bFaces += expectedBack;
            if (aSolid && bSolid)
                sharedSolid++;
            for (int sample = 0; sample < 2; sample++)
            {
                int index = (v * size + u) * 2 + sample;
                if (front[index] != expectedFront || back[index] != expectedBack)
                    throw new InvalidOperationException(
                        $"Cliff seam LOD {a.Brick.Level}/{b.Brick.Level}, side {side}, cell ({u}, {v}): " +
                        $"triangles cover {front[index]}/{back[index]}, expected {expectedFront}/{expectedBack}.");
            }
        }
        if (sharedSolid == 0 || aFaces + bFaces == 0 || (needsBothOwners && (aFaces == 0 || bFaces == 0)))
            throw new InvalidOperationException(
                $"Cliff seam LOD {a.Brick.Level}/{b.Brick.Level}, side {side}: " +
                $"fixture has {aFaces}/{bFaces} exposed cells and {sharedSolid} shared solid cells.");
    }

    private static int[] Rasterize(VolumeGrid own, VolumeGrid other, int side, Cell origin, int plane, int size)
    {
        var neighbors = Enumerable.Range(0, Mesher.DirectionCount)
            .Select(index => index == side ? new[] { other } : Array.Empty<VolumeGrid>()).ToArray();
        return Rasterize(VolumeSeams.Build(own, neighbors), own.Brick.Origin, origin, side, plane, size);
    }

    internal static int[] Rasterize(Vertex[] mesh, Cell meshOrigin, Cell origin, int side, int plane, int size)
    {
        var hits = new int[size * size * 2];
        var offset = meshOrigin.Position - origin.Position;
        for (int i = 0; i < mesh.Length; i += 3)
        {
            if ((mesh[i].Surface & 7) != side)
                continue;
            var a = Axes(side, mesh[i].Position + offset);
            var b = Axes(side, mesh[i + 1].Position + offset);
            var c = Axes(side, mesh[i + 2].Position + offset);
            if (a.X != plane || b.X != plane || c.X != plane)
                continue;

            var min = Vector3.Max(Vector3.Zero, Vector3.Min(a, Vector3.Min(b, c)));
            var max = Vector3.Min(new Vector3(size), Vector3.Max(a, Vector3.Max(b, c)));
            var p = new Vector2(a.Y, a.Z);
            var q = new Vector2(b.Y, b.Z);
            var r = new Vector2(c.Y, c.Z);
            for (int v = (int)min.Z; v < max.Z; v++)
            for (int u = (int)min.Y; u < max.Y; u++)
            {
                // Different prime denominators keep these probes off lattice triangle edges here.
                if (Inside(p, q, r, u + 1d / 1031, v + 1d / 1033)) hits[(v * size + u) * 2]++;
                if (Inside(p, q, r, u + 1030d / 1031, v + 1032d / 1033)) hits[(v * size + u) * 2 + 1]++;
            }
        }
        return hits;
    }

    private static bool Inside(Vector2 a, Vector2 b, Vector2 c, double u, double v)
    {
        static double Edge(Vector2 start, Vector2 end, double u, double v) =>
            (end.X - start.X) * (v - start.Y) - (end.Y - start.Y) * (u - start.X);
        double ab = Edge(a, b, u, v), bc = Edge(b, c, u, v), ca = Edge(c, a, u, v);
        return (ab > 0 && bc > 0 && ca > 0) || (ab < 0 && bc < 0 && ca < 0);
    }

    private static Vector3 Axes(int side, Vector3 p) => (side >> 1) switch
    {
        0 => p,
        1 => new(p.Y, p.Z, p.X),
        _ => new(p.Z, p.X, p.Y)
    };

    private sealed class SteppedCliff(VolumeBrick brick, int side, int scale) : ISectionGenerator
    {
        public WorldBounds Bounds => new(-4096, 4096);

        public Material Sample(Cell cell)
        {
            var local = Axes(side, cell.Position - brick.Origin.Position);
            int u = (int)local.Y / scale, v = (int)local.Z / scale;
            bool beyond = (side & 1) == 0 ? local.X >= brick.Size : local.X < 0;
            // Alternating ledges and abrupt steps create exposed patches on both sides.
            int crest = beyond ? (u / 8 % 2 == 0 ? 22 : 1) + (u / 16) % 3 :
                10 + (u / 8) % 4;
            return v < crest ? DemoMaterials.Stone : VoxelMaterial.Air;
        }
    }
}
