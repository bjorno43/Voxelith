using System.Numerics;

namespace Voxelith.Benchmarks;

// Capture inputs before light selection. Old screen coordinates refer to the same depth-tested receiver.
internal sealed class ClusterReceivers(string directory)
{
    private Matrix4x4 previous;
    private float[]? previousDepth;

    internal static string Name(int step) => $"receivers-{step:D3}.bin";
    internal BinaryWriter Open(int step) => new(File.Create(Path.Combine(directory, Name(step))));
    internal void Advance(Matrix4x4 view, float[] depths) => (previous, previousDepth) = (view, depths);

    internal void Write(BinaryWriter file, int pixel, Vector3 p, Vector3 n, Vector3 albedo, int width, int height, Matrix4x4 view)
    {
        float oldX = -1, oldY = -1, oldZ = -1;
        if (previousDepth != null)
        {
            var h = Vector4.Transform(new Vector4(p, 1), previous);
            float x = (.5f + .5f * h.X / h.W) * width, y = (.5f + .5f * h.Y / h.W) * height;
            if (h.W > 0 && x >= 0 && y >= 0 && x < width && y < height &&
                Math.Abs(previousDepth[(int)y * width + (int)x] - h.Z / h.W) < .04f / (h.W * h.W) + .00001f)
                (oldX, oldY, oldZ) = (x, y, h.W);
        }
        file.Write(pixel);
        file.Write(Vector4.Transform(new Vector4(p, 1), view).W);
        file.Write(oldX); file.Write(oldY); file.Write(oldZ);
        file.Write(p.X); file.Write(p.Y); file.Write(p.Z);
        file.Write(n.X); file.Write(n.Y); file.Write(n.Z);
        file.Write(albedo.X); file.Write(albedo.Y); file.Write(albedo.Z);
    }
}
