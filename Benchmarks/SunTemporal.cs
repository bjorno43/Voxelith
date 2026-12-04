using System.Numerics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Read the production visibility function in isolation. Keep the receiver and its DDA ray
// independent of shadow resolution, texel centres and the chosen reconstruction kernel.
internal static class SunTemporal
{
    private readonly record struct Receiver(int Pixel, Vector3 P, Vector3 N, int Band);
    private sealed class Series
    {
        internal long Stable, Crossing, Frames, Hard, Clear, Dark, FalseDark, FalseLight, Unknown;
        internal double Variation, Squared, EdgeVariation, Reversal, ClearError, DarkError;
        internal object Result() => new
        {
            Stable,
            Crossing,
            Frames,
            Hard,
            Clear,
            Dark,
            FalseDark,
            FalseLight,
            Unknown,
            Variation,
            Squared,
            EdgeVariation,
            Reversal,
            ClearError,
            DarkError
        };
    }
    private struct Track
    {
        internal int Previous; // 0 unknown, 1 lit, 2 occluded
        internal double Start, Last, Travel;
        internal int Switches;
        internal void End(Series s)
        {
            if (Previous != 0) s.Reversal += Math.Max(0, Travel - Math.Abs(Last - Start));
            Previous = 0;
            Travel = 0;
        }
    }

