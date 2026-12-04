using System.Numerics;
using Voxelith.World;
using Voxelith.Graphics;

namespace Voxelith.Benchmarks;

// Offline oracle on actual visible raster samples, kept out of the timing runs.
internal sealed class OpenLightQuality
{
    private sealed class Choice(PointLights lights, int budget, bool stable, int count)
    {
        internal readonly PointLightFrame Frame = new(lights) { Limit = budget, Stabilize = stable };
        internal bool[] Current = new bool[count], Previous = new bool[count];
        internal readonly List<object> Poses = [];
    }
    private readonly PointLights registry;
    private readonly string directory;
    private readonly PointLight[] sources;
    private readonly Choice[] choices;
    internal ClusterReceivers? ReceiverCapture { get; init; }
    internal TileLightQuality? TileAudit { get; init; }
    internal OpenLightQuality(PointLights lights, PointLight[] sources, string directory)
    {
        this.sources = sources;
        this.directory = directory;
        registry = lights;
        choices = (from k in new[] { 8, 32, 64 } from stable in new[] { false, true }
                   select new Choice(lights, k, stable, sources.Length)).ToArray();
    }
    internal object Results => choices.Select(c => new { Budget = c.Frame.Limit, Stable = c.Frame.Stabilize, c.Poses });

    private static float Linear(byte v) => v <= 10 ? v / 3294.6f : MathF.Pow((v / 255f + .055f) / 1.055f, 2.4f);
    private static float Code(float v) => 255 * (v <= .0031308f ? 12.92f * v : 1.055f * MathF.Pow(Math.Min(1, v), 1 / 2.4f) - .055f);
    internal static float Luma(Vector3 v) => Vector3.Dot(v, new(.2126f, .7152f, .0722f));
    internal static Vector3 Display(Vector3 v) => new(Code(v.X), Code(v.Y), Code(v.Z));

    // Offline multi-pass check. Each source appears in one group. Sum direct light in linear space
    // and add the ambient image once. Nonnegative saturated channels remain saturated in the sum.
    private byte[] CaptureAll(VulkanRenderer g, PointLightFrame frame, Matrix4x4 view, LodDrawList draw)
    {
        byte[] Capture()
        {
            g.ProbeColor = true;
            if (!g.Draw(view, out _, draw)) throw new InvalidDataException("Lost all-light capture.");
            return g.ReadFrameColor();
        }
        void Save(string name, byte[] pixels) => TextureDrawStudy.WritePreview(Path.Combine(directory, name + ".ppm"),
            pixels, (int)g.RenderWidth, (int)g.RenderHeight);
        int limit = frame.Limit;
        float ambient = frame.Ambient;
        try
        {
            foreach (int k in new[] { 8, 32, 64 })
            {
                frame.Limit = k;
                Save($"budget-{k}", Capture());
            }
            for (int i = 0; i < sources.Length; i++) registry.Update(i + 1, sources[i] with { Intensity = 0 });
            var environment = Capture();
            frame.Ambient = 0;
            var black = Capture();
            var linear = new float[black.Length];
            for (int i = 0; i < linear.Length; i++) linear[i] = Linear(environment[i]);
            for (int start = 0; start < sources.Length; start += 64)
            {
                int end = Math.Min(start + 64, sources.Length);
                for (int i = start; i < end; i++) registry.Update(i + 1, sources[i]);
                var batch = Capture();
                for (int i = 0; i < linear.Length; i++) linear[i] += Math.Max(0, Linear(batch[i]) - Linear(black[i]));
                for (int i = start; i < end; i++) registry.Update(i + 1, sources[i] with { Intensity = 0 });
            }
            for (int i = 0; i < linear.Length; i++) environment[i] = (byte)MathF.Round(Code(linear[i]));
            Save("all", environment);
            return environment;
        }
        finally
        {
            for (int i = 0; i < sources.Length; i++) registry.Update(i + 1, sources[i]);
            frame.Limit = limit;
            frame.Ambient = ambient;
        }
    }

