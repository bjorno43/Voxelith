using System.Diagnostics;
using System.Numerics;
using Voxelith.World;
using Voxelith.Demo;

namespace Voxelith.Benchmarks;

internal static class ShadowOracle
{
    internal enum Hit { Clear, Blocked, Unknown, Exhausted }
    private sealed record Source(SectionData Data, Dictionary<int, uint>? Edits, VolumeGrid? Grid);
    internal readonly record struct Trace(Hit Hit, int Steps, bool Mixed, Cell Cell);
    private readonly record struct Sample(Vector3 Position, Vector3 Normal, bool Shadowed);

    // All coordinates are local to the integer light anchor; never add a small bias to a huge absolute float.
    internal static Trace Walk(Vector3 surface, Vector3 normal, Vector3 lamp, Cell anchor, int budget,
        Func<Cell, (int Solid, int Level)> query)
    {
        var p = surface + normal * .002f;
        var d = lamp - p;
        static int Floor(float x) => (int)MathF.Floor(x);
        Cell cell = new(Floor(p.X), Floor(p.Y), Floor(p.Z));
        static float Inv(float x) => x == 0 ? float.PositiveInfinity : 1 / Math.Abs(x);
        static float First(float x, int c, float dx) => dx == 0 ? float.PositiveInfinity : ((dx > 0 ? c + 1 : c) - x) / dx;
        var stride = new Vector3(Inv(d.X), Inv(d.Y), Inv(d.Z));
        var t = new Vector3(First(p.X, cell.X, d.X), First(p.Y, cell.Y, d.Y), First(p.Z, cell.Z, d.Z));
        int levels = 0;
        for (int i = 1; i <= budget; i++)
        {
            var world = cell + anchor;
            var (solid, level) = query(world);
            if (level >= 0) levels |= 1 << level;
            bool mixed = (levels & (levels - 1)) != 0;
            if (solid != 0) return new(solid > 0 ? Hit.Blocked : Hit.Unknown, i, mixed, world);
            float next = Math.Min(t.X, Math.Min(t.Y, t.Z));
            if (next >= 1) return new(Hit.Clear, i, mixed, world);
            if (t.X == next) { cell = cell with { X = cell.X + Math.Sign(d.X) }; t.X += stride.X; }
            if (t.Y == next) { cell = cell with { Y = cell.Y + Math.Sign(d.Y) }; t.Y += stride.Y; }
            if (t.Z == next) { cell = cell with { Z = cell.Z + Math.Sign(d.Z) }; t.Z += stride.Z; }
        }
        return new(Hit.Exhausted, budget, (levels & (levels - 1)) != 0, cell + anchor);
    }

    internal static int Smoke()
    {
        var anchor = new Cell(-33554432, 16, 33554432);
        var p = new Vector3(4.5f, 1, 1.5f);
        var lamp = new Vector3(-4.5f, 6.5f, 1.5f);
        (int, int) Query(Cell world)
        {
            var c = new Cell(world.X - anchor.X, world.Y - anchor.Y, world.Z - anchor.Z);
            return (c == ShadowRooms.Door || c.Y == 0 ? 1 : 0, c.X < 2 ? 1 : 0);
        }
        var ray = Walk(p, Vector3.UnitY, lamp, anchor, 64, Query);
        if (ray.Hit != Hit.Blocked || ray.Cell != anchor + ShadowRooms.Door || !ray.Mixed ||
            Walk(p, Vector3.UnitY, lamp, anchor, 2, Query).Hit != Hit.Exhausted ||
            Walk(p, Vector3.UnitY, lamp, anchor, 64, c => (-1, 0)).Hit != Hit.Unknown ||
            Walk(p, Vector3.UnitY, lamp, anchor, 64, c => (c.Y <= anchor.Y ? 1 : 0, 0)).Hit != Hit.Clear)
            throw new InvalidDataException("DDA door, floor, unknown or budget failed.");
        var diagonal = Walk(new(.5f, .5f, .5f), Vector3.Zero, new(3.5f, 3.5f, 3.5f), default, 8,
            c => (c.X != c.Y || c.X != c.Z ? 1 : 0, 0));
        if (diagonal.Hit != Hit.Clear || diagonal.Steps != 4) throw new InvalidDataException("DDA corner tie failed.");
        var rooms = new ShadowRooms(9);
        (int, int) Rooms(Cell c) => (rooms.Sample(c) == 0 ? 0 : 1, 0);
        if (Walk(new(9.5f, 1, 6.5f), Vector3.UnitY, new(9.5f, 13, 6.5f), default, 32, Rooms).Cell.Y != 8 ||
            Walk(new(2.5f, 1, 6.5f), Vector3.UnitY, new(2.5f, 19, 6.5f), default, 32, Rooms).Cell.Y != 16 ||
            Walk(new(2.5f, 4.5f, -16), Vector3.Zero, new(2.5f, 4.5f, -8), default, 32, Rooms).Hit != Hit.Blocked ||
            Walk(new(7.5f, 4.5f, -16), Vector3.Zero, new(7.5f, 4.5f, -8), default, 32, Rooms).Hit != Hit.Clear)
            throw new InvalidDataException("Room ceiling, overhang or second doorway failed.");
        Console.WriteLine("Shadow DDA passed: signed anchor at 2^25, single voxel, mixed levels, unknown, exhaustion, floor bias and corner ties.");
        return 0;
    }