    private static Receiver[] Unproject(Matrix4x4 view, Vector3 eye, float[] z, int w, int h, bool flat, double hour,
        (int X, int Y, int Width, int Height, int Stride) area)
    {
        Matrix4x4.Invert(view, out var inv);
        Vector3 Position(int i)
        {
            var p = Vector4.Transform(new Vector4(2 * (i % w + .5f) / w - 1, 2 * (i / w + .5f) / h - 1, z[i], 1), inv);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        var result = new List<Receiver>();
        var light = SolarDay.At(hour).Sun.TowardSource;
        for (int y = area.Y; y < area.Y + area.Height; y += area.Stride)
            for (int x = area.X; x < area.X + area.Width; x += area.Stride)
            {
                int i = y * w + x;
                if (Math.Max(z[i], Math.Max(z[i + 1], z[i + w])) >= 1) continue;
                var p = Position(i);
                float r = Vector3.Distance(p, eye);
                if (r >= 115.2f || flat && r > 40) continue;
                var n = Vector3.Normalize(Vector3.Cross(Position(i + 1) - p, Position(i + w) - p));
                if (Vector3.Dot(n, eye - p) < 0) n = -n;
                var a = Vector3.Abs(n);
                if (!(Math.Max(a.X, Math.Max(a.Y, a.Z)) > .9998f)) continue;
                n = a.X > .99f ? Math.Sign(n.X) * Vector3.UnitX : a.Y > .99f ? Math.Sign(n.Y) * Vector3.UnitY : Math.Sign(n.Z) * Vector3.UnitZ;
                if (Vector3.Dot(n, light) < .12f || flat && n != Vector3.UnitY) continue;
                if (n.X != 0) p.X = MathF.Round(p.X); else if (n.Y != 0) p.Y = MathF.Round(p.Y); else p.Z = MathF.Round(p.Z);
                result.Add(new(i, p, n, r < 57.6f ? 0 : r < 64 ? 1 : 2));
            }
        if (result.Count < 200) throw new InvalidDataException($"Too few temporal receivers: {result.Count}");
        return result.ToArray();
    }

    internal static void Measure(Terrain terrain, VolumeLodStreamer lod, VulkanRenderer g, PointLightFrame lighting,
        Matrix4x4 view, Vector3 eye, int w, int h, string output, string scene, string route)
    {
        var sun = lighting.Sun!;
        void Draw()
        {
            if (!g.Draw(view, out var t, lod.DrawList) || t.UploadedMeshes != 0 || sun.Overflows != 0)
                throw new InvalidDataException("A temporal capture lost settled shadow coverage.");
        }
        g.ProbeNextFrameDepth();
        Draw();
        double startHour = route == "wave-late" ? 15 : 8;
        var depth = g.ReadFrameDepth();
        var primary = Unproject(view, eye, depth, w, h, scene == "flat", startHour, (3, 3, w - 5, h - 5, Math.Max(7, w / 92)));
        var receivers = primary;
        if (route is "wave" or "wave-late")
        {
            var cliff = Unproject(view, eye, depth, w, h, false, startHour, SunWavePatches.Cliff);
            var grass = Unproject(view, eye, depth, w, h, false, startHour, SunWavePatches.Grass);
            receivers = [.. primary, .. cliff, .. grass];
        }
        // A fixed on-screen receiver that actually samples each cascade. Flat only exercises the near one.
        Receiver Marker(int band) => primary.Where(r => r.Band == band).DefaultIfEmpty(primary[0])
            .MinBy(r => Math.Abs(r.Pixel % w - w / 2) + Math.Abs(r.Pixel / w - h / 2));
        Receiver[] markers = [Marker(0), Marker(2)];
        var grids = new Dictionary<SectionCoord, VolumeGrid?>();
        (int, int) Query(Cell p)
        {
            if (!terrain.Bounds.Contains(p.Y)) return (0, 0);
            var section = SectionCoord.FromCell(p);
            if (!grids.TryGetValue(section, out var grid)) grids[section] = grid = lod.PublishedGridAt(section);
            return grid == null ? (-1, 0) : (grid.IsSolidAt(p) ? 1 : 0, grid.Brick.Level);
        }
        Func<Cell, (int, int)> lookup = Query;
        var linear = Enumerable.Range(0, 256).Select(b => b / 255.0 <= .04045 ? b / 255.0 / 12.92 : Math.Pow((b / 255.0 + .055) / 1.055, 2.4)).ToArray();
        using var projections = new StreamWriter(Path.Combine(output, "projection.csv"));
        projections.WriteLine("phase,frame,hour,cascade,Rx,Ry,Rz,Ux,Uy,Uz,Lx,Ly,Lz,snappedX,snappedY,front,half,depth,probeX,probeY,probeZ,probeBand,probeU,probeV,updates,hits");
        // Preserve a small native-resolution crop of the moving edge for A/B playback.
        var crop = SunWavePatches.Cliff;
        using var clip = !sun.ProbeVisibility && w == 3440
            ? File.Create(Path.Combine(output, "edge-384x216.rgba")) : null;
        var report = new List<object>();
        (string, double, int)[] segments = sun.ProbeVisibility ? [("paused", 0.0, 12), ("slow", .25, 121), ("normal", 1.0, 121), ("fast", 4.0, 121), ("off", 1.0, 24)] : [("normal", 1.0, 121)];
        foreach (var (phase, rate, frames) in segments)
        {
            sun.Cast = phase != "off";
            var tracks = new Track[primary.Length];
            var patches = new SunWavePatches(receivers.Skip(primary.Length).Select(r => r.Pixel).ToArray(), frames, w);
            Series[] bands = [new(), new(), new()];
            var clock = new WorldTime { Hours = startHour, DaySeconds = 120, Rate = rate, Paused = rate == 0 };
            for (int j = 0; j < frames; j++)
            {
                if (j > 0) clock.Advance(1.0 / 60);
                var day = SolarDay.At(clock.Hours);
                sun.Light = day.Sun;
                sun.Sky = day.Sky;
                lighting.Ambient = day.Ambient;
                g.ProbeColor = true;
                Draw();
                var rgba = g.ReadFrameColor();
                if (j > 0 && sun.Updates != (sun.Cast && rate != 0 ? 2 : 0)) throw new InvalidDataException("Unexpected shadow cache update.");
                int updates = sun.Updates, hits = sun.Hits;
                byte[]? unshadowed = null;
                if (!sun.ProbeVisibility)
                {
                    if (g.SelectedLights != 32 || lighting.Shadows?.ActiveId is null or 0)
                        throw new InvalidDataException("Combined shading lost point lights.");
                    if (clip != null)
                        for (int y = crop.Y; y < crop.Y + crop.Height; y++)
                            clip.Write(rgba.AsSpan(4 * (y * w + crop.X), 4 * crop.Width));
                    if (j is 0 or 60 or 120)
                        TextureDrawStudy.WritePreview(Path.Combine(output, $"lit-{j}.ppm"), rgba, w, h);
                    sun.Cast = false;
                    g.ProbeColor = true;
                    Draw();
                    unshadowed = g.ReadFrameColor();
                    sun.Cast = true;
                }
                for (int c = 0; c < sun.Cascades.Length; c++)
                {
                    var m = sun.Cascades[c].Map;
                    var p = markers[c].P;
                    double u = ((Vector3.Dot(m.Right, p) - m.X) / m.Half + 1) * sun.Side / 2;
                    double v = ((Vector3.Dot(m.Up, p) - m.Y) / m.Half + 1) * sun.Side / 2;
                    projections.WriteLine(FormattableString.Invariant($"{phase},{j},{clock.Hours:R},{c},{m.Right.X:R},{m.Right.Y:R},{m.Right.Z:R},{m.Up.X:R},{m.Up.Y:R},{m.Up.Z:R},{m.Light.X:R},{m.Light.Y:R},{m.Light.Z:R},{m.X:R},{m.Y:R},{m.Front:R},{m.Half:R},{m.Depth:R},{p.X:R},{p.Y:R},{p.Z:R},{markers[c].Band},{u:R},{v:R},{updates},{hits}"));
                }
                for (int k = 0; k < receivers.Length; k++)
                {
                    var r = receivers[k];
                    var s = bands[r.Band];
                    var dir = sun.Light.TowardSource;
                    float length = Math.Max(1, (terrain.Bounds.MaxYExclusive + 2 - r.P.Y) / dir.Y);
                    var hit = ShadowOracle.Walk(r.P, r.N, r.P + r.N * .002f + dir * length, default, 1400, lookup).Hit;
                    if (hit is ShadowOracle.Hit.Unknown or ShadowOracle.Hit.Exhausted)
                    {
                        if (k >= primary.Length) patches.Exclude(k - primary.Length);
                        else { s.Unknown++; tracks[k].End(s); }
                        continue;
                    }
                    bool lit = hit == ShadowOracle.Hit.Clear;
                    int state = lit ? 1 : 2;
                    int at = 4 * r.Pixel;
                    double value = linear[rgba[at]];
                    if (unshadowed != null)
                    {
                        // Express actual visible modulation in linear display luminance. Subtract the
                        // simultaneous unshadowed frame to cancel the sun's smooth change in colour.
                        double Loss(int c) => linear[unshadowed[at + c]] - linear[rgba[at + c]];
                        value = 1 - (.2126 * Loss(0) + .7152 * Loss(1) + .0722 * Loss(2));
                    }
                    if (k >= primary.Length)
                    {
                        patches.Record(k - primary.Length, j, lit, value);
                        continue;
                    }
                    ref var t = ref tracks[k];
                    if (phase == "off" && value != 1 || scene == "flat" && (!lit || value < .999))
                        throw new InvalidDataException($"Unexpected shadow on control {scene}/{phase}, receiver {r.P}, {value}, {hit}.");
                    s.Frames++;
                    if (lit) s.Clear++;
                    else s.Dark++;
                    if (sun.ProbeVisibility)
                    {
                        if (lit) { s.ClearError += 1 - value; if (value < .5) s.FalseDark++; }
                        else { s.DarkError += value; if (value >= .5) s.FalseLight++; }
                    }
                    double delta = Math.Abs(value - t.Last);
                    if (t.Previous == state)
                    {
                        s.Stable++;
                        s.Variation += delta;
                        s.Squared += delta * delta;
                        if (delta > .5) s.Hard++;
                        t.Travel += delta;
                        if ((t.Last >= .5) != (value >= .5)) t.Switches++;
                        if (phase == "paused" && delta != 0) throw new InvalidDataException("Paused visibility changed.");
                    }
                    else
                    {
                        if (t.Previous != 0) { s.Crossing++; s.EdgeVariation += delta; }
                        t.End(s); t.Start = value;
                    }
                    t.Previous = state; t.Last = value;
                }
            }
            for (int k = 0; k < tracks.Length; k++) tracks[k].End(bands[receivers[k].Band]);
            var switches = tracks.Select(t => t.Switches).Where(n => n > 0).Order().ToArray();
            report.Add(new
            {
                phase,
                rate,
                patches = patches.Results(),
                frames,
                receiversWithSwitches = switches.Length,
                switchedP95 = switches.Length == 0 ? 0 : switches[(int)Math.Ceiling(.95 * switches.Length) - 1],
                switchedMax = switches.LastOrDefault(),
                bands = bands.Select(b => b.Result())
            });
        }
        File.WriteAllText(Path.Combine(output, "temporal.json"), JsonSerializer.Serialize(new
        {
            scene,
            w,
            h,
            startHour,
            diagnosticVisibility = sun.ProbeVisibility,
            sun.Side,
            filter = sun.Filter.ToString(),
            receiverCounts = Enumerable.Range(0, 3).Select(i => primary.Count(r => r.Band == i)),
            report
        }));
    }
}
