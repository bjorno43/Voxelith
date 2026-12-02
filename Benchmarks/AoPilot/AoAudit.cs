using System.Numerics;
using System.Runtime.InteropServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class AoAudit
{
    internal static bool Same(Vertex[] a, Vertex[] b) =>
        MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan()));

    internal static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static float Interpolate(float a, float b, float c, float d, float u, float v, bool flip)
    {
        if (flip)
            return u + v <= 1 ? a + u * (b - a) + v * (d - a) : c + (1 - u) * (d - c) + (1 - v) * (b - c);
        return u >= v ? a + u * (b - a) + v * (c - b) : a + v * (d - a) + u * (c - d);
    }

    private static Cell CellAt(Vector3 p) => new((int)p.X, (int)p.Y, (int)p.Z);
    private readonly record struct Face(Cell Point, uint Surface);

    internal static object Measure(AoScene scene, AoMode mode, Vertex[][] meshes)
    {
        Check(Enumerable.Range(0, 8).Select(i => AoMesher.Visibility(i & 1, (i >> 1) & 1, i >> 2))
            .SequenceEqual(new[] { 3, 2, 2, 0, 2, 1, 1, 0 }), "AO truth table");
        uint word = Vertex.Pack(Vertex.SlotMask, 5) | (15u << Vertex.LodShift);
        var packed = AoMesher.Encode(new(-1024, 17, 512), 2, word);
        Check(packed.Surface == word && AoMesher.Decode(packed) == (new Vector3(-1024, 17, 512), 2), "AO vertex roundtrip");

        long samples = 0, bad = 0, flips = 0;
        double error = 0, maximum = 0;
        int contacts = 0; float maxContactDelta = 0;
        var fineBoundary = new Dictionary<(Cell, int), float>();
        var levels = new int[4];
        var expected = new HashSet<Face>();
        var actual = new HashSet<Face>();
        for (int id = 0; id < scene.Bricks.Length; id++)
        {
            var brick = scene.Bricks[id];
            Visit(scene.BaseMesh(brick), true);
            Visit(meshes[id], false);
            void Visit(Vertex[] vertices, bool reference)
            {
                (Vector3 P, int L) At(int i) => reference || mode == AoMode.Off ? (vertices[i].Position, 3) : AoMesher.Decode(vertices[i]);
                for (int n = 0; n < vertices.Length; n += 6)
                {
                    uint surface = vertices[n].Surface;
                    int face = (int)(surface & 7);
                    var normal = Mesher.FaceNormal(face).Position;
                    var (a, la) = At(n); var (b, lb) = At(n + 1); var (d, ld) = At(n + 5);
                    bool flip = At(n + 2).P == d;
                    int lc = At(flip ? n + 4 : n + 2).L;
                    for (int k = n; k < n + 6; k += 3)
                        Check(Vector3.Dot(Vector3.Cross(At(k + 1).P - At(k).P, At(k + 2).P - At(k).P), normal) > 0, "Inverted triangle");
                    if (!reference && flip) flips++;
                    var u = Vector3.Normalize(b - a); var v = Vector3.Normalize(d - a);
                    int width = (int)(b - a).Length(), height = (int)(d - a).Length();
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                        {
                            var p = brick.Origin.Position + a + u * x + v * y;
                            Check((reference ? expected : actual).Add(new(CellAt(p), surface)), "Overlapping face texel");
                            if (reference) continue;
                            var outside = p + Vector3.Min(normal, Vector3.Zero);
                            int Light(int dx, int dy)
                            {
                                int sideU = scene.Solid(CellAt(outside + dx * u)) ? 1 : 0;
                                int sideV = scene.Solid(CellAt(outside + dy * v)) ? 1 : 0;
                                int opposite = scene.Solid(CellAt(outside + dx * u + dy * v)) ? 1 : 0;
                                int self = scene.Solid(CellAt(outside)) ? 1 : 0;
                                return sideU + sideV == 2 || opposite + self == 2 ? 0 : 3 - self - sideU - sideV - opposite;
                            }
                            int qa = Light(-1, -1), qb = Light(1, -1), qc = Light(1, 1), qd = Light(-1, 1);
                            levels[qa]++; levels[qb]++; levels[qc]++; levels[qd]++;
                            // Include unit corners (also fine T-junctions) and the diagonal midpoint.
                            for (int probe = 0; probe < 5; probe++)
                            {
                                float sx = probe == 4 ? .5f : probe & 1, sy = probe == 4 ? .5f : probe >> 1;
                                float light = Interpolate(la, lb, lc, ld, (x + sx) / width, (y + sy) / height, flip);
                                float truth = Interpolate(qa, qb, qc, qd, sx, sy, qa + qc > qb + qd);
                                float diff = Math.Abs(light - truth);
                                error += diff; maximum = Math.Max(maximum, diff); samples++;
                                if (diff > 1e-4f) bad++;
                                var corner = p + u * sx + v * sy;
                                if (probe == 4 || corner.X != 0 || normal.X != 0) continue;
                                var key = (CellAt(corner), face);
                                if (brick.Level == 0) fineBoundary[key] = light;
                                else if (fineBoundary.TryGetValue(key, out float other))
                                {
                                    contacts++;
                                    maxContactDelta = Math.Max(maxContactDelta, Math.Abs(other - light));
                                }
                            }
                        }
                }
            }
        }
        Check(actual.SetEquals(expected), "Changed material or geometric face coverage");
        if (mode is AoMode.Exact or AoMode.Unit)
            Check(maximum < 1e-4 && maxContactDelta < 1e-4, "AO interpolation or mixed boundary mismatch");
        if (scene.Bricks.Any(b => b.Level == 1)) Check(contacts > 0, "Missing mixed seam samples");
        return new
        {
            FaceCells = actual.Count,
            Samples = samples,
            MeanAbsoluteLevels = error / samples,
            MaxAbsoluteLevels = maximum,
            WrongSamples = bad,
            MixedSeamSamples = contacts,
            MaxSeamDelta = maxContactDelta,
            ReferenceHistogram = levels,
            FlippedQuads = flips
        };
    }
}
