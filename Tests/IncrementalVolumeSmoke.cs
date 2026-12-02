using Voxelith.World;

namespace Voxelith.Tests;

internal static class IncrementalVolumeSmoke
{
    public static int Run()
    {
        AltitudeWindows();
        var random = new Random(1337);
        foreach (var bounds in new WorldBounds[] { new(0, 48), new(-79, 111), new(-32768, 32768) })
        {
            var settings = new VolumeLodSettings(2048, 1024, 8);
            var planner = new VolumeTopologyPlanner(bounds, settings);
            var cameraOnly = new VolumeTopologyPlanner(bounds, settings);
            var focus = new SectionCoord(-4, 1, 3);
            VolumeCut? previous = null;
            VolumePublicationIndex<VolumeFaceKeys>? cached = null;
            for (int step = 0; step < 72; step++)
            {
                if (step % 19 == 0)
                    focus = new(random.Next(-260, 260), random.Next(-70, 70), random.Next(-260, 260));
                else
                    focus = focus.Offset(new(random.Next(-3, 4), random.Next(-2, 3), random.Next(-3, 4)));
                int radius = step % 11 == 0 ? 7 : 3;
                var detail = new SectionBox(ChunkRectangle.Around(focus.Column, radius), focus.Y - 3, focus.Y + 3);
                bool coarse = step % 13 == 0;
                var expected = new VolumeCut(focus, detail, bounds, coarse, settings);
                var actual = planner.Plan(focus, detail, coarse, incrementalBalance: true);
                var intermediate = cameraOnly.Plan(focus, detail, coarse, incrementalBalance: false);
                if (!expected.Leaves.SetEquals(actual.Leaves) || !expected.Leaves.SetEquals(intermediate.Leaves) ||
                    expected.BalanceAddedBricks != actual.BalanceAddedBricks)
                {
                    var missing = expected.Leaves.Except(actual.Leaves).FirstOrDefault();
                    var extra = actual.Leaves.Except(expected.Leaves).FirstOrDefault();
                    throw new InvalidOperationException($"Topology parity at {bounds}, step {step}, focus {focus}. " +
                        $"Expected {expected.Leaves.Count}, got {actual.Leaves.Count}; missing {missing}, extra {extra}.");
                }
                if (previous != null && (!planner.Added.SetEquals(actual.Leaves.Except(previous.Leaves)) ||
                    !planner.Removed.SetEquals(previous.Leaves.Except(actual.Leaves))))
                    throw new InvalidOperationException("The incremental leaf delta differs from the full set difference.");
                var faces = new VolumeFacePlan(actual, previous, cached, planner.Added, planner.Removed);
                foreach (var brick in expected.Leaves)
                {
                    var compact = faces.Get(actual, brick);
                    var reference = expected.Neighbors(brick);
                    for (int side = 0; side < Mesher.DirectionCount; side++)
                        if (!compact.Face(side).SequenceEqual(reference[side]))
                            throw new InvalidOperationException("The packed cache changed an ordered face relationship.");
                }
                if (previous != null && step % 9 == 0)
                {
                    Voxelith.Graphics.VolumePlanMetrics metrics = default;
                    var groups = VolumePublication.Plan(previous, expected, [], focus);
                    var groupsWithDelta = VolumePublication.Plan(previous, actual, [], focus,
                        ref metrics, faces, planner.Added, planner.Removed);
                    if (groups.Length != groupsWithDelta.Length || groups.Zip(groupsWithDelta).Any(pair =>
                        !pair.First.Before.SequenceEqual(pair.Second.Before) || !pair.First.After.SequenceEqual(pair.Second.After)))
                        throw new InvalidOperationException("The incremental component graph differs from full publication planning.");
                }
                cached = faces.Seal();
                previous = actual;
            }
        }
        Console.WriteLine("Incremental volume smoke passed: 216 signed, shallow and tall snapshots with exact leaves and face order.");
        return VolumePublicationSmoke.Run(asyncPlanning: true, VolumePlannerVariant.Incremental);
    }

    private sealed class BoundedTerrain(WorldBounds bounds) : ISectionGenerator
    {
        public WorldBounds Bounds => bounds;
        public byte Sample(Cell cell) => throw new InvalidOperationException("Unexpected source sampling.");
        public SectionData GenerateSection(SectionCoord coord) =>
            coord.Y >= Bounds.FirstSectionY && coord.Y <= Bounds.LastSectionY ? SectionData.Empty :
            throw new InvalidOperationException("Detail generation escaped the vertical world bounds.");
    }

