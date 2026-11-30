using System.Numerics;

namespace Voxelith.Graphics;

internal readonly record struct TerrainFrustum(Vector4 Left, Vector4 Right, Vector4 Lower, Vector4 Upper,
    Vector4 Near, Vector4 Far)
{
    public static TerrainFrustum From(Matrix4x4 matrix)
    {
        // System.Numerics uses row vectors. Vulkan clips X/Y to [-W,W] and Z to [0,W].
        var x = new Vector4(matrix.M11, matrix.M21, matrix.M31, matrix.M41);
        var y = new Vector4(matrix.M12, matrix.M22, matrix.M32, matrix.M42);
        var z = new Vector4(matrix.M13, matrix.M23, matrix.M33, matrix.M43);
        var w = new Vector4(matrix.M14, matrix.M24, matrix.M34, matrix.M44);
        return new(w + x, w - x, w + y, w - y, z, w - z);
    }

    public bool Intersects(Vector4 min, Vector4 max) =>
        Inside(Left, min, max) && Inside(Right, min, max) && Inside(Lower, min, max) &&
        Inside(Upper, min, max) && Inside(Near, min, max) && Inside(Far, min, max);

    private static bool Inside(Vector4 plane, Vector4 min, Vector4 max)
    {
        var corner = new Vector4(plane.X >= 0 ? max.X : min.X, plane.Y >= 0 ? max.Y : min.Y,
            plane.Z >= 0 ? max.Z : min.Z, 1);
        return Vector4.Dot(plane, corner) >= -.01f;
    }
}

internal enum TerrainRenderMode { Legacy, Unculled, Cpu, Gpu, Verify }
