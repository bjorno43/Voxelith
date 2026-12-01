using System.Diagnostics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumeErrorSmoke
{
    public static void Run()
    {
        var terrain = new Terrain(new FlatTerrain(1337), retainUnloadedEdits: true);
        var focus = new SectionCoord(-1, 1, 0);
        var detail = new SectionBox(ChunkRectangle.Around(focus.Column, 1), 0, 2);
        var settings = new VolumeLodSettings(2048, 128, 4);
        if (!settings.AsyncPlanning || settings.LocalPublication || settings.Planner != VolumePlannerVariant.Incremental)
            throw new InvalidOperationException("The volumetric default changed.");
        var window = VolumeRootWindow.Around(focus, detail, terrain.Bounds, 6, settings);
        var brick = VolumeBrick.At(SectionCoord.FromCell(new(1200, 19, 232)), 4);
        var samples = new VolumeErrorSamples([new(brick, 50)], terrain.Bounds, 12, 1080, 1.05f);
        if (!samples.Select(focus, window, null).Contains(brick) ||
            new VolumeErrorSamples([new(brick, 50)], terrain.Bounds, 12, 100, 1.05f).Select(focus, window, null).Count != 0)
            throw new InvalidOperationException("Projected refinement did not follow render height.");
        var candidates = Enumerable.Range(0, 64).Select(i =>
            new VolumeErrorSamples.Sample(new(new(4, i % 8 - 4, i / 8 - 4), 0), 400)).ToArray();
        var limited = new VolumeErrorSamples(candidates, terrain.Bounds, 1, 1080, 1.05f).Select(focus, window, null);
        var reversed = new VolumeErrorSamples(candidates.Reverse(), terrain.Bounds, 1, 1080, 1.05f);
        if (limited.Count != VolumeErrorSamples.SplitLimit || !limited.SetEquals(reversed.Select(focus, window, null)))
            throw new InvalidOperationException("The quality budget or its stable ordering changed.");
        var band = new VolumeErrorSamples([new(brick, 12)], terrain.Bounds, 12, 1080, 1.05f);
        if (band.Select(focus, window, null).Count != 0 || !band.Select(focus, window, new HashSet<VolumeBrick> { brick }).Contains(brick))
            throw new InvalidOperationException("The quality split and merge thresholds collapsed.");

        var reference = new VolumeCut(focus, detail, terrain.Bounds, false, settings);
        using var streamer = new VolumeLodStreamer(terrain, (_, _) => { }, settings with { ErrorSamples = samples });
        void Settle()
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                streamer.Tick(focus, detail, 0, 12, _ => true);
                if (streamer.IsSettled(focus, detail)) return;
                Thread.Sleep(1);
            } while (Stopwatch.GetElapsedTime(start).TotalSeconds < 30);
            throw new TimeoutException("The quality pilot did not settle.");
        }
        Settle();
        var cut = new VolumeCut(streamer.Coverage!, terrain.Bounds, balanced: true);
        if (cut.At(brick.First) is not { } refined || refined.Level >= brick.Level || reference.Leaves.SetEquals(cut.Leaves) ||
            !streamer.ActiveSeamsMatch() || cut.Leaves.Any(b => cut.Neighbors(b).Any(face =>
                face.Any(n => Math.Abs(b.Level - n.Level) > 1))))
            throw new InvalidOperationException("Quality refinement failed to produce a balanced published replacement.");
        var edit = brick.Origin + new Cell(1, 19, 1);
        var section = SectionCoord.FromCell(edit);
        terrain.LoadSection(section, terrain.GenerateSection(section));
        if (terrain.SetSection(edit, DemoMaterials.Marker, new SectionCoord[4]) == 0)
            throw new InvalidOperationException("The quality invalidation fixture did not edit a voxel.");
        streamer.Invalidate(edit);
        Settle();
        if (!reference.Leaves.SetEquals(streamer.Coverage!) || !streamer.ActiveSeamsMatch())
            throw new InvalidOperationException("An edited pilot catalog survived invalidation.");
    }
}
