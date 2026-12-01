using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumeLod6Smoke
{
    public static void Run()
    {
        VerifyCut();
        VerifySparseEdits(DemoMaterials.Stone, DemoMaterials.Stone);
        VerifySparseEdits(0x20003, 0x10003);
    }

    private static void VerifyCut()
    {
        var focus = new SectionCoord(-37, -31, 47);
        var bounds = new WorldBounds(-32768, 32768);
        var detail = new SectionBox(ChunkRectangle.Around(focus.Column, 7), focus.Y - 5, focus.Y + 5);
        var settings = new VolumeLodSettings(2048, 1024, 8);
        var cut = new VolumeCut(focus, detail, bounds, coarse: false, settings);
        var shorter = new VolumeCut(focus, detail, bounds, coarse: false, settings with { HorizontalDistance = 1024 });
        var lower = new VolumeCut(focus, detail, bounds, coarse: false, settings with { VerticalDistance = 128 });
        var edge = focus.Offset(new(-128, 0, -128));
        if (cut.At(focus)?.Level != 0 || cut.At(edge) == null || shorter.At(edge) != null ||
            cut.At(focus.Offset(new(0, -64, 0))) == null || lower.At(focus.Offset(new(0, -64, 0))) != null ||
            !cut.Leaves.Any(brick => brick.Level == 6))
            throw new InvalidOperationException("The volumetric cut did not cover the independent requested distances.");

        foreach (var brick in cut.Leaves)
        {
            var sides = cut.Neighbors(brick);
            for (int face = 0; face < sides.Length; face++)
            {
                var neighbors = sides[face];
                if (neighbors.Any(neighbor => Math.Abs(neighbor.Level - brick.Level) > 1) || neighbors.Length > 4)
                    throw new InvalidOperationException("The 2:1 rule was violated.");
                VerifyFaceLookup(cut, brick, face, neighbors);
            }
        }
    }

    private static void VerifyFaceLookup(VolumeCut cut, VolumeBrick brick, int face, VolumeBrick[] neighbors)
    {
        // After 2:1 balancing the four face quadrants can each touch at most one neighbor.
        // Query their lattice positions and compare with the recursive index.
        var expected = new HashSet<VolumeBrick>();
        int half = brick.Span / 2;
        for (int v = 0; v < 2; v++)
        for (int u = 0; u < 2; u++)
            if (cut.At(brick.First.Offset(VolumeSeams.Outside(face, brick.Span, u * half, v * half))) is { } other)
                expected.Add(other);
        if (!expected.SetEquals(neighbors) || neighbors.Distinct().Count() != neighbors.Length)
            throw new InvalidOperationException("The recursive face lookup missed a touching brick or returned a duplicate.");
    }

    private static void VerifySparseEdits(uint rock, uint replacement)
    {
        var brick = VolumeBrick.At(new(-8, -8, -8), 6);
        var anchor = brick.Origin + new Cell(8, 8, 8);
        var unrepresented = brick.Origin + new Cell(7, 17, 7);
        var source = new ThresholdTerrain(brick.Origin, rock);
        var terrain = new Terrain(source);
        var unchanged = VolumeGrid.Generate(terrain, brick, new Dictionary<Cell, MaterialHandle>());
        if (!unchanged.IsSolidAt(anchor) || source.Samples != 64 * 64 * 64)
            throw new InvalidOperationException("LOD 6 did not use a bounded baseline sample.");

        var removed = VolumeGrid.Generate(terrain, brick, new Dictionary<Cell, MaterialHandle> { [anchor] = VoxelMaterial.Air });
        var swapped = VolumeGrid.Generate(terrain, brick, new Dictionary<Cell, MaterialHandle>
        {
            [anchor] = VoxelMaterial.Air, [unrepresented] = replacement
        });
        if (removed.IsSolidAt(anchor) || swapped.MaterialAt(anchor, 2) != rock || source.Samples != 3 * 64 * 64 * 64 + 1)
            throw new InvalidOperationException("A sampled edit was weighted twice or an unsampled edit was ignored.");

        var gapped = new Terrain(new ThresholdTerrain(brick.Origin, rock, omitAnchor: true));
        var added = VolumeGrid.Generate(gapped, brick, new Dictionary<Cell, MaterialHandle> { [anchor] = DemoMaterials.Stone });
        if (added.IsSolidAt(anchor))
            throw new InvalidOperationException("A single edit at an anchor was counted as a whole sample region.");
    }

    private sealed class ThresholdTerrain(Cell origin, uint rock, bool omitAnchor = false) : ISectionGenerator
    {
        public WorldBounds Bounds => new(-32768, 32768);
        public int Samples { get; private set; }

        public Material Sample(Cell cell) => throw new InvalidOperationException("Narrow sparse sample.");
        public uint SampleHandle(Cell cell)
        {
            Samples++;
            int x = cell.X - origin.X, y = cell.Y - origin.Y, z = cell.Z - origin.Z;
            bool solid = (uint)x < 64 && (uint)z < 64 && (uint)y < 16;
            return solid && !(omitAnchor && (x, y, z) == (8, 8, 8)) ? rock : VoxelMaterial.Air;
        }
    }
}
