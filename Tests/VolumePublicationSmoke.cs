using System.Collections.Immutable;
using System.Diagnostics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VolumePublicationSmoke
{
    public static int Run(bool asyncPlanning = false, VolumePlannerVariant planner = VolumePlannerVariant.Full)
    {
        VerifyNeighboringRefinements();
        if (asyncPlanning) VerifyPlannerSnapshots(planner);
        var terrain = new Terrain(new FlatTerrain(1337), retainUnloadedEdits: true);
        var settings = new VolumeLodSettings(128, 128, 4, LocalPublication: true, AsyncPlanning: asyncPlanning, Planner: planner);
        var pending = new Dictionary<VolumeMesh, Vertex[]>();
        var uploaded = new HashSet<VolumeMesh>();
        using var streamer = new VolumeLodStreamer(terrain, (mesh, vertices) => pending[mesh] = vertices, settings);
        SectionCoord start = new(0, 1, 0), focus = start;
        SectionBox Detail() => new(ChunkRectangle.Around(focus.Column, 1), 0, 2);
        bool Settled() => streamer.IsSettled(focus, Detail());
        var current = streamer.DrawList.Volumes;
        HashSet<SectionCoord>? footprint = null;
        Action? observe = null;
        void Wait(Func<bool> done, Func<VolumeMesh, bool>? stall = null)
        {
            var time = Stopwatch.StartNew();
            do
            {
                foreach (var (mesh, vertices) in pending)
                    if (vertices.Length == 0 || stall?.Invoke(mesh) != true)
                    {
                        if (vertices.Length == 0) uploaded.Remove(mesh);
                        else uploaded.Add(mesh);
                        pending.Remove(mesh);
                    }
                streamer.Tick(focus, Detail(), pending.Count, 64 - pending.Count, uploaded.Contains);
                observe?.Invoke();
                var draw = streamer.DrawList.Volumes!;
                Require(draw.All(uploaded.Contains), "Selected unuploaded or retired mesh.");
                if (draw != current)
                {
                    current = draw;
                    Require(streamer.ActiveSeamsMatch(), "An intermediate draw list used a previous neighbor revision or topology.");
                    var covered = Coverage(streamer.Coverage!, terrain.Bounds);
                    Require(footprint == null || covered.SetEquals(footprint), "A local transaction changed interior coverage.");
                }
                if (done()) return;
                Thread.Sleep(1);
            } while (time.Elapsed < TimeSpan.FromSeconds(30));
            throw new TimeoutException($"Publication did not settle. Waiting groups: {streamer.WaitingGroups}, uploads: {pending.Count}.");
        }

        Wait(Settled);
        footprint = Coverage(streamer.Coverage!, terrain.Bounds);
        Cell near = new(0, 19, 0), adjacent = new(0, 15, 0), far = new(880, 19, 800);
        void Edit(Cell cell, Material material)
        {
            var section = SectionCoord.FromCell(cell);
            if (!terrain.IsResident(section)) terrain.LoadSection(section, terrain.GenerateSection(section));
            Require(terrain.SetSection(cell, material, new SectionCoord[4]) > 0, "Fixture edit failed.");
            streamer.Invalidate(cell);
        }

        if (asyncPlanning)
        {
            long plans = streamer.PlansStarted;
            long rejected = streamer.RejectedPlans;
            focus = new(3, 1, 2);
            Wait(() => streamer.PlansStarted > plans);
            Edit(new(3, 19, 3), DemoMaterials.Marker);
            focus = start;
            Wait(Settled);
            Require(streamer.RejectedPlans > rejected, "A worker result from before the edit was not rejected.");
        }

        var before = streamer.ActiveMeshAt(SectionCoord.FromCell(near));
        var adjacentBefore = streamer.ActiveMeshAt(SectionCoord.FromCell(adjacent));
        Require(before.HasValue && adjacentBefore.HasValue, "The neighboring edit fixture has no drawable meshes.");
        long transactions = streamer.GroupPublications;
        Edit(near, DemoMaterials.Marker);
        Edit(adjacent, VoxelMaterial.Air);
        Edit(far, DemoMaterials.Marker);
        observe = () => Require((streamer.ActiveMeshAt(SectionCoord.FromCell(near)) != before) ==
            (streamer.ActiveMeshAt(SectionCoord.FromCell(adjacent)) != adjacentBefore),
            "The neighbors were briefly presented at different revisions.");
        bool HoldFar(VolumeMesh mesh) => mesh.Brick.First.X > 12 || mesh.Brick.First.Z > 12;
        Wait(() => streamer.GroupPublications > transactions && pending.Keys.Any(HoldFar), HoldFar);
        Require(streamer.ActiveMeshAt(SectionCoord.FromCell(near)) != before && streamer.WaitingGroups > 0 &&
            !Settled(), "The independent near edit did not publish while the far upload was held.");
        Require(streamer.ActiveMeshAt(SectionCoord.FromCell(adjacent)) != adjacentBefore,
            "The adjacent edited section did not publish as part of the near transaction.");
        observe = null;
        var obsolete = pending.Where(pair => pair.Value.Length != 0 && HoldFar(pair.Key)).Select(pair => pair.Key).ToHashSet();
        Edit(far, DemoMaterials.Snow);
        Require(obsolete.All(mesh => !streamer.DrawList.Volumes!.Contains(mesh)), "A superseded far upload was published.");
        Wait(Settled);

        focus = new(4, 1, 3);
        Wait(() => pending.Any(pair => pair.Value.Length != 0), _ => true);
        focus = start;
        Wait(Settled);
        Require(streamer.Coverage!.Contains(VolumeBrick.At(start, 0)), "Reversal did not restore the requested detail.");
        footprint = null;
        focus = new(150, 1, -152);
        var sourceDraw = streamer.DrawList.Volumes;
        Wait(() => pending.Any(pair => pair.Value.Length != 0), _ => true);
        Require(ReferenceEquals(sourceDraw, streamer.DrawList.Volumes),
            "The distant teleport retired the previous cover before the coarse preview uploaded.");
        Wait(Settled);
        Require(streamer.Coverage!.Contains(VolumeBrick.At(focus, 0)), "The teleport did not settle on detail coverage.");
        if (asyncPlanning)
        {
            var stop = focus;
            for (int step = 0; step < 100; step++)
            {
                focus = stop.Offset(new(step % 12 - 6, 0, (step * 3) % 12 - 6));
                Wait(() => true);
                Require(streamer.InFlight <= settings.Workers, "Planning exceeded the shared worker budget.");
            }
            focus = stop;
            Wait(Settled);
            var reference = new VolumeCut(focus, Detail(), terrain.Bounds, false, settings);
            Require(reference.Leaves.SetEquals(streamer.Coverage!), "The final selection did not match the exact request.");
        }
        Console.WriteLine("Publication smoke passed: independent groups, paired seams, edits, reversal and distant teleport.");
        return 0;
    }

    private static void VerifyPlannerSnapshots(VolumePlannerVariant planner)
    {
        var bounds = new WorldBounds(-79, 111);
        var start = new SectionCoord(-4, 1, 1);
        var focus = new SectionCoord(1, -2, -2);
        SectionBox Box(SectionCoord center) => new(ChunkRectangle.Around(center.Column, 2), center.Y - 1, center.Y + 1);
        foreach (bool local in new[] { false, true })
        {
            var config = new VolumeLodSettings(128, 128, 4, local, true, planner);
            var basis = new VolumeCut(start, Box(start), bounds, false, config);
            var dirty = ImmutableHashSet.Create(basis.At(start)!.Value);
            Require(VolumeLodStreamer.VerifyWorkerPlan(basis, focus, Box(focus), bounds, config, dirty),
                "The worker changed the reference leaves, ordered neighbors or publication groups.");
        }
    }

    private static void VerifyNeighboringRefinements()
    {
        WorldBounds bounds = new(0, 32);
        VolumeBrick a = VolumeBrick.At(new(0, 0, 0), 1), b = VolumeBrick.At(new(2, 0, 0), 1);
        VolumeBrick distant = VolumeBrick.At(new(10, 0, 0), 1);
        VolumeBrick[] before = [a, b, distant];
        var after = before.SelectMany(parent => Enumerable.Range(0, 8)
            .Select(index => parent.Child(index & 3, index >> 2)));
        var old = new VolumeCut(before, bounds, balanced: true);
        var next = new VolumeCut(after, bounds, balanced: true);
        var groups = VolumePublication.Plan(old, next, [], a.First);
        Require(groups.Length == 2 && groups[0].Before.ToHashSet().SetEquals([a, b]) &&
            groups[0].After.Length == 16 && groups[1].Before.SequenceEqual([distant]),
            "Adjacent refinements were not joined atomically or independent work was not prioritized.");
        var reverse = VolumePublication.Plan(next, old, [], a.First);
        Require(reverse.Length == 2 && reverse[0].After.ToHashSet().SetEquals([a, b]),
            "Adjacent coarsening did not use an atomic dependency group.");
    }

    private static HashSet<SectionCoord> Coverage(IReadOnlySet<VolumeBrick> leaves, WorldBounds bounds)
    {
        var result = new HashSet<SectionCoord>();
        var cut = new VolumeCut(leaves, bounds, balanced: true);
        foreach (var brick in leaves)
        {
            Require(cut.Neighbors(brick).All(side => side.All(neighbor => Math.Abs(neighbor.Level - brick.Level) <= 1)),
                "A local transaction crossed the nominal 2:1 limit.");
            for (int y = Math.Max(0, bounds.FirstSectionY - brick.First.Y);
                y < Math.Min(brick.Span, bounds.LastSectionY - brick.First.Y + 1); y++)
            for (int z = 0; z < brick.Span; z++)
            for (int x = 0; x < brick.Span; x++)
                Require(result.Add(brick.First.Offset(new(x, y, z))), "Published overlapping bricks.");
        }
        return result;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