    internal void Measure(int step, VulkanRenderer g, PointLightFrame actual, Vector3 eye, Vector3 direction,
        Matrix4x4 projection, Matrix4x4 view, LodDrawList draw)
    {
        // Original unoccluded ambient image carries the actual textured/tinted albedo times the face factor.
        actual.UseTiles = false;
        actual.Enabled = false;
        g.ProbeColor = true;
        g.ProbeNextFrameDepth();
        if (!g.Draw(view, out _, draw)) throw new InvalidDataException("Quality capture failed.");
        var pixels = g.ReadFrameColor();
        var depths = g.ReadFrameDepth();
        actual.Enabled = true;
        g.ProbeColor = true;
        if (!g.Draw(view, out _, draw)) throw new InvalidDataException("Lighting capture failed.");
        var lit = g.ReadFrameColor();
        var allImage = step == 70 && ReceiverCapture == null ? CaptureAll(g, actual, view, draw) : null;
        TileAudit?.Capture(step, g, actual, view, draw, depths, directory);
        var allError = new List<float>();
        int width = (int)g.RenderWidth, height = (int)g.RenderHeight;
        Matrix4x4.Invert(view, out var inv);
        Vector3 Position(int x, int y)
        {
            var h = Vector4.Transform(new Vector4(2 * (x + .5f) / width - 1, 2 * (y + .5f) / height - 1,
                depths[x + width * y], 1), inv);
            return new Vector3(h.X, h.Y, h.Z) / h.W;
        }

        using var receiverFile = ReceiverCapture?.Open(step);
        Span<GpuPointLight> records = stackalloc GpuPointLight[64];
        foreach (var choice in choices)
        {
            (choice.Current, choice.Previous) = (choice.Previous, choice.Current);
            Array.Clear(choice.Current);
            choice.Frame.SetCamera(eye, direction, projection);
            int n = choice.Frame.Select(records);
            for (int j = 0; j < n; j++) choice.Current[choice.Frame.SelectedId(j) - 1] = true;
        }
        var visible = new bool[sources.Length];
        var nonzero = new bool[sources.Length];
        double reference = 0;
        var kept = new double[choices.Length];
        var jumps = choices.Select(_ => new List<float>()).ToArray();
        var loss = choices.Select(_ => new List<float>()).ToArray();
        var matchedJumps = choices.Select(_ => new List<float>()).ToArray();
        var gpuError = new List<float>();
        Span<Vector3> sums = stackalloc Vector3[choices.Length];
        Span<Vector3> old = stackalloc Vector3[choices.Length];
        for (int y = 3; y < height - 1; y += 6)
        for (int x = 3; x < width - 1; x += 6)
        {
            int i = x + width * y;
            if (depths[i] is <= .01f or >= 1) continue;
            var p = Position(x, y);
            if (Vector3.DistanceSquared(eye, p) > 180 * 180) continue;
            var n = Vector3.Normalize(Vector3.Cross(Position(x + 1, y) - p, Position(x, y + 1) - p));
            if (Vector3.Dot(n, eye - p) < 0) n = -n;
            var a = Vector3.Abs(n);
            if (!(Math.Max(a.X, Math.Max(a.Y, a.Z)) > .9999f)) continue;
            n = a.X > .99f ? MathF.Sign(n.X) * Vector3.UnitX : a.Y > .99f ? MathF.Sign(n.Y) * Vector3.UnitY : MathF.Sign(n.Z) * Vector3.UnitZ;
            float face = n.X > 0 ? .76f : n.X < 0 ? .65f : n.Y > 0 ? 1 : n.Y < 0 ? .53f : n.Z > 0 ? .86f : .70f;
            int k = i * 4;
            var ambient = new Vector3(Linear(pixels[k]), Linear(pixels[k + 1]), Linear(pixels[k + 2]));
            var albedo = ambient / face;
            if (receiverFile != null)
            {
                ReceiverCapture!.Write(receiverFile, i, p, n, albedo, width, height, view);
                continue;
            }
            TileAudit?.Begin(x, y, p);
            var all = Vector3.Zero;
            sums.Clear(); old.Clear();
            for (int s = 0; s < sources.Length; s++)
            {
                var light = sources[s];
                var delta = new Vector3((float)light.Position.X, (float)light.Position.Y, (float)light.Position.Z) - p;
                float d2 = delta.LengthSquared(), cosine = Vector3.Dot(n, delta);
                if (d2 >= light.Range * light.Range || cosine <= 0) continue;
                float w = 1 - d2 / (light.Range * light.Range);
                var value = albedo * light.Color * (light.Intensity * cosine * w * w / ((1 + d2) * MathF.Sqrt(Math.Max(d2, 1e-8f))));
                if (Luma(value) > 0) nonzero[s] = true;
                if (Luma(value) >= .002f) visible[s] = true;
                TileAudit?.Add(s, value);
                all += value;
                for (int c = 0; c < choices.Length; c++)
                {
                    if (choices[c].Current[s]) sums[c] += value;
                    if (choices[c].Previous[s]) old[c] += value;
                }
            }
            TileAudit?.End(k, all, actual.Ambient * ambient);
            reference += Luma(all);
            if (allImage != null)
            {
                var error = Vector3.Abs(Display(actual.Ambient * ambient + all) - new Vector3(allImage[k], allImage[k + 1], allImage[k + 2]));
                allError.Add(Math.Max(error.X, Math.Max(error.Y, error.Z)));
            }
            for (int c = 0; c < choices.Length; c++)
            {
                kept[c] += Luma(sums[c]);
                var shown = Display(actual.Ambient * ambient + sums[c]);
                if (TileAudit != null)
                    loss[c].Add(Math.Abs(Luma(Display(actual.Ambient * ambient + all) - shown)));
                if (step > 0)
                {
                    float change = MathF.Abs(Luma(shown - Display(actual.Ambient * ambient + old[c])));
                    jumps[c].Add(change);
                    if (TileAudit?.MatchedPrevious == true) matchedJumps[c].Add(change);
                }
                if (choices[c].Frame.Limit == actual.Limit && choices[c].Frame.Stabilize == actual.Stabilize)
                {
                    var error = Vector3.Abs(shown - new Vector3(lit[k], lit[k + 1], lit[k + 2]));
                    gpuError.Add(Math.Max(error.X, Math.Max(error.Y, error.Z)));
                }
            }
        }
        if (ReceiverCapture != null)
        {
            ReceiverCapture.Advance(view, depths);
            return;
        }
        TileAudit?.Finish(step, reference);
        allError.Sort();
        float? allP95 = allError.Count == 0 ? null : allError[(int)(.95 * allError.Count)];
        if (allP95 > 4) throw new InvalidDataException($"All-light reference mismatch: {allP95}.");
        gpuError.Sort();
        if (gpuError.Count < 400 || gpuError[(int)(.95 * gpuError.Count)] > 3 || reference <= 0)
            throw new InvalidDataException($"Lighting oracle disagrees at pose {step}: samples {gpuError.Count}, p95 {gpuError.ElementAtOrDefault((int)(.95 * gpuError.Count))}, reference {reference}.");
        for (int c = 0; c < choices.Length; c++)
        {
            var choice = choices[c];
            var current = choice.Current; var prev = choice.Previous;
            var jump = jumps[c]; jump.Sort();
            var errors = loss[c];
            errors.Sort();
            object? tileComparison = TileAudit == null ? null : new { MeanError = errors.Average(),
                P95Error = errors[(int)(.95 * errors.Count)], MaxError = errors[^1], Matched = matchedJumps[c].Count,
                JumpAbove2 = matchedJumps[c].Count(x => x > 2), JumpAbove10 = matchedJumps[c].Count(x => x > 10) };
            choice.Poses.Add(new
            {
                step, tileComparison, choice.Frame.Relevant, Selected = current.Count(v => v),
                Contributing = Enumerable.Range(0, current.Length).Count(i => current[i] && visible[i]),
                NonzeroContributing = Enumerable.Range(0, current.Length).Count(i => current[i] && nonzero[i]),
                VisibleAll = visible.Count(v => v),
                Added = step == 0 ? 0 : Enumerable.Range(0, current.Length).Count(i => current[i] && !prev[i]),
                Removed = step == 0 ? 0 : Enumerable.Range(0, current.Length).Count(i => !current[i] && prev[i]),
                Reference = reference, Kept = kept[c], Samples = gpuError.Count,
                JumpAbove2 = jump.Count(v => v > 2), JumpAbove10 = jump.Count(v => v > 10),
                JumpMax = jump.LastOrDefault(), JumpP99 = jump.Count == 0 ? 0 : jump[(int)(jump.Count * .99)],
                AllGpuErrorP95 = allP95, GpuErrorP95 = gpuError[(int)(.95 * gpuError.Count)]
            });
        }
    }
}
