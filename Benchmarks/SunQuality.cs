using System.Numerics;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class SunQuality
{
    internal static int Contracts()
    {
        CheckInteractiveShutter();
        CheckWorldClockOptions();
        var clock = new WorldTime { Hours = -1, DaySeconds = 120, Rate = 2 };
        clock.Advance(5);
        if (clock.Hours != 1) throw new InvalidDataException("Day wrap failed.");
        clock.Paused = true; clock.Advance(120);
        if (clock.Hours != 1) throw new InvalidDataException("Paused clock advanced.");
        clock.Paused = false; clock.Rate = 0; clock.Advance(120);
        if (clock.Hours != 1) throw new InvalidDataException("Zero-rate clock advanced.");
        var night = SolarDay.At(0); var day = SolarDay.At(12);
        if (night.Sun.Intensity != 0 || day.Sun.Intensity < .9f || night.Sky.Length() >= .1f * day.Sky.Length() ||
            Vector3.Distance(SolarDay.At(0).Sky, SolarDay.At(24).Sky) > .00001f)
            throw new InvalidDataException("Invalid day or night endpoints.");
        var p = new Cell(33554432, 8, -33554432);
        var map = SunShadowMaps.Projection.Around(Vector3.UnitY, p, Vector3.Zero, 64, 512);
        var next = SunShadowMaps.Projection.Around(Vector3.UnitY, p, new(.00001f, 0, 0), 64, 512);
        var a = map.At(p); var b = map.At(p + new Cell(1, 0, 0));
        if (map != next || Math.Abs((b.X.W - a.X.W) - a.X.X) > .0001f || !float.IsFinite(a.Z.W))
            throw new InvalidDataException("Signed split-origin or snapped transform changed.");
        var cascade = new SunShadowMaps.Cascade(256);
        var space = SunShadowMaps.Projection.Around(Vector3.UnitY, default, Vector3.Zero, 256, 512);
        var meshes = new List<VolumeMesh>();
        for (int y = 0; y < 8; y++)
            for (int z = -8; z <= 8; z++)
                for (int x = -8; x <= 8; x++) meshes.Add(new(VolumeBrick.At(new(x, y, z), 0), meshes.Count + 1));
        cascade.Select(space, (1, 0), meshes);
        if (cascade.Valid || cascade.Dirty || cascade.Casters.Count > SunShadowMaps.MaxCasters + 1)
            throw new InvalidDataException("A clipped caster list became sampleable.");
        meshes.RemoveRange(2, meshes.Count - 2);
        cascade.Select(space, (2, 0), meshes);
        if (!cascade.Valid || !cascade.Dirty) throw new InvalidDataException("Sun map failed to recover from overflow.");
        cascade.Dirty = false;
        meshes.Reverse();
        cascade.Select(space, (3, 0), meshes);
        if (cascade.Dirty || cascade.Select(space, (3, 0), meshes) != 0) throw new InvalidDataException("Unchanged casters invalidated the cache.");
        meshes[0] = meshes[0] with { Id = 4000 };
        cascade.Select(space, (4, 0), meshes);
        if (!cascade.Dirty) throw new InvalidDataException("Stale solar mesh revision.");
        Console.WriteLine("Interactive hut shutter, world time, day/night endpoints and snapped signed light-space transforms passed.");
        return 0;
    }

    private static void CheckWorldClockOptions()
    {
        string[] defaults = ["--sun"];
        if (WorldDaylight.Parse(ref defaults) is not { Filter: SunShadowFilter.Voxel, Size: 1024, Cascades: 2, Distance: 128 })
            throw new InvalidDataException("Unexpected interactive sun shadow profile.");
        string[] options = ["--sun", "--sun-filter", "pcf3", "--hour", "-1", "--day-seconds", "60", "--time-rate", "2", "--time-paused",
            "--cascades", "4", "--sun-size", "1024", "--sun-distance", "256", "--world", "example"];
        var day = WorldDaylight.Parse(ref options)!;
        if (options is not ["--world", "example"] || day.Clock.Hours != 23 || !day.Clock.Paused ||
            day.Filter != SunShadowFilter.Pcf3 || day.Cascades != 4 || day.Size != 1024 || day.Distance != 256) throw new InvalidDataException("World daylight options lost.");
        foreach (int hz in new[] { 30, 240 })
        {
            day.Clock.Hours = 23; day.Clock.Paused = false;
            for (int i = 0; i < 10 * hz; i++) day.Clock.Advance(1.0 / hz);
            if (Math.Abs(day.Clock.Hours - 7) > 1e-8) throw new InvalidDataException("Clock depends on update frequency.");
        }
    }

    private static void CheckInteractiveShutter()
    {
        var terrain = new Terrain(new SolarHut(8, interactiveWindow: true), retainUnloadedEdits: true);
        void Edit(Cell p, uint material)
        {
            if (terrain.SetSection(p, material, stackalloc SectionCoord[4]) == 0)
                throw new InvalidDataException("Shutter edit did not change a resident voxel.");
        }
        bool PanelHit(Vector3 eye)
        {
            var delta = SolarHut.PanelCenter - eye;
            return terrain.Cast(eye, Vector3.Normalize(delta), delta.Length() + .6f, stopAtUnknown: true)?.Hit
                == SolarHut.Shutter + new Cell(0, 0, 1);
        }
        SolarHut.TogglePanel(terrain, Edit);
        if (SolarHut.ReadPanel(terrain) != SolarHut.PanelState.Unloaded || terrain.EditRevision != 0)
            throw new InvalidDataException("Unloaded shutter accepted an edit.");
        for (int x = -1; x <= 1; x++)
        {
            var section = new SectionCoord(x, 0, 0);
            terrain.LoadSection(section, terrain.GenerateSection(section));
        }
        if (SolarHut.ReadPanel(terrain) != SolarHut.PanelState.Open || PanelHit(SolarHut.InsideEye) || PanelHit(SolarHut.OutsideEye))
            throw new InvalidDataException("The generated shutter did not start open.");
        Edit(SolarHut.Shutter, DemoMaterials.Snow);
        if (SolarHut.ReadPanel(terrain) != SolarHut.PanelState.Partial) throw new InvalidDataException("Partial shutter not detected.");
        SolarHut.TogglePanel(terrain, Edit);
        if (terrain.EditRevision != 9 || terrain.Get(SolarHut.Shutter) != DemoMaterials.Snow ||
            SolarHut.ReadPanel(terrain) != SolarHut.PanelState.Closed || !PanelHit(SolarHut.InsideEye) || !PanelHit(SolarHut.OutsideEye))
            throw new InvalidDataException("Closed shutter did not cover both preset sightlines.");
        SolarHut.TogglePanel(terrain, Edit);
        if (terrain.EditRevision != 18 || SolarHut.ReadPanel(terrain) != SolarHut.PanelState.Open)
            throw new InvalidDataException("Reopening did not clear the complete panel.");
    }

    internal static void CheckNight(Matrix4x4 view, byte[] night, byte[] withLamp, int width, int height)
    {
        var clip = Vector4.Transform(new Vector4(-1.5f, 2, -1.5f, 1), view);
        int x = (int)((.5f + .5f * clip.X / clip.W) * width), y = (int)((.5f + .5f * clip.Y / clip.W) * height);
        int lit = 0;
        for (int i = 0; i < night.Length; i += 4) if (withLamp[i] - night[i] > 8) lit++;
        if ((uint)x >= width || (uint)y >= height || night[4 * (y * width + x)] < 210 || lit < 50)
            throw new InvalidDataException($"Night ember or point-light contribution absent ({x},{y}, {lit} pixels).");
    }

    internal static object Horizon(Matrix4x4 view, Vector3 eye, float[] depth, byte[] day, byte[] night, int width, int height)
    {
        Matrix4x4.Invert(view, out var inverse);
        int sky = 0, far = 0;
        long daySky = 0, nightSky = 0, dayFar = 0, nightFar = 0;
        for (int i = 0; i < depth.Length; i += 7)
        {
            int blue = i * 4 + 2;
            if (depth[i] >= 1)
            { sky++; daySky += day[blue]; nightSky += night[blue]; continue; }
            var p = Vector4.Transform(new Vector4(2 * (i % width + .5f) / width - 1, 2 * (i / width + .5f) / height - 1, depth[i], 1), inverse);
            if (Vector3.Distance(new Vector3(p.X, p.Y, p.Z) / p.W, eye) < 320) continue;
            far++; dayFar += day[blue]; nightFar += night[blue];
        }
        if (sky < 50 || far < 50 || nightSky > .35 * daySky || nightFar > .6 * dayFar)
            throw new InvalidDataException($"Invalid sky/terrain night transition ({sky} sky, {far} distant samples).");
        return new { sky, far, daySky = daySky / (double)sky, nightSky = nightSky / (double)sky, dayFar = dayFar / (double)far, nightFar = nightFar / (double)far };
    }

    internal static object Receivers(Terrain terrain, VolumeLodStreamer lod, Matrix4x4 vp, Vector3 eye, SunShadowMaps sun,
        float[] depth, byte[] ambient, byte[] direct, byte[] actual, int w, int h, int stage, bool hut)
    {
        Matrix4x4.Invert(vp, out var inverse);
        Vector3 Position(int i)
        {
            var p = Vector4.Transform(new Vector4(2 * (i % w + .5f) / w - 1, 2 * (i / w + .5f) / h - 1, depth[i], 1), inverse);
            return new Vector3(p.X, p.Y, p.Z) / p.W;
        }
        var grids = new Dictionary<SectionCoord, VolumeGrid?>();
        (int, int) Query(Cell p)
        {
            if (!terrain.Bounds.Contains(p.Y)) return (0, 0);
            var section = SectionCoord.FromCell(p);
            if (!grids.TryGetValue(section, out var g)) grids[section] = g = lod.PublishedGridAt(section);
            return g == null ? (-1, 0) : (g.IsSolidAt(p) ? 1 : 0, g.Brick.Level);
        }
        (int Clear, int Known) ContactCoverage(int x, int y, float z, Vector3 p, Vector3 n, Vector3 direction)
        {
            // Resolve a near-corner contact as a pixel footprint, independently of
            // the shadow raster. Trace the same receiving plane at 8x8 subpixels.
            int clear = 0, known = 0;
            for (int sy = 0; sy < 8; sy++)
                for (int sx = 0; sx < 8; sx++)
                {
                    var q = Vector4.Transform(new Vector4(2 * (x + (sx + .5f) / 8) / w - 1,
                        2 * (y + (sy + .5f) / 8) / h - 1, z, 1), inverse);
                    var ray = new Vector3(q.X, q.Y, q.Z) / q.W - eye;
                    var start = eye + ray * (Vector3.Dot(p - eye, n) / Vector3.Dot(ray, n));
                    var sample = ShadowOracle.Walk(start, n, start + direction * 704, default, 1400, Query);
                    if (sample.Hit == ShadowOracle.Hit.Clear) clear++;
                    if (sample.Hit is ShadowOracle.Hit.Clear or ShadowOracle.Hit.Blocked) known++;
                }
            return (clear, known);
        }
        int lit = 0, dark = 0, leaks = 0, acne = 0, band = 0, bandErrors = 0, offscreen = 0, offscreenLeaks = 0, unknown = 0;
        int darkenedContact = 0, peakClosedPatchGain = 0, contactHalfLinear = 0, fullyBlockedContactLeaks = 0;
        double maxContactFraction = 0;
        object? brightestContact = null;
        static double Linear(byte srgb)
        {
            double v = srgb / 255.0;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }
        int patch = 0, patchLit = 0, grazing = 0, grazingErrors = 0, longShadows = 0, longLeaks = 0, contact = 0, contactLeaks = 0;
        int fixedSamples = 0, fixedErrors = 0, distantBlocked = 0, distantLeaks = 0;
        var direction = sun.Light.TowardSource;
        for (int y = 2; y < h - 2; y += 3)
            for (int x = 2; x < w - 2; x += 3)
            {
                int i = y * w + x, k = 4 * i;
                if (depth[i] >= 1 || depth[i + 1] >= 1 || depth[i + w] >= 1) continue;
                int gain = direct[k] - ambient[k];
                if (gain < 8) continue;
                var p = Position(i);
                float distance = Vector3.Distance(p, eye);
                // Evaluate the same receivers and the same sun ray for every requested shadow distance.
                if (distance > 230.4f) continue;
                var n = Vector3.Normalize(Vector3.Cross(Position(i + 1) - p, Position(i + w) - p));
                if (Vector3.Dot(n, eye - p) < 0) n = -n;
                var a = Vector3.Abs(n);
                if (!(Math.Max(a.X, Math.Max(a.Y, a.Z)) > .9998f)) continue;
                n = a.X > .99f ? Math.Sign(n.X) * Vector3.UnitX : a.Y > .99f ? Math.Sign(n.Y) * Vector3.UnitY : Math.Sign(n.Z) * Vector3.UnitZ;
                if (n.X != 0) p.X = MathF.Round(p.X); else if (n.Y != 0) p.Y = MathF.Round(p.Y); else p.Z = MathF.Round(p.Z);
                var trace = ShadowOracle.Walk(p, n, p + direction * 704, default, 1400, Query);
                if (trace.Hit is ShadowOracle.Hit.Unknown or ShadowOracle.Hit.Exhausted) { unknown++; continue; }
                bool blocked = trace.Hit == ShadowOracle.Hit.Blocked;
                bool illuminated = 2 * (actual[k] - ambient[k]) >= gain;
                fixedSamples++;
                if (blocked == illuminated) fixedErrors++;
                if (distance > .9f * sun.Cascades[^1].Radius)
                {
                    if (blocked) { distantBlocked++; if (illuminated) distantLeaks++; }
                    continue;
                }
                if (blocked) { dark++; if (illuminated) leaks++; } else { lit++; if (!illuminated) acne++; }
                bool wrong = blocked == illuminated;
                foreach (var c in sun.Cascades)
                    if (distance >= .9f * c.Radius && distance < c.Radius) { band++; if (wrong) bandErrors++; }
                if (Vector3.Dot(n, direction) < .25f) { grazing++; if (wrong) grazingErrors++; }
                if (blocked)
                {
                    float separation = Vector3.Distance(trace.Cell.Position + new Vector3(.5f), p);
                    if (separation >= 16) { longShadows++; if (illuminated) longLeaks++; }
                    if (separation <= 1.5f)
                    {
                        contact++;
                        if (illuminated) contactLeaks++; // Historical half-contrast measurement on sRGB bytes.
                        if (actual[k] == ambient[k]) darkenedContact++;
                        double baseline = Linear(ambient[k]);
                        double fraction = (Linear(actual[k]) - baseline) / (Linear(direct[k]) - baseline);
                        if (fraction >= .5) contactHalfLinear++;
                        if (fraction > maxContactFraction || fraction >= .5)
                        {
                            var (clear, known) = ContactCoverage(x, y, depth[i], p, n, direction);
                            if (fraction >= .5 && clear == 0 && known == 64) fullyBlockedContactLeaks++;
                            if (fraction >= maxContactFraction)
                            {
                                maxContactFraction = fraction;
                                brightestContact = new { x, y, clear, known, px = p.X, py = p.Y, pz = p.Z, nx = n.X, ny = n.Y, nz = n.Z,
                                    bx = trace.Cell.X, by = trace.Cell.Y, bz = trace.Cell.Z, distance, incidence = Vector3.Dot(n, direction) };
                            }
                        }
                    }
                    var clip = Vector4.Transform(new Vector4(trace.Cell.Position + new Vector3(.5f), 1), vp);
                    if (clip.W <= 0 || Math.Abs(clip.X) > clip.W || Math.Abs(clip.Y) > clip.W || clip.Z < 0 || clip.Z > clip.W)
                    { offscreen++; if (illuminated) offscreenLeaks++; }
                }
                if (hut && n.Y > 0 && p.Y == 2)
                {
                    // Pick rays through the interior of the one-voxel opening at BOTH wall faces.
                    var front = p + direction * ((7 - p.X) / direction.X);
                    var back = p + direction * ((8 - p.X) / direction.X);
                    if (front.Y > 5.04f && back.Y < 5.96f && front.Z > .04f && back.Z < .96f)
                    {
                        patch++;
                        if (illuminated) patchLit++;
                        if (stage == 1) peakClosedPatchGain = Math.Max(peakClosedPatchGain, actual[k] - ambient[k]);
                    }
                }
            }
        bool standard = sun.Cascades.Length == 2 && sun.Side == 512 && sun.Cascades[^1].Radius == 128;
        if (lit + dark < 100 || hut && (patch < 5 || standard && (stage == 1 ? patchLit != 0 : patchLit < patch * .75)))
            throw new InvalidDataException($"Sun receiver fixture stage {stage}: lit {lit}, dark {dark}, window {patchLit}/{patch}, leaks {leaks}.");
        return new { stage, peakClosedPatchGain, darkenedContact, contactHalfLinear, fullyBlockedContactLeaks, maxContactFraction, brightestContact, lit, dark, leaks, acne, unknown, band, bandErrors, offscreen, offscreenLeaks, grazing, grazingErrors, patch, patchLit, longShadows, longLeaks, contact, contactLeaks, fixedSamples, fixedErrors, distantBlocked, distantLeaks };
    }
}
