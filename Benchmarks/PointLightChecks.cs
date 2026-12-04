using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.Input;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class PointLightChecks
{
    internal static int Contracts()
    {
        static void Check(bool ok) { if (!ok) throw new InvalidDataException("Point light contract mismatch."); }
        Check(Marshal.SizeOf<GpuPointLight>() == 32 && Marshal.SizeOf<Cell>() == 12 && Marshal.SizeOf<Vertex>() == 16);
        var registry = new PointLights();
        var frame = new PointLightFrame(registry) { Limit = 2 };
        var origin = new Cell(-33554432, 0, 33554432);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        frame.SetView(origin, Vector3.Zero, projection);
        var test = new PointLight(new(origin.X + .125, 0, origin.Z - 5.0), Vector3.One, 2, 2);
        int red = registry.Add(test with { Color = Vector3.UnitX });
        int green = registry.Add(test with { Color = Vector3.UnitY });
        int blue = registry.Add(test with { Color = Vector3.UnitZ });
        Span<GpuPointLight> result = stackalloc GpuPointLight[2];
        Check(frame.Select(result) == 2 && frame.Relevant == 3 && result[0].Radiance.X == 2 &&
            result[1].Radiance.Y == 2 && result[0].PositionAndInverseRangeSquared.X == .125f);
        registry.Update(blue, test with { Color = Vector3.UnitZ, Intensity = 4 });
        Check(frame.Select(result) == 2 && result[0].Radiance.Z == 4 && result[1].Radiance.X == 2);
        Check(registry.Remove(blue) && !registry.Remove(blue));
        registry.Update(green, test with { Position = new(origin.X, 0, origin.Z + 10.0) });
        Check(frame.Select(result) == 1 && frame.Relevant == 1);
        try { registry.Update(blue, test); throw new InvalidDataException("Removed handle was reused."); }
        catch (KeyNotFoundException) { }
        try { registry.Update(red, test with { Range = float.NaN }); throw new InvalidDataException("Nonfinite range."); }
        catch (ArgumentOutOfRangeException) { }
        Check(frame.Select(result) == 1 && result[0].Radiance.X == 2);
        registry.Clear();
        for (int i = 0; i < PointLights.Capacity; i++) registry.Add(test);
        try { registry.Add(test); throw new InvalidDataException("Exceeded registry capacity."); }
        catch (InvalidOperationException) { }
        WorldControlsAndRetention();
        Console.WriteLine("Point light contracts passed: fractional signed origins, deterministic cap, frustum, edits and handles.");
        return 0;
    }

    private static void WorldControlsAndRetention()
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidDataException("World lighting controls or selection history changed.");
        }

        var lights = new PointLights();
        var frame = new PointLightFrame(lights) { Limit = 1, Stabilize = true };
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        frame.SetCamera(Vector3.Zero, -Vector3.UnitZ, projection);
        var lamp = new PointLight(new(0, 0, -6), Vector3.One, 10, 4);
        int a = lights.Add(lamp), b = lights.Add(lamp);
        var buffer = new GpuPointLight[8];
        Check(frame.Select(buffer) == 1 && frame.SelectedId(0) == a);
        lights.Update(b, lamp with { Intensity = 11 });
        Check(frame.Select(buffer) == 1 && frame.SelectedId(0) == a);
        frame.ResetSelection();
        Check(frame.Select(buffer) == 1 && frame.SelectedId(0) == b);
        lights.Update(b, lamp with { Position = new(0, 0, 12) });
        Check(frame.Select(buffer) == 1 && frame.SelectedId(0) == a && frame.Relevant == 1);
        lights.Remove(a);
        Check(frame.Select(buffer) == 0);

        var eye = new Vector3(-3.25f, 1, 5);
        var demo = new WorldDemoLights(eye - 5 * Vector3.UnitZ, false, 8);
        var scene = demo.Frame;
        scene.SetCamera(eye, -Vector3.UnitZ, projection);
        bool Press(Key key) => demo.Handle(key, eye, -Vector3.UnitZ);
        Check(!scene.Enabled && Press(Key.L) && scene.Enabled && scene.Limit == 8);
        Check(scene.Select(buffer) == 1 && Press(Key.T) && scene.Select(buffer) == 2);
        Check(Press(Key.R) && scene.Select(buffer) == 2 && buffer.Take(2).Any(r => r.Radiance.Z == 55));
        Check(demo.Handle(Key.G, eye - Vector3.UnitZ, -Vector3.UnitZ) && scene.Select(buffer) == 2 &&
            buffer.Take(2).Any(r => r.PositionAndInverseRangeSquared.Z == -6));
        Check(Press(Key.F));
        demo.FollowCamera(eye);
        Check(scene.Select(buffer) == 3 && Press(Key.X) && Press(Key.F) && scene.Select(buffer) == 1);
    }

    internal static object Images(string output, string mode, bool large, VulkanRenderer g, Matrix4x4 view, PointLights lights,
        PointLightFrame frame, GalleryLights gallery, LodDrawList draw)
    {
        byte[] Capture(bool depth = false)
        {
            g.ProbeColor = true;
            if (depth) g.ProbeNextFrameDepth();
            if (!g.Draw(view, out _, draw)) throw new InvalidDataException("Lost probe frame.");
            return g.ReadFrameColor();
        }
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        frame.Enabled = false;
        var reference = Capture(true);
        var depths = g.ReadFrameDepth();
        string depthHash = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(depths.AsSpan())));
        string referenceHash = Hash(reference);
        int terrainPixels = depths.Count(d => d is > .01f and < 1);
        if (mode == "reference") return new { referenceHash, depthHash, terrainPixels };

        frame.Enabled = true;
        float strength = g.AoStrength;
        g.AoStrength = 0;
        frame.Ambient = 1;
        var ambient = Capture();
        frame.Ambient = 0;
        var dark = Capture();
        var red = new PointLight(gallery.Position(-2, 9, 2), Vector3.UnitX, 20, 10);
        var green = red with { Position = gallery.Position(1, 8, 3), Color = Vector3.UnitY };
        int id = lights.Add(red);
        var onlyRed = Capture();
        var shifted = red.Position; shifted.X += large ? .03125 : .25;
        lights.Update(id, red with { Position = shifted });
        var moved = Capture();
        if (!lights.Remove(id)) throw new InvalidDataException("Failed to remove light.");
        int other = lights.Add(green);
        var onlyGreen = Capture();
        id = lights.Add(red);
        var both = Capture(true);
        if (!depths.AsSpan().SequenceEqual(g.ReadFrameDepth())) throw new InvalidDataException("Lights changed depth.");
        g.AoStrength = strength;
        if (!Capture().AsSpan().SequenceEqual(both)) throw new InvalidDataException("AO attenuated direct light or emission.");
        lights.Remove(id); lights.Remove(other);
        frame.Ambient = 1;
        var ambientAo = Capture();
        int overlap = 0, movedPixels = 0, emissivePixels = 0, aoPixels = 0;
        for (int i = 0; i < depths.Length; i++)
        {
            int k = i * 4;
            if (both[k] != onlyRed[k] || both[k + 1] != onlyGreen[k + 1] || both[k + 2] != dark[k + 2])
                throw new InvalidDataException("Incorrect additive RGB.");
            if (depths[i] is <= .01f or >= 1) continue;
            if (dark[k] > 170 && dark[k + 1] > 50 && dark[k + 2] < 100) emissivePixels++;
            if (onlyRed[k] > dark[k] + 4 && onlyGreen[k + 1] > dark[k + 1] + 4) overlap++;
            if (Math.Abs(onlyRed[k] - moved[k]) >= (large ? 1 : 2)) movedPixels++;
            if (ambient[k] - ambientAo[k] >= 2) aoPixels++;
        }
        if (overlap < 100 || movedPixels < 100 || emissivePixels < 50 || strength > 0 && aoPixels < 100)
            throw new InvalidDataException($"Missing light evidence: {overlap} overlap, {movedPixels} moved, {emissivePixels} emission, {aoPixels} AO.");
        object? oracle = null;
        if (!large)
        {
            frame.Ambient = 0;
            int probe = lights.Add(red with { Position = gallery.Position(-2, 2, 2) });
            var belowFloor = Capture();
            lights.Update(probe, red with { Position = gallery.Position(14, 14, -8), Range = 30, Intensity = 45 });
            var behindSlab = Capture();
            lights.Remove(probe);
            oracle = Floor(ambient, onlyRed, belowFloor, behindSlab, depths, view, (int)g.RenderWidth, (int)g.RenderHeight);
        }
        frame.Ambient = .055f;
        gallery.Start();
        var demo = Capture();
        if (mode == "gpu" && !large)
        {
            TextureDrawStudy.WritePreview(Path.Combine(output, "gallery.ppm"), g);
            frame.Enabled = false;
            Capture();
            TextureDrawStudy.WritePreview(Path.Combine(output, "reference.ppm"), g);
        }
        frame.Enabled = true;
        gallery.Follow = true;
        gallery.Update(new(.5f, 9, 14));
        if (demo.AsSpan().SequenceEqual(Capture())) throw new InvalidDataException("Camera lamp had no effect.");
        gallery.Follow = false;
        gallery.Update(new(.5f, 9, 14));
        gallery.ToggleColors();
        if (demo.AsSpan().SequenceEqual(Capture())) throw new InvalidDataException("Removing colored lamps had no effect.");
        gallery.ToggleColors();
        if (!demo.AsSpan().SequenceEqual(Capture())) throw new InvalidDataException("Restoring colored lamps changed the image.");
        gallery.MoveTorch(new(-1, 7, 0));
        if (demo.AsSpan().SequenceEqual(Capture())) throw new InvalidDataException("Moving the torch had no effect.");
        frame.Enabled = false;
        if (!reference.AsSpan().SequenceEqual(Capture())) throw new InvalidDataException("Switching off changed reference pixels.");
        lights.Clear();
        return new
        {
            referenceHash,
            depthHash,
            terrainPixels,
            GalleryHash = Hash(demo),
            DirectHash = Hash(both),
            overlap,
            movedPixels,
            emissivePixels,
            aoPixels,
            oracle
        };
    }

    // Reconstruct independent world positions from the depth attachment on the stone floor at Y=4.
    private static object Floor(byte[] ambient, byte[] red, byte[] below, byte[] behindSlab, float[] depths, Matrix4x4 view, int width, int height)
    {
        Matrix4x4.Invert(view, out var inv);
        int inside = 0, outside = 0, maxError = 0, throughSlab = 0;
        static float Linear(float s) => s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f);
        static float Srgb(float s) => s <= .0031308f ? 12.92f * s : 1.055f * MathF.Pow(s, 1 / 2.4f) - .055f;
        for (int y = 1; y < height; y += 5)
            for (int x = 1; x < width; x += 5)
            {
                int i = y * width + x;
                var w = Vector4.Transform(new Vector4(2 * (x + .5f) / width - 1, 2 * (y + .5f) / height - 1, depths[i], 1), inv);
                var p = new Vector3(w.X, w.Y, w.Z) / w.W;
                if (MathF.Abs(p.Y - 4) > .003f || Math.Abs(p.X) > 18 || p.Z is < -14 or > 13) continue;
                if (p.X is > 12 and < 16 && p.Z is > -14 and < -5 && behindSlab[4 * i] > 4)
                    throughSlab++;
                if (p.Z < -6) continue;
                if (below[4 * i] > 1) throw new InvalidDataException("A light behind the floor lit its upward face.");
                float d2 = Vector3.DistanceSquared(p, new(-2, 9, 2));
                float window = Math.Max(0, 1 - d2 / 100);
                float factor = 20 * (9 - p.Y) / MathF.Sqrt(d2) * window * window / (1 + d2);
                int expected = (int)MathF.Round(255 * Srgb(Linear(ambient[4 * i] / 255f) * factor));
                int error = Math.Abs(expected - red[4 * i]);
                maxError = Math.Max(maxError, error);
                if (d2 >= 100) outside++; else inside++;
            }
        if (inside < 100 || outside < 100 || maxError > 3 || throughSlab < 10)
            throw new InvalidDataException($"Floor lighting oracle: {inside} inside, {outside} outside, max sRGB error {maxError}, {throughSlab} samples through the slab.");
        return new { inside, outside, maxError, throughSlab };
    }
}
