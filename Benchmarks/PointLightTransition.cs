using System.Numerics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Same eye, lights and ground. Stream a fine replacement and then the original mixed cut.
internal sealed class PointLightTransition(string directory)
{
    private sealed record Image(byte[] Albedo, byte[] Direct, float[] Depth, HashSet<VolumeBrick> Visible);
    private Image? mixed;
    private object? comparison;
    private int stop;
    internal bool Tick(bool settled, SectionStreamer sections, VolumeLodStreamer lod, VulkanRenderer g,
        Matrix4x4 view, PointLights lights, PointLightFrame frame, GalleryLights gallery)
    {
        if (!settled) { g.Draw(view, out _, lod.DrawList); return false; }
        if (!lod.ActiveSeamsMatch()) throw new InvalidDataException("Invalid published seam.");
        var visible = lod.DrawList.Volumes!.Select(m => m.Brick).ToHashSet();
        frame.Enabled = true;
        g.AoStrength = 0;
        lights.Clear();
        frame.Ambient = 1;
        g.ProbeColor = true;
        g.ProbeNextFrameDepth();
        if (!g.Draw(view, out _, lod.DrawList)) throw new InvalidDataException("Lost LOD probe.");
        var albedo = g.ReadFrameColor();
        var depth = g.ReadFrameDepth();
        lights.Add(new(gallery.Position(-2, 10, -4), Vector3.UnitX, 40, 35));
        frame.Ambient = 0;
        g.ProbeColor = true;
        if (!g.Draw(view, out _, lod.DrawList)) throw new InvalidDataException("Lost lit LOD probe.");
        var image = new Image(albedo, g.ReadFrameColor(), depth, visible);
        if (stop == 0) mixed = image;
        if (stop == 1) comparison = Compare(mixed!, image, view, (int)g.RenderWidth, (int)g.RenderHeight);
        if (stop == 2)
        {
            if (!mixed!.Direct.AsSpan().SequenceEqual(image.Direct) || !mixed.Depth.AsSpan().SequenceEqual(depth))
                throw new InvalidDataException("Returning to mixed LOD changed the light field.");
            File.WriteAllText(Path.Combine(directory, "transition.json"), JsonSerializer.Serialize(comparison));
            return true;
        }
        sections.SetRadii(++stop == 1 ? 3 : 0, 2);
        return false;
    }

    private static object Compare(Image before, Image after, Matrix4x4 view, int width, int height)
    {
        Matrix4x4.Invert(view, out var inv);
        var differences = new List<float>();
        static float Linear(byte value) => value <= 10 ? value / 3294.6f : MathF.Pow((value / 255f + .055f) / 1.055f, 2.4f);
        for (int y = 1; y < height; y += 3)
            for (int x = 1; x < width; x += 3)
            {
                int i = y * width + x;
                if (Math.Abs(before.Depth[i] - after.Depth[i]) > 5e-7f) continue;
                var w = Vector4.Transform(new Vector4(2 * (x + .5f) / width - 1, 2 * (y + .5f) / height - 1, after.Depth[i], 1), inv);
                var p = new Vector3(w.X, w.Y, w.Z) / w.W;
                if (MathF.Abs(p.Y - 4) > .003f || Math.Abs(p.X) > 20 || p.Z is < -15 or > 20) continue;
                var s = SectionCoord.FromCell(new((int)MathF.Floor(p.X), 3, (int)MathF.Floor(p.Z)));
                if (!before.Visible.Contains(VolumeBrick.At(s, 1)) || !after.Visible.Contains(VolumeBrick.At(s, 0))) continue;
                float a = Linear(before.Albedo[4 * i]), b = Linear(after.Albedo[4 * i]);
                if (Math.Min(a, b) < .02f) continue;
                differences.Add(Math.Abs(Linear(before.Direct[4 * i]) / a - Linear(after.Direct[4 * i]) / b));
            }
        differences.Sort();
        if (differences.Count < 100 || differences[(int)(.99 * differences.Count)] > .02f)
            throw new InvalidDataException($"Different light field on refined floor ({differences.Count} matched).");
        return new
        {
            MatchedChangedLevel = differences.Count,
            P99AbsoluteFactor = differences[(int)(.99 * differences.Count)],
            MaxAbsoluteFactor = differences[^1],
            ExactReturn = true
        };
    }
}
