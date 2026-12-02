using System.Numerics;
using System.Runtime.CompilerServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal enum AoMode { Off, Corners, Exact, Unit }

internal interface IAoReferenceScene
{
    bool Solid(Cell cell);
    Vertex[] BaseMesh(VolumeBrick brick);
}

internal sealed class StreamingAoReference(VolumeGrid grid, VolumeGrid[][] neighbors, AoHalo halo,
    MaterialRegistry? materials) : IAoReferenceScene
{
    public bool Solid(Cell p)
    {
        var o = grid.Brick.Origin;
        return halo.Solid(p.X - o.X, p.Y - o.Y, p.Z - o.Z);
    }
    public Vertex[] BaseMesh(VolumeBrick brick) => VolumeSeams.Build(grid, neighbors, materials);
    public VoxelGpuVertex[] Build() => System.Runtime.InteropServices.MemoryMarshal.Cast<Vertex, VoxelGpuVertex>(
        AoMesher.Build(this, grid.Brick, AoMode.Exact).AsSpan()).ToArray();
}

internal static class AoMesher
{
    // Wire bytes for the pilot's signed-integer Vulkan attribute. Surface retains its original layout.
    private readonly record struct Wire(int XAndAo, int Y, int Z, uint Surface);
    internal static Vertex Encode(Vector3 p, int light, uint surface)
    {
        int x = (int)p.X, y = (int)p.Y, z = (int)p.Z;
        if (p != new Vector3(x, y, z) || x is < -536870912 or > 536870911 || (uint)light > 3)
            throw new InvalidDataException("Expected an integral terrain corner.");
        return Unsafe.BitCast<Wire, Vertex>(new((x << 2) | light, y, z, surface));
    }

    internal static (Vector3 Position, int Light) Decode(Vertex v)
    {
        var wire = Unsafe.BitCast<Vertex, Wire>(v);
        return (new(wire.XAndAo >> 2, wire.Y, wire.Z), wire.XAndAo & 3);
    }

    [ThreadStatic] private static byte[]? occupancy;
    internal static int Visibility(int a, int b, int corner) => a == 1 && b == 1 ? 0 : 3 - a - b - corner;

    internal static Vertex[] Build(IAoReferenceScene scene, VolumeBrick brick, AoMode mode)
    {
        var mesh = scene.BaseMesh(brick);
        if (mode == AoMode.Off || mesh.Length == 0) return mesh;
        if (brick.Level > 1) throw new InvalidDataException("AO pilot supports LOD 0 and 1.");
        int size = brick.Size, pitch = size + 2, slice = pitch * pitch;
        var halo = occupancy ??= new byte[34 * 34 * 34];
        var origin = brick.Origin;
        for (int y = -1; y <= size; y++)
            for (int z = -1; z <= size; z++)
                for (int x = -1; x <= size; x++)
                    halo[(y + 1) * slice + (z + 1) * pitch + x + 1] = (byte)(scene.Solid(origin + new Cell(x, y, z)) ? 1 : 0);

        var output = new List<Vertex>(mesh.Length);
        Span<ushort> mask = stackalloc ushort[32 * 32];
        for (int index = 0; index < mesh.Length; index += 6)
        {
            uint surface = mesh[index].Surface;
            var a = mesh[index].Position;
            var ab = mesh[index + 1].Position - a;
            var ad = mesh[index + 5].Position - a;
            int width = (int)ab.Length(), height = (int)ad.Length();
            var u = ab / width;
            var v = ad / height;
            var normal = Mesher.FaceNormal((int)(surface & 7));
            var outside = a + Vector3.Min(normal.Position, Vector3.Zero);
            int start = (int)(outside.Y + 1) * slice + (int)(outside.Z + 1) * pitch + (int)outside.X + 1;
            int du = (int)u.X + (int)u.Z * pitch + (int)u.Y * slice;
            int dv = (int)v.X + (int)v.Z * pitch + (int)v.Y * slice;
            if (mode == AoMode.Corners)
            {
                int endU = (width - 1) * du, endV = (height - 1) * dv;
                int signature = Corner(halo, start, -du, -dv) | Corner(halo, start + endU, du, -dv) << 2 |
                    Corner(halo, start + endU + endV, du, dv) << 4 | Corner(halo, start + endV, -du, dv) << 6;
                Emit(output, surface, a, ab, ad, signature);
                continue;
            }

            for (int j = 0; j < height; j++)
                for (int i = 0; i < width; i++)
                {
                    int p = start + i * du + j * dv;
                    mask[j * width + i] = (ushort)(Corner(halo, p, -du, -dv) | Corner(halo, p, du, -dv) << 2 |
                        Corner(halo, p, du, dv) << 4 | Corner(halo, p, -du, dv) << 6);
                }
            for (int j = 0; j < height; j++)
                for (int i = 0; i < width;)
                {
                    int row = j * width + i;
                    ushort signature = mask[row];
                    if (signature == 256) { i++; continue; }
                    int w = 1, h = 1;
                    if (mode == AoMode.Exact)
                    {
                        while (i + w < width && mask[row + w] == signature) w++;
                        while (j + h < height && !mask.Slice(row + h * width, w).ContainsAnyExcept(signature)) h++;
                    }
                    for (int k = 1; k < h; k++) mask.Slice(row + k * width, w).Fill(256);
                    Emit(output, surface, a + u * i + v * j, u * w, v * h, signature);
                    i += w;
                }
        }
        return output.ToArray();
    }

    private static int Corner(byte[] halo, int at, int du, int dv)
    {
        int a = halo[at + du], b = halo[at + dv], diagonal = halo[at + du + dv];
        if (halo[at] == 0) return Visibility(a, b, diagonal);
        // A coarse face can cut through a source voxel. Use the same four world cells
        // from either face owner: an occupied opposite pair fully occludes the corner.
        return diagonal == 1 || a + b == 2 ? 0 : 2 - a - b;
    }

    private static void Emit(List<Vertex> output, uint surface, Vector3 p, Vector3 u, Vector3 v, int signature)
    {
        int la = signature & 3, lb = (signature >> 2) & 3, lc = (signature >> 4) & 3, ld = signature >> 6;
        var a = Encode(p, la, surface); var b = Encode(p + u, lb, surface);
        var c = Encode(p + u + v, lc, surface); var d = Encode(p + v, ld, surface);
        output.Add(a); output.Add(b);
        if (la + lc > lb + ld)
        {
            output.Add(d); output.Add(b); output.Add(c);
        }
        else
        {
            output.Add(c); output.Add(a); output.Add(c);
        }
        output.Add(d);
    }
}
