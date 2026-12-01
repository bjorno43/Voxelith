using System.Runtime.CompilerServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class VolumeGainGrids(Terrain terrain)
{
    private readonly Dictionary<VolumeBrick, VolumeGrid> grids = [];
    public VolumeGrid Get(VolumeBrick b)
    {
        if (!grids.TryGetValue(b, out var grid)) grids.Add(b, grid = VolumeGrid.Generate(terrain, b, terrain.SnapshotVolumeEdits(b)));
        return grid;
    }

    public Func<Cell, int, Material> Reader(Func<Cell, VolumeBrick> locate)
    {
        VolumeGrid? last = null;
        return (cell, face) =>
        {
            if (last == null || !last.Contains(cell)) last = Get(locate(cell));
            return checked((byte)last.MaterialAt(cell, face));
        };
    }
}

internal sealed class VolumeGainGeometry
{
    private readonly Terrain terrain;
    private readonly VolumeCut baseline;
    private readonly VolumeBrick[] anchors;
    private readonly VolumeGainGrids grids;
    private readonly Dictionary<VolumeBrick, int> original = [];
    private readonly Dictionary<VolumeBrick, List<(VolumeBrick[][] Faces, int Triangles)>> variants = [];
    public readonly int BaseTriangles;
    internal static readonly int BytesPerTriangle = 3 * Unsafe.SizeOf<Vertex>();

    public VolumeGainGeometry(Terrain terrain, VolumeCut baseline, VolumeBrick[] anchors, VolumeGainGrids grids)
    {
        this.terrain = terrain;
        this.baseline = baseline;
        this.anchors = anchors;
        this.grids = grids;
        foreach (var b in baseline.Leaves)
            original.Add(b, Count(b, baseline.Neighbors(b)));
        BaseTriangles = original.Values.Sum();
    }

    public static IEnumerable<VolumeBrick> Children(VolumeBrick b, WorldBounds bounds)
    {
        for (int i = 0; i < 8; i++)
        {
            var c = b.Child(i & 3, i >> 2);
            if (c.Origin.Y < bounds.MaxYExclusive && c.Origin.Y + c.Size > bounds.MinY) yield return c;
        }
    }

    public VolumeCut Cut(int[] depths)
    {
        var leaves = new HashSet<VolumeBrick>(baseline.Leaves);
        for (int a = 0; a < anchors.Length; a++)
        {
            if (depths[a] == 0) continue;
            leaves.Remove(anchors[a]);
            foreach (var child in Children(anchors[a], terrain.Bounds))
                if (depths[a] == 1) leaves.Add(child);
                else leaves.UnionWith(Children(child, terrain.Bounds));
        }
        return VolumeCut.BalanceCameraLeaves(leaves, terrain.Bounds);
    }

    private int Count(VolumeBrick b, VolumeBrick[][] faces)
    {
        if (!variants.TryGetValue(b, out var known)) variants.Add(b, known = []);
        foreach (var variant in known)
        {
            bool equal = true;
            for (int f = 0; f < 6 && equal; f++) equal = variant.Faces[f].AsSpan().SequenceEqual(faces[f]);
            if (equal) return variant.Triangles;
        }
        var neighbors = faces.Select(side => Array.ConvertAll(side, grids.Get)).ToArray();
        int vertices = VolumeSeams.Build(grids.Get(b), neighbors).Length;
        if (vertices % 3 != 0) throw new InvalidOperationException("Incomplete mesh triangle.");
        known.Add((faces, vertices / 3));
        return vertices / 3;
    }

    internal readonly record struct Cost(int Triangles, int CollateralDelta, int BalanceLeaves, int Leaves)
    {
        public long MeshBytes => (long)Triangles * BytesPerTriangle;
    }

    public Cost Measure(VolumeCut cut, bool verifyFull = false)
    {
        int triangles = BaseTriangles, collateral = 0;
        void Change(VolumeBrick b, int difference)
        {
            triangles += difference;
            if (!anchors.Any(a => a.Level >= b.Level && VolumeBrick.At(b.First, a.Level) == a))
                collateral += difference;
        }
        foreach (var b in baseline.Leaves)
            if (!cut.Leaves.Contains(b)) Change(b, -original[b]);
        var affected = new HashSet<VolumeBrick>();
        foreach (var b in cut.Leaves)
            if (!original.ContainsKey(b))
            {
                affected.Add(b);
                foreach (var side in cut.Neighbors(b)) affected.UnionWith(side);
            }
        foreach (var b in affected) Change(b, Count(b, cut.Neighbors(b)) - original.GetValueOrDefault(b));
        if (verifyFull && triangles != cut.Leaves.Sum(b => Count(b, cut.Neighbors(b))))
            throw new InvalidOperationException("Local mesh cost differs from full selection.");
        var result = new Cost(triangles, collateral, cut.BalanceAddedBricks, cut.Leaves.Count);
        if (result.MeshBytes > VolumeLodStreamer.MeshBytesLimit || result.Leaves > VolumeCut.MaxBricks)
            throw new InvalidOperationException("Fixture exceeded the engine selection limits.");
        return result;
    }
}