    private static void AltitudeWindows()
    {
        var settings = new VolumeLodSettings(2048, 1024, 8);
        foreach (var bounds in new WorldBounds[] { new(0, 64), new(-157, -93), new(-39, 43) })
        {
            var terrain = new Terrain(new BoundedTerrain(bounds));
            using var sections = new SectionStreamer(terrain, null);
            var planner = new VolumeTopologyPlanner(bounds, settings);
            foreach (int side in new[] { 1, -1 })
            foreach (int radius in new[] { 1, 3, 8 })
            {
                sections.SetRadii(3, radius);
                int edge = side == 1 ? bounds.LastSectionY : bounds.FirstSectionY;
                // At each center cross the outer edge, all six distance bands, then return.
                int[] gaps = [0, 1, 2, 3, 4, 5, 8, 9, 16, 17, 32, 33];
                foreach (int gap in gaps.Concat(gaps.Reverse()))
                {
                    int center = edge + side * (radius + gap);
                    Check(center * Terrain.ChunkSize + 8, center, radius, edge);
                }
                // A radius change can leave the clipped box identical inside a shallow world.
                sections.SetRadii(3, 8);
                Check(edge * 16 + 8, edge, 8, edge);
                sections.SetRadii(3, 7);
                Check(edge * 16 + 8, edge, 7, edge);
            }
            // Cross the two-cell hysteresis band in both directions. This also runs at negative Y.
            int border = (bounds.LastSectionY + 4) * 16;
            int upper = border >> Terrain.ChunkShift;
            sections.SetRadii(3, 3);
            Check(border - 1, upper - 1, 3, bounds.LastSectionY);
            Check(border + 1, upper - 1, 3, bounds.LastSectionY);
            Check(border + 2, upper, 3, bounds.LastSectionY);
            Check(border - 2, upper, 3, bounds.LastSectionY);
            Check(border - 3, upper - 1, 3, bounds.LastSectionY);

            void Check(int y, int center, int radius, int surfaceSection)
            {
                Voxelith.Graphics.FramePhases phases = default;
                sections.Tick(new(-23, y, -37), ref phases);
                var focus = sections.Focus;
                var box = sections.RefinementBox;
                var resident = sections.ResidentBox;
                int low = Math.Max(bounds.FirstSectionY, center - radius);
                int high = Math.Min(bounds.LastSectionY, center + radius);
                if (focus.Y != center || box.MinY != center - radius || box.MaxY != center + radius ||
                    resident.MinY != low || resident.MaxY != high || sections.TargetCount != 49 * Math.Max(high - low + 1, 0) ||
                    terrain.ResidentSections > sections.TargetCount)
                    throw new InvalidOperationException($"Detail and refinement windows at Y={y}, radius {radius}.");

                var full = new VolumeCut(focus, box, bounds, false, settings);
                var incremental = planner.Plan(focus, box, false, true);
                int gap = Math.Abs(center - surfaceSection) - radius;
                int expected = gap switch { <= 0 => 0, <= 2 => 1, <= 4 => 2, <= 8 => 3, <= 16 => 4, <= 32 => 5, _ => 6 };
                if (gap == 1 && incremental.Leaves.Any(brick => brick.First.Y > bounds.LastSectionY ||
                    brick.First.Y + brick.Span <= bounds.FirstSectionY ||
                    incremental.Neighbors(brick).Any(face => face.Any(other => Math.Abs(brick.Level - other.Level) > 1))))
                    throw new InvalidOperationException("Out-of-world leaf or unbalanced boundary during vertical flight.");
                if (full.At(focus with { Y = surfaceSection })?.Level != expected ||
                    !full.Leaves.SetEquals(incremental.Leaves) || full.BalanceAddedBricks != incremental.BalanceAddedBricks)
                    throw new InvalidOperationException($"Wrong LOD at Y={y}, radius {radius}, gap {gap}; expected LOD {expected}.");
            }
        }
        Console.WriteLine("Altitude windows passed: above and below three signed worlds, radii 1/3/8, hysteresis, full/incremental parity, LOD 0 through 6.");
    }
}