    internal static Func<object> Snapshot(string label, Terrain terrain, VolumeLodStreamer lod, Matrix4x4 vp, Vector3 eye,
        PointLight light, int w, int h, byte[] ambient, byte[] unshadowed, byte[] shadowed, float[] depth, bool room)
    {
        var anchor = new Cell((int)Math.Floor(light.Position.X), (int)Math.Floor(light.Position.Y), (int)Math.Floor(light.Position.Z));
        var lamp = light.RelativeTo(anchor);
        var sources = new Dictionary<SectionCoord, Source>();
        var first = SectionCoord.FromCell(anchor + new Cell(-33, -33, -33)); var last = SectionCoord.FromCell(anchor + new Cell(33, 33, 33));
        for (int y = first.Y; y <= last.Y; y++)
            for (int z = first.Z; z <= last.Z; z++)
                for (int x = first.X; x <= last.X; x++)
                {
                    var c = new SectionCoord(x, y, z);
                    var data = terrain.GetSection(c);
                    sources.Add(c, new(data, data.State == SectionState.Unknown ? terrain.SnapshotSectionEdits(c) : null, lod.PublishedGridAt(c)));
                }
        var generator = terrain.SectionGenerator;
        return () =>
        {
            var clock = Stopwatch.StartNew();
            var masks = new Dictionary<SectionCoord, AoMask>();
            int generated = 0;
            foreach (var (c, src) in sources)
            {
                var data = src.Data;
                if (data.State == SectionState.Unknown)
                {
                    data = Terrain.ApplySectionEdits(generator.GenerateSection(c), src.Edits); generated++;
                }
                masks.Add(c, AoMask.From(data));
            }
            double buildMs = clock.Elapsed.TotalMilliseconds;
            (int, int) Original(Cell c)
            {
                if (!generator.Bounds.Contains(c.Y)) return (0, 0);
                if (!masks.TryGetValue(SectionCoord.FromCell(c), out var m)) return (-1, 0);
                return (m.Solid(SectionCoord.Index(c)) ? 1 : 0, 0);
            }
            (int, int) Resident(Cell c) => generator.Bounds.Contains(c.Y) &&
                (!sources.TryGetValue(SectionCoord.FromCell(c), out var s) || s.Data.State == SectionState.Unknown) ? (-1, 0) : Original(c);
            (int, int) Published(Cell c)
            {
                if (!generator.Bounds.Contains(c.Y)) return (0, 0);
                if (!sources.TryGetValue(SectionCoord.FromCell(c), out var s) || s.Grid == null) return (-1, 0);
                return (s.Grid.IsSolidAt(c) ? 1 : 0, s.Grid.Brick.Level);
            }

            Func<Cell, (int, int)> originalQuery = Original, publishedQuery = Published, residentQuery = Resident;
            Matrix4x4.Invert(vp, out var inverse);
            Vector3 Position(int i)
            {
                var p = Vector4.Transform(new Vector4(2 * (i % w + .5f) / w - 1, 2 * (i / w + .5f) / h - 1, depth[i], 1), inverse);
                return new Vector3(p.X, p.Y, p.Z) / p.W;
            }
            var samples = new List<Sample>();
            int mixed = 0, mixedErrors = 0, offscreen = 0, offscreenLeaks = 0, sourceDiff = 0, sourceLeaks = 0, sourceDark = 0, leaks = 0, acne = 0, expectedLit = 0, expectedDark = 0;
            for (int y = 2; y < h - 2; y += 3)
                for (int x = 2; x < w - 2; x += 3)
                {
                    int i = y * w + x, k = i * 4;
                    if (depth[i] >= 1 || depth[i + 1] >= 1 || depth[i + w] >= 1) continue;
                    float gain = unshadowed[k] - ambient[k];
                    if (gain < 8) continue;
                    var p = Position(i);
                    var n = Vector3.Normalize(Vector3.Cross(Position(i + 1) - p, Position(i + w) - p));
                    if (Vector3.Dot(n, eye - p) < 0) n = -n;
                    var a = Vector3.Abs(n);
                    if (!(Math.Max(a.X, Math.Max(a.Y, a.Z)) > .9998f)) continue;
                    n = a.X > .99f ? Math.Sign(n.X) * Vector3.UnitX : a.Y > .99f ? Math.Sign(n.Y) * Vector3.UnitY : Math.Sign(n.Z) * Vector3.UnitZ;
                    if (n.X != 0) p.X = MathF.Round(p.X); else if (n.Y != 0) p.Y = MathF.Round(p.Y); else p.Z = MathF.Round(p.Z);
                    var s = new Sample(p - anchor.Position, n, (shadowed[k] - ambient[k]) < .5f * gain);
                    samples.Add(s);
                    var orig = Walk(s.Position, n, lamp, anchor, 192, originalQuery);
                    var mesh = Walk(s.Position, n, lamp, anchor, 192, publishedQuery);
                    if (mesh.Hit is Hit.Unknown or Hit.Exhausted || orig.Hit is Hit.Unknown or Hit.Exhausted)
                        throw new InvalidDataException("Incomplete reference volume inside measured light.");
                    bool blocked = mesh.Hit == Hit.Blocked, sb = orig.Hit == Hit.Blocked;
                    if (blocked) expectedDark++; else expectedLit++;
                    if (blocked && !s.Shadowed) leaks++;
                    if (!blocked && s.Shadowed) acne++;
                    if (sb != blocked) sourceDiff++;
                    if (sb && !s.Shadowed) sourceLeaks++;
                    if (!sb && s.Shadowed) sourceDark++;
                    if (mesh.Mixed) { mixed++; if (blocked != s.Shadowed) mixedErrors++; }
                    if (blocked)
                    {
                        var q = Vector4.Transform(new Vector4(mesh.Cell.Position + new Vector3(.5f), 1), vp);
                        if (q.W <= 0 || Math.Abs(q.X) > q.W || Math.Abs(q.Y) > q.W || q.Z < 0 || q.Z > q.W)
                        { offscreen++; if (!s.Shadowed) offscreenLeaks++; }
                    }
                }
            if (samples.Count < 50) throw new InvalidDataException($"Too few illuminated probes in {label}: {samples.Count}.");
            var traversal = new List<object>();
            foreach (int budget in new[] { 16, 64, 128 })
            {
                long start = Stopwatch.GetTimestamp(), steps = 0;
                int clear = 0, blocked = 0, unknown = 0, exhausted = 0;
                foreach (var s in samples)
                {
                    var t = Walk(s.Position, s.Normal, lamp, anchor, budget, residentQuery);
                    steps += t.Steps;
                    switch (t.Hit) { case Hit.Clear: clear++; break; case Hit.Blocked: blocked++; break; case Hit.Unknown: unknown++; break; default: exhausted++; break; }
                }
                traversal.Add(new { budget, clear, blocked, unknown, exhausted, steps, Ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds });
            }
            int Patch(Vector3 p)
            {
                var clip = Vector4.Transform(new Vector4(p, 1), vp);
                int x = (int)((.5f + .5f * clip.X / clip.W) * w), y = (int)((.5f + .5f * clip.Y / clip.W) * h);
                if (x < 0 || x >= w || y < 0 || y >= h) return -1;
                int i = x + y * w;
                if (Vector3.Distance(Position(i), p) > .15f || unshadowed[4 * i] - ambient[4 * i] < 8) return -1;
                return shadowed[4 * i] - ambient[4 * i] > .5f * (unshadowed[4 * i] - ambient[4 * i]) ? 1 : 0;
            }
            int door = room ? Patch(new(4.5f, 1, 1.5f)) : -1, wall = room ? Patch(new(4.5f, 1, -4.5f)) : -1;
            return new
            {
                label,
                Samples = samples.Count,
                expectedLit,
                expectedDark,
                leaks,
                acne,
                sourceDiff,
                sourceLeaks,
                sourceDark,
                mixed,
                mixedErrors,
                offscreen,
                offscreenLeaks,
                door,
                wall,
                sections = sources.Count,
                generated,
                maskBytes = masks.Values.Sum(m => m.Bytes),
                buildMs,
                traversal
            };
        };
    }
}
