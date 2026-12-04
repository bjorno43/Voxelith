using System.Numerics;
using Voxelith.World;

namespace Voxelith.Graphics;

// Interactive worlds share a single row. The fixed-ID constructor retains the multi-light reference study.
internal sealed class PointShadowMaps
{
    internal sealed class Row(int id)
    {
        internal int Id = id;
        internal PointLight Light;
        internal (long Commits, long Groups) Publication = (-1, -1);
        internal readonly List<VolumeMesh> Casters = new(125);
        internal readonly List<VolumeMesh> Scratch = new(125);
        internal bool Complete, Ready, Draw;
    }

    internal const int DefaultResolution = 256;
    internal const float MaxRange = 32;
    internal const float Near = .03125f;
    internal readonly Row[] Rows;
    internal readonly int Resolution;
    internal bool Enabled = true;
    internal int Updates, Pending, Missing, Hits, SectionChecks;
    private readonly VolumeLodStreamer lod;
    private readonly WorldBounds bounds;
    private readonly PointLights lights;
    private int next;
    private readonly bool worldSelection;
    internal bool UnsupportedRange { get; private set; }
    internal bool Partial { get; private set; }
    internal int ActiveId { get; private set; }
    internal string? DeviceError { get; set; }
    internal PointShadowMaps(VolumeLodStreamer lod, WorldBounds bounds, PointLights lights, int resolution)
        : this(lod, bounds, lights, [0], resolution) => worldSelection = true;

    internal PointShadowMaps(VolumeLodStreamer lod, WorldBounds bounds, PointLights lights, int[] ids, int resolution)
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
        UnsupportedRange = Partial = false;
        ActiveId = 0;
        if (!Enabled) return;
        if (worldSelection)
        {
            var row = Rows[0];
            int owner = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                int id = frame.SelectedId(i);
                if (!lights.TryGet(id, out var light) || !light.CastsShadow) continue;
                if (light.Range <= Near || light.Range > MaxRange)
                {
                    UnsupportedRange = true;
                    continue;
                }
                if (owner == 0 || id == row.Id) owner = id;
                if (id == row.Id) break;
            }
            if (owner == 0) return;
            ActiveId = owner;
            if (row.Id != owner)
            {
                row.Id = owner;
                row.Ready = false;
                row.Publication = (-1, -1);
            }
        }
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
                if (moved || !row.Scratch.SequenceEqual(row.Casters) || !worldSelection && (!complete || !row.Complete))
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
            if (!row.Complete)
            {
                Missing++;
                Partial = worldSelection && row.Casters.Count != 0;
                // Unpublished space cannot cast. Preserve occlusion from every published caster.
                // With no casters the zero tag already supplies ordinary direct illumination.
                if (worldSelection && !Partial) { row.Ready = false; continue; }
            }
            if (!row.Complete && !worldSelection)
            {
                var unavailable = selected[i];
                selected[i] = unavailable with { Radiance = new(unavailable.Radiance.X, unavailable.Radiance.Y, unavailable.Radiance.Z, -1) };
                continue;
            }
            if (row.Ready) Hits++;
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
        if (light.Range > MaxRange || light.Range <= Near) return false;
        var p = light.Position;
        // A footprint crossing the engine's signed cell domain cannot be fully certified.
        double min = int.MinValue + (double)light.Range, max = int.MaxValue - (double)light.Range;
        if (p.X < min || p.X > max || p.Z < min || p.Z > max) return false;
        static int Section(double v) => (int)Math.Floor(v / 16);
        int y0 = Math.Max(bounds.FirstSectionY, Section(p.Y - light.Range));
        int y1 = Math.Min(bounds.LastSectionY, Section(p.Y + light.Range));
        bool complete = true;
        for (int y = y0; y <= y1; y++)
            for (int z = Section(p.Z - light.Range); z <= Section(p.Z + light.Range); z++)
                for (int x = Section(p.X - light.Range); x <= Section(p.X + light.Range); x++)
                {
                    var c = new SectionCoord(x, y, z);
                    var rel = light.RelativeTo(c.Origin);
                    if (Vector3.DistanceSquared(rel, Vector3.Clamp(rel, Vector3.Zero, new(16))) > light.Range * light.Range) continue;
                    SectionChecks++;
                    if (!lod.Covers(c))
                    {
                        if (!worldSelection) return false;
                        complete = false;
                        continue;
                    }
                    if (lod.ActiveMeshAt(c) is { } mesh && !result.Contains(mesh)) result.Add(mesh);
                }
        return complete;
    }
}
