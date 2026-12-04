using System.Numerics;
using System.Runtime.InteropServices;
using Voxelith.World;

namespace Voxelith.Graphics;

// Numeric values select the SUN_FILTER branch in the terrain fragment shader.
internal enum SunShadowFilter { Nearest = 0, Pcf2 = 1, Pcf3 = 2, Voxel = 3 }

// Camera-centred orthographic cascades over the published volumetric cut.
internal sealed class SunShadowMaps
{
    internal const int MaxCasters = 2048;
    internal readonly record struct Projection(Vector3 Right, Vector3 Up, Vector3 Light,
        double X, double Y, double Front, float Half, float Depth)
    {
        static double Dot(Vector3 n, Cell p) => (double)n.X * p.X + (double)n.Y * p.Y + (double)n.Z * p.Z;
        internal static Projection Around(Vector3 light, Cell eye, Vector3 fraction, float radius, int side)
        {
            var right = Vector3.Normalize(Vector3.Cross(Math.Abs(light.Z) > .99f ? Vector3.UnitY : Vector3.UnitZ, light));
            var up = Vector3.Cross(light, right);
            float half = radius / (1 - 4f / side);
            double texel = 2 * half / side;
            double Snap(Vector3 axis, double unit) => Math.Round((Dot(axis, eye) + Vector3.Dot(axis, fraction)) / unit) * unit;
            // Accept casters up to 192 voxels farther towards the sun than the receiver sphere.
            return new(right, up, light, Snap(right, texel), Snap(up, texel), Snap(light, 1) + half + 193,
                half, 2 * half + 194);
        }
        internal SunTransform At(Cell origin) => new(
            new(Right / Half, (float)((Dot(Right, origin) - X) / Half)),
            new(Up / Half, (float)((Dot(Up, origin) - Y) / Half)),
            new(-Light / Depth, (float)((Front - Dot(Light, origin)) / Depth)));

        internal bool Intersects(VolumeBrick brick)
        {
            var t = At(brick.Origin);
            return Axis(t.X, brick.Size, -1, 1) && Axis(t.Y, brick.Size, -1, 1) && Axis(t.Z, brick.Size, 0, 1);
        }
        private static bool Axis(Vector4 row, int size, float min, float max)
        {
            float h = size * .5f;
            float center = row.W + (row.X + row.Y + row.Z) * h;
            float extent = (Math.Abs(row.X) + Math.Abs(row.Y) + Math.Abs(row.Z)) * h;
            return center - extent <= max && center + extent >= min;
        }
    }

    internal sealed class Cascade(float radius)
    {
        internal readonly float Radius = radius;
        internal Projection Map;
        internal List<VolumeMesh> Casters = new();
        private List<VolumeMesh> Scratch = new();
        internal bool Valid, Dirty;
        private (long, long) publication = (-1, -1);

        internal int Select(Projection map, (long, long) version, IReadOnlyList<VolumeMesh> volumes)
        {
            bool moved = map != Map;
            if (!moved && publication == version) return 0;
            int tested = 0;
            Scratch.Clear();
            for (int i = 0; i < volumes.Count; i++)
            {
                tested++;
                var mesh = volumes[i];
                if (!map.Intersects(mesh.Brick)) continue;
                Scratch.Add(mesh);
                if (Scratch.Count > MaxCasters) break;
            }
            bool valid = Scratch.Count <= MaxCasters;
            Dirty = valid && (Dirty || !Valid || moved || !SameCasters());
            (Casters, Scratch) = (Scratch, Casters);
            Valid = valid;
            Map = map;
            publication = version;
            return tested;
        }

        private bool SameCasters()
        {
            if (Scratch.Count != Casters.Count) return false;
            var a = CollectionsMarshal.AsSpan(Scratch);
            var b = CollectionsMarshal.AsSpan(Casters);
            if (a.SequenceEqual(b)) return true;
            // Independent publications can enumerate the same unique mesh IDs in a different order.
            Scratch.Sort(static (l, r) => l.Id.CompareTo(r.Id));
            Casters.Sort(static (l, r) => l.Id.CompareTo(r.Id));
            return a.SequenceEqual(b);
        }
    }
    private readonly VolumeLodStreamer lod;
    internal Cascade[] Cascades { get; private set; }
    internal string? DeviceError { get; private set; }
    internal void DisableMaps(string reason)
    {
        DeviceError = reason;
        Cascades = [];
    }
    internal readonly int Side;
    internal readonly SunShadowFilter Filter;
    internal bool ProbeVisibility { get; init; }

    internal static SunShadowFilter ParseFilter(string value) => value switch
    {
        "nearest" => SunShadowFilter.Nearest,
        "pcf2" => SunShadowFilter.Pcf2,
        "pcf3" => SunShadowFilter.Pcf3,
        "voxel" => SunShadowFilter.Voxel,
        _ => throw new ArgumentException("Expected --sun-filter nearest|pcf2|pcf3|voxel.")
    };
    internal DirectionalLight Light;
    internal Vector3 Sky;
    internal bool Cast = true;
    internal int Updates, Hits, Overflows, Candidates;
    internal SunShadowMaps(VolumeLodStreamer lod, int count, int side, int distance, SunShadowFilter filter = SunShadowFilter.Nearest)
    {
        if (count is < 0 or > 4 || side is not (256 or 512 or 1024) || distance is < 32 or > 256)
            throw new ArgumentOutOfRangeException(nameof(count));
        this.lod = lod;
        Side = side;
        Filter = filter;
        Cascades = Enumerable.Range(0, count).Select(i => new Cascade(distance / (float)(1 << (count - i - 1)))).ToArray();
    }
    internal void Prepare(Cell eye, Vector3 fraction)
    {
        Updates = Hits = Candidates = Overflows = 0;
        var publication = (lod.Commits, lod.GroupPublications);
        foreach (var c in Cascades)
        {
            // Dirty remains set until the draw is actually recorded (acquire can skip a frame).
            if (!Cast || Light.Intensity == 0) continue;
            var map = Projection.Around(Light.TowardSource, eye, fraction, c.Radius, Side);
            Candidates += c.Select(map, publication, lod.DrawList.Volumes!);
            if (!c.Valid) Overflows++;
            else if (c.Dirty) Updates++;
            else Hits++;
        }
    }
}

internal readonly record struct SunTransform(Vector4 X, Vector4 Y, Vector4 Z);
