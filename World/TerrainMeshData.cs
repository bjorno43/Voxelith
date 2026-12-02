using System.Numerics;
using System.Runtime.InteropServices;

namespace Voxelith.World;

internal readonly record struct VoxelGpuVertex(int XAndAo, int Y, int Z, uint Surface)
{
    public const int Stride = 16;
    internal static VoxelGpuVertex Pack(Vector3 p, int ao, uint surface)
    {
        int x = (int)p.X, y = (int)p.Y, z = (int)p.Z;
        if (p != new Vector3(x, y, z) || x is < -536870912 or > 536870911 || (uint)ao > 3)
            throw new InvalidDataException("Expected an integral local terrain vertex.");
        return new((x << 2) | ao, y, z, surface);
    }
    internal Cell Local => new(XAndAo >> 2, Y, Z);
}

// Exactly one representation crosses the staging boundary. Ordinary meshes keep their CPU positions.
internal readonly struct TerrainMeshData
{
    internal Vertex[]? Ordinary { get; }
    internal VoxelGpuVertex[]? Packed { get; }
    internal int Length => Packed?.Length ?? Ordinary?.Length ?? 0;
    internal TerrainMeshData(Vertex[] vertices) => Ordinary = vertices;
    internal TerrainMeshData(VoxelGpuVertex[] vertices) => Packed = vertices;
    public static implicit operator TerrainMeshData(Vertex[] vertices) => new(vertices);

    internal void Write(Span<byte> destination, bool integerTerrain)
    {
        if (Packed != null)
        {
            if (!integerTerrain) throw new InvalidOperationException("Packed terrain requires the integer input layout.");
            MemoryMarshal.AsBytes(Packed.AsSpan()).CopyTo(destination);
        }
        else if (!integerTerrain || Ordinary is not { Length: > 0 } source || (source[0].Surface & Vertex.CrosshairOutline) != 0)
            MemoryMarshal.AsBytes(Ordinary.AsSpan()).CopyTo(destination);
        else
        {
            var target = MemoryMarshal.Cast<byte, VoxelGpuVertex>(destination);
            for (int i = 0; i < source.Length; i++)
                target[i] = VoxelGpuVertex.Pack(source[i].Position, 3, source[i].Surface);
        }
    }
}
