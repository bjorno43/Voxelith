using System.Numerics;
using Voxelith.World;

namespace Voxelith.Graphics;

// Only constructed by the shadow experiment. Each fixed row is owned by a stable light ID.
internal sealed class PointShadowProbe
{
    internal sealed class Row(int id)
    {
        internal readonly int Id = id;
        internal PointLight Light;
        internal (long Commits, long Groups) Publication = (-1, -1);
        internal readonly List<VolumeMesh> Casters = new(125);
        internal readonly List<VolumeMesh> Scratch = new(125);
        internal bool Complete, Ready, Draw;
    }

    internal const float Near = .03125f;
    internal readonly Row[] Rows;
    internal readonly int Resolution;
    internal bool Enabled = true;
    internal int Updates, Pending, Missing, Hits, SectionChecks;
    private readonly VolumeLodStreamer lod;
    private readonly WorldBounds bounds;
    private readonly PointLights lights;
    private int next;
    internal PointShadowProbe(VolumeLodStreamer lod, WorldBounds bounds, PointLights lights, int[] ids, int resolution)
    {
        if (ids.Length is < 1 or > 8 || ids.Distinct().Count() != ids.Length || resolution is not (128 or 256 or 512))
            throw new ArgumentOutOfRangeException(nameof(ids));
        this.lod = lod; this.bounds = bounds; this.lights = lights;
        Resolution = resolution; Rows = ids.Select(i => new Row(i)).ToArray();
    }

    internal void Prepare(PointLightFrame frame, Span<GpuPointLight> selected)
    {
        Updates = Pending = Missing = Hits = SectionChecks = 0;
        foreach (var row in Rows) row.Draw = false;
        if (!Enabled) return;
        Span<int> indices = stackalloc int[Rows.Length];
        indices.Fill(-1);
        var publication = (lod.Commits, lod.GroupPublications);
        for (int s = 0; s < Rows.Length; s++)
        {
            var row = Rows[s];
            for (int i = 0; i < selected.Length; i++)
                if (frame.SelectedId(i) == row.Id) { indices[s] = i; break; }
            if (indices[s] < 0 || !lights.TryGet(row.Id, out var light)) continue;
            bool moved = row.Light.Position != light.Position || row.Light.Range != light.Range;
            if (moved || row.Publication != publication)
            {
                row.Publication = publication;
                bool complete = Gather(row.Scratch, light);
                if (moved || !complete || !row.Complete || !row.Scratch.SequenceEqual(row.Casters))
                    row.Ready = false;
                row.Complete = complete;
                row.Casters.Clear();
                row.Casters.AddRange(row.Scratch);
            }
            row.Light = light;
        }
        int start = next;
        for (int j = 0; j < Rows.Length; j++)
        {
            int s = (start + j) % Rows.Length, i = indices[s];
            if (i < 0) continue;
            var row = Rows[s];
            if (!row.Complete) Missing++;
            else if (row.Ready) Hits++;
            else if (Updates < 2)
            {
                row.Draw = true;
                Updates++;
                next = (s + 1) % Rows.Length;
            }
            else Pending++;
            var record = selected[i];
            var rgb = record.Radiance;
            rgb.W = row.Ready || row.Draw ? s + 1 : -1;
            selected[i] = record with { Radiance = rgb };
        }
    }

    private bool Gather(List<VolumeMesh> result, PointLight light)
    {
        result.Clear();
        if (light.Range > 32 || light.Range <= Near) return false;
        var p = light.Position;
        // A footprint crossing the engine's signed cell domain cannot be fully certified.
        double min = int.MinValue + (double)light.Range, max = int.MaxValue - (double)light.Range;
        if (p.X < min || p.X > max || p.Z < min || p.Z > max) return false;
        static int Section(double v) => (int)Math.Floor(v / 16);
        int y0 = Math.Max(bounds.FirstSectionY, Section(p.Y - light.Range));
        int y1 = Math.Min(bounds.LastSectionY, Section(p.Y + light.Range));
        for (int y = y0; y <= y1; y++)
            for (int z = Section(p.Z - light.Range); z <= Section(p.Z + light.Range); z++)
                for (int x = Section(p.X - light.Range); x <= Section(p.X + light.Range); x++)
                {
                    var c = new SectionCoord(x, y, z);
                    var rel = light.RelativeTo(c.Origin);
                    if (Vector3.DistanceSquared(rel, Vector3.Clamp(rel, Vector3.Zero, new(16))) > light.Range * light.Range) continue;
                    SectionChecks++;
                    if (!lod.Covers(c)) return false;
                    if (lod.ActiveMeshAt(c) is { } mesh && !result.Contains(mesh)) result.Add(mesh);
                }
        return true;
    }
}
