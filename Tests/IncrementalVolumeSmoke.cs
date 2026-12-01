using Voxelith.World;

namespace Voxelith.Tests;

internal static class IncrementalVolumeSmoke
{
    public static int Run()
    {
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
}
