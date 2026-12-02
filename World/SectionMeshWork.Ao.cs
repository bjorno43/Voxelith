using System.Numerics;

namespace Voxelith.World;

internal sealed partial class SectionMeshWork
{
    private AoScratch? aoScratch;
    private const int AoVertexLimit = 65532;

    private sealed class AoScratch
    {
        public bool Overflow;
        public readonly byte[] Source = new byte[34 * 34 * 34];
        public readonly ulong[] Plane = new ulong[32 * 32];
        public readonly uint[] Materials = new uint[32 * 32 * 32];
        public readonly List<VoxelGpuVertex> Output = new(512);
    }

    // Only selected L0/L1 bricks reach this path. Resolve geometry at one-world-voxel pitch
    // so the smaller neighbor and the true cell exponent survive both mixed seams and clipped bands.
    internal static VoxelGpuVertex[]? BuildAo(VolumeGrid grid, VolumeGrid[][] neighbors, AoHalo halo,
        MaterialRegistry? registry)
    {
        var work = Rent();
        try
        {
            if (work.aoScratch == null)
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                work.aoScratch = new();
                work.Charge(start);
            }
            var buffers = work.aoScratch;
            int capacity = buffers.Output.Capacity;
            try
            {
                if (!halo.TryFill(buffers.Source)) return null;
                if (grid.Brick.Level != 0) return Mesh(buffers, grid, neighbors, registry);
                work.FillDetailHalo(grid, neighbors);
                buffers.Overflow = false;
                work.Emit(default(VertexQuads), 0, false, buffers, registry);
                return buffers.Overflow ? null : buffers.Output.ToArray();
            }
            finally
            {
                work.AddBytes((long)(buffers.Output.Capacity - capacity) * VoxelGpuVertex.Stride);
                buffers.Output.Clear();
            }
        }
        finally { work.Return(); }
    }

    private void AddBytes(long bytes)
    {
        if (bytes == 0) return;
        managedBytes += bytes;
        lock (pool) { liveBytes += bytes; peakBytes = Math.Max(peakBytes, liveBytes); }
    }

    private static int Corner(byte[] source, int p, int u, int v)
    {
        int a = source[p], b = source[p + u], c = source[p + v], d = source[p + u + v];
        return a + d == 2 || b + c == 2 ? 0 : 3 - a - b - c - d;
    }

    private static byte Signature(byte[] source, int p, int u, int v) => (byte)(
        Corner(source, p, -u, -v) | Corner(source, p, u, -v) << 2 |
        Corner(source, p, u, v) << 4 | Corner(source, p, -u, v) << 6);

    private static VoxelGpuVertex[]? Mesh(AoScratch b, VolumeGrid grid, VolumeGrid[][] neighbors, MaterialRegistry? registry)
    {
        int size = grid.Brick.Size, pitch = size + 2, layer = pitch * pitch;
        var origin = grid.Brick.Origin;
        if (size > 32) throw new ArgumentOutOfRangeException(nameof(grid));
        int Index(int x, int y, int z) => (y + 1) * layer + (z + 1) * pitch + x + 1;

        bool uniform = grid.State == SectionState.Uniform;
        if (uniform)
            b.Materials.AsSpan(0, size * size * size).Fill(grid.Face(0, 0, 0, 0));
        else
            for (int y = 0; y < size; y++)
                for (int z = 0; z < size; z++)
                    for (int x = 0; x < size; x++)
                        b.Materials[(y * size + z) * size + x] = grid.MaterialAt(origin + new Cell(x, y, z), 0);

        var plane = b.Plane.AsSpan(0, size * size);
        for (int side = 0; side < 6; side++)
        {
            var normal = Mesher.FaceNormal(side);
            var axisU = VolumeSeams.Point(side, 0, 1, 0);
            var axisV = VolumeSeams.Point(side, 0, 0, 1);
            int du = axisU.X + axisU.Z * pitch + axisU.Y * layer;
            int dv = axisV.X + axisV.Z * pitch + axisV.Y * layer;
            bool positive = (side & 1) == 0;
            int first = uniform && positive ? size - 1 : 0;
            int end = uniform ? first + 1 : size;
            for (int slice = first; slice < end; slice++)
            {
                plane.Clear();
                bool any = false;
                for (int v = 0; v < size; v++)
                    for (int u = 0; u < size; u++)
                    {
                        var p = VolumeSeams.Point(side, slice, u, v);
                        uint material = b.Materials[(p.Y * size + p.Z) * size + p.X];
                        if (material == 0) continue;
                        var outside = p + normal;
                        if ((uint)(slice + (positive ? 1 : -1)) < size)
                        {
                            if (b.Materials[(outside.Y * size + outside.Z) * size + outside.X] != 0) continue;
                        }
                        else if (VolumeSeams.Occupied(neighbors[side], origin + outside)) continue;

                        var world = origin + p;
                        material = grid.MaterialAt(world, side);
                        int exponent = BitOperations.TrailingZeroCount((uint)grid.StepAt(world.Y));
                        uint surface = Vertex.Pack(registry?[material].GpuSlot ?? material, side) | (uint)exponent << Vertex.LodShift;
                        byte signature = Signature(b.Source, Index(outside.X, outside.Y, outside.Z), du, dv);
                        plane[v * size + u] = 1UL << 40 | (ulong)surface << 8 | signature;
                        any = true;
                    }
                if (!any) continue;
                if (!EmitAoPlane(b, plane, side, slice, size)) return null;
            }
        }
        return b.Output.ToArray();
    }

    private void AppendDetailAoPlane<T>(AoScratch b, MaterialRegistry? registry, Span<T> materials,
        int side, int slice) where T : unmanaged, IBinaryInteger<T>
    {
        var plane = b.Plane.AsSpan(0, 256);
        plane.Clear();
        var normal = Mesher.FaceNormal(side);
        var uAxis = VolumeSeams.Point(side, 0, 1, 0);
        var vAxis = VolumeSeams.Point(side, 0, 0, 1);
        int du = uAxis.X + uAxis.Z * Pitch + uAxis.Y * Layer;
        int dv = vAxis.X + vAxis.Z * Pitch + vAxis.Y * Layer;
        for (int i = 0; i < materials.Length; i++)
        {
            if (materials[i] == T.Zero) continue;
            uint token = uint.CreateChecked(materials[i]);
            uint handle = identity ? token : handles![token];
            var outside = VolumeSeams.Point(side, slice, i & 15, i >> 4) + normal;
            var signature = Signature(b.Source, At(outside.X, outside.Y, outside.Z), du, dv);
            plane[i] = 1UL << 40 | (ulong)Vertex.Pack(registry?[handle].GpuSlot ?? handle, side) << 8 | signature;
        }
        b.Overflow = !EmitAoPlane(b, plane, side, slice, 16);
    }

    private static bool EmitAoPlane(AoScratch b, Span<ulong> plane, int side, int slice, int size)
    {
        var axisU = VolumeSeams.Point(side, 0, 1, 0);
        var axisV = VolumeSeams.Point(side, 0, 0, 1);
        bool positive = (side & 1) == 0;
        for (int v = 0; v < size; v++)
            for (int u = 0; u < size;)
            {
                ulong key = plane[v * size + u];
                if (key == 0) { u++; continue; }
                var (w, h) = Mesher.ConsumeRectangle(plane, size, size, u, v, key);
                if (b.Output.Count + 6 > AoVertexLimit) return false;
                var a = VolumeSeams.Point(side, slice + (positive ? 1 : 0), u, v).Position;
                EmitAo(b.Output, a, axisU.Position * w, axisV.Position * h, (uint)(key >> 8), (byte)key, positive);
                u += w;
            }
        return true;
    }

    private static void EmitAo(List<VoxelGpuVertex> output, Vector3 p, Vector3 u, Vector3 v,
        uint surface, byte signature, bool positive)
    {
        int la = signature & 3, lb = signature >> 2 & 3, lc = signature >> 4 & 3, ld = signature >> 6;
        var a = VoxelGpuVertex.Pack(p, la, surface);
        var b = VoxelGpuVertex.Pack(p + u, lb, surface);
        var c = VoxelGpuVertex.Pack(p + u + v, lc, surface);
        var d = VoxelGpuVertex.Pack(p + v, ld, surface);
        if (!positive) (b, d) = (d, b);
        output.Add(a);
        output.Add(b);
        if (la + lc > lb + ld) { output.Add(d); output.Add(b); }
        else { output.Add(c); output.Add(a); }
        output.Add(c);
        output.Add(d);
    }
}
