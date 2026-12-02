using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class AoStudy
{
    private static readonly (Vector3 Eye, Vector3 Target)[] Views =
    [
        (new(-28, 27, 30), new(0, 7, -2)),
        (new(19, 8, 7), new(20, 8, -16)),
        (new(6, 9, 21), new(-4, 9, 2)),
        (new(-97, 84, 138), new(0, 7, -4)),
        (new(-9, 22, 8), new(-16, 16, 0))
    ];
    private const int Warmup = 48, Frames = 240, Edits = 8;

    private sealed record MeshBatch(long Revision, Vertex[][] Meshes)
    {
        internal static MeshBatch Build(AoScene snapshot, VolumeBrick[] bricks, AoMode mode) =>
            new(snapshot.Revision, bricks.Select(brick => AoMesher.Build(snapshot, brick, mode)).ToArray());

        internal bool CanPublish(AoScene scene) => Revision == scene.Revision && Revision == scene.World.EditRevision;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) * .5;
    }

    internal static int Run(string[] args)
    {
        bool fade = !args.Contains("--unfaded");
        bool sourceAo = args.Contains("--source-ao");
        var rendererMode = args.Contains("--direct") ? TerrainRenderMode.Legacy : TerrainRenderMode.Gpu;
        args = args.Where(arg => arg is not ("--unfaded" or "--source-ao" or "--direct")).ToArray();
        VulkanRenderer.StudyAoFade = fade;
        if (args is not [var variant, var value, "mixed" or "fine", var directory] ||
            !Enum.TryParse<AoMode>(variant, true, out var mode) || !Enum.IsDefined(mode) ||
            !float.TryParse(value, CultureInfo.InvariantCulture, out var strength) || !float.IsFinite(strength) ||
            strength is < 0 or > 1)
        {
            Console.Error.WriteLine("--ao-study off|corners|exact|unit <strength 0..1> mixed|fine <output-directory> [--unfaded] [--source-ao] [--direct]");
            return 2;
        }
        if (strength == 0) mode = AoMode.Off;
        VulkanRenderer.StudyAoStrength = mode == AoMode.Off ? null : strength;
        Directory.CreateDirectory(directory);
        var scene = new AoScene(args[2] == "mixed", sourceAo && mode != AoMode.Off);
        Vertex[][] meshes = [];
        var meshMs = new List<double>();
        var allocated = new List<double>();
        for (int pass = 0; pass < 10; pass++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            meshes = scene.Bricks.Select(b => AoMesher.Build(scene, b, mode)).ToArray();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long delta = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (pass >= 3)
            {
                meshMs.Add(elapsed);
                allocated.Add(delta);
            }
        }
        var quality = AoAudit.Measure(scene, mode, meshes);
        var affected = scene.Affected(mode != AoMode.Off);
        AoAudit.Check(affected.Length == (mode == AoMode.Off ? 4 : 8), "Wrong edit footprint");
        var old = scene;
        var diagonal = VolumeBrick.At(SectionCoord.FromCell(AoScene.EditCell + new Cell(-1, -1, -1)), 0);
        using var releaseWorker = new ManualResetEventSlim();
        var stale = Task.Run(() =>
        {
            releaseWorker.Wait();
            return MeshBatch.Build(old, [diagonal], mode);
        });
        var added = scene.Edit(true);
        releaseWorker.Set();
        var lateResult = stale.GetAwaiter().GetResult();
        AoAudit.Check(!lateResult.CanPublish(added), "Stale AO batch accepted");
        AoAudit.Check(AoAudit.Same(lateResult.Meshes[0], meshes[Array.IndexOf(scene.Bricks, diagonal)]),
            "An old worker saw the new voxel");
        foreach (var brick in scene.Bricks)
        {
            bool changed = !AoAudit.Same(meshes[Array.IndexOf(scene.Bricks, brick)], AoMesher.Build(added, brick, mode));
            AoAudit.Check(!changed || affected.Contains(brick), "An edit escaped its dependency group");
            if (brick == diagonal && mode is AoMode.Exact or AoMode.Unit) AoAudit.Check(changed, "Missing AO-only diagonal edit");
        }
        scene = added.Edit(false);
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.VSync = false;
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        options.Size = new Vector2D<int>(960, 540);
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        int frame = 0, capture = 0, edit = 0;
        long version = 1, began = 0;
        var gpu = new List<double>();
        var cpu = new List<double>();
        var editMs = new List<double>();
        var active = new Dictionary<VolumeBrick, VolumeMesh>();
        var staged = new Dictionary<VolumeBrick, VolumeMesh?>();
        LodDrawList draw = new([], []) { Volumes = [] };
        Task<MeshBatch>? worker = null;
        MeshBatch? stagedBatch = null;
        byte[]? initialEditImage = null, placedImage = null;
        var deadline = Stopwatch.StartNew();
        Matrix4x4 Matrix(int i)
        {
            var (eye, target) = Views[i];
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, renderer!.AspectRatio, .1f, 400);
            projection.M22 = -projection.M22;
            return Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * projection;
        }
        window.Load += () =>
        {
            renderer = new(window, DemoMaterials.Registry, 32, TerrainDemo.CreateCrosshair(), measure: true, terrainMode: rendererMode,
                enableDepthProbe: true, enableColorProbe: true, defaultTextures: true);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            for (int i = 0; i < meshes.Length; i++)
                if (meshes[i].Length > 0)
                {
                    var id = new VolumeMesh(scene.Bricks[i], version++);
                    renderer.SetVolumeMesh(id, meshes[i]);
                    active.Add(id.Brick, id);
                }
            draw = draw with { Volumes = active.Values.ToArray() };
        };
        window.Render += frameInterval =>
        {
            if (deadline.Elapsed.TotalSeconds > 100) throw new TimeoutException("AO study failed to present its edit.");
            var g = renderer!;
            if (frame < Warmup + Frames)
            {
                if (!g.Draw(Matrix(frame % (Views.Length - 1)), out var timing, draw)) return;
                if (frame >= Warmup)
                {
                    gpu.Add(timing.PreviousGpuMs ?? throw new InvalidDataException("Missing timestamps"));
                    cpu.Add(timing.RecordAndSubmitMs);
                }
                frame++;
                return;
            }
            if (capture < Views.Length)
            {
                g.ProbeColor = true;
                g.ProbeNextFrameDepth();
                if (!g.Draw(Matrix(capture), out _, draw)) return;
                TextureDrawStudy.WritePreview(Path.Combine(directory, $"view-{capture}.ppm"), g);
                var depths = g.ReadFrameDepth();
                int center = (int)(g.RenderHeight / 2 * g.RenderWidth + g.RenderWidth / 2);
                AoAudit.Check(Math.Abs(depths[center] - .0001f) < 1e-7f && Math.Abs(depths[center + 8] - .0002f) < 1e-7f, "Reticle fill or outline depth changed");
                AoAudit.Check(depths.Count(d => d < 1) > (capture == 3 ? 1000 : depths.Length / 10), $"Empty AO view {capture}");
                using (var output = File.Create(Path.Combine(directory, $"depth-{capture}.f32")))
                    output.Write(MemoryMarshal.AsBytes(depths.AsSpan()));
                if (capture == Views.Length - 1) initialEditImage = g.ReadFrameColor();
                capture++;
                return;
            }
            if (began == 0)
            {
                began = Stopwatch.GetTimestamp();
                scene = scene.Edit(edit % 2 == 0);
                var snapshot = scene;
                worker = Task.Run(() => MeshBatch.Build(snapshot, affected, mode));
            }
            if (worker!.IsCompleted && staged.Count == 0)
            {
                stagedBatch = worker.GetAwaiter().GetResult();
                AoAudit.Check(stagedBatch.CanPublish(scene), "Stale edit result");
                var built = stagedBatch.Meshes;
                for (int i = 0; i < affected.Length; i++)
                {
                    var id = new VolumeMesh(affected[i], version++);
                    if (built[i].Length != 0) g.SetVolumeMesh(id, built[i]);
                    staged.Add(id.Brick, built[i].Length == 0 ? null : id);
                }
            }
            bool swap = staged.Count != 0 && staged.Values.All(id => id == null || g.HasVolumeMesh(id.Value));
            var nextDraw = draw;
            if (swap)
            {
                AoAudit.Check(stagedBatch!.CanPublish(scene), "Invalidated publication");
                nextDraw = draw with
                {
                    Volumes = active.Where(pair => !staged.ContainsKey(pair.Key)).Select(pair => pair.Value)
                    .Concat(staged.Values.OfType<VolumeMesh>()).ToArray()
                };
                g.ProbeColor = true;
            }
            if (!g.Draw(Matrix(Views.Length - 1), out _, nextDraw) || !swap) return;
            editMs.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            draw = nextDraw;
            foreach (var (brick, id) in staged)
            {
                if (active.Remove(brick, out var previous)) g.SetVolumeMesh(previous, []);
                if (id.HasValue) active.Add(brick, id.Value);
            }
            var pixels = g.ReadFrameColor();
            if (edit % 2 == 0)
            {
                AoAudit.Check(!pixels.AsSpan().SequenceEqual(initialEditImage), "Edit not visible in submitted frame");
                placedImage ??= pixels;
            }
            AoAudit.Check(pixels.AsSpan().SequenceEqual(edit % 2 == 0 ? placedImage : initialEditImage), "Edit/undo image mismatch");
            staged.Clear();
            stagedBatch = null;
            began = 0;
            if (++edit == Edits) window.Close();
        };
        try
        {
            VulkanWindow.Run(window);
            if (edit != Edits) throw new InvalidOperationException("Incomplete edit study");
            long bytes = meshes.Sum(m => 16L * m.Length);
            var result = new
            {
                Mode = mode.ToString(),
                Strength = VulkanRenderer.StudyAoStrength ?? 0,
                Cut = args[2],
                Fade = fade,
                SourceMaskBytes = scene.Source?.PayloadBytes ?? 0,
                SourceMaskBuildMs = scene.Source?.BuildMs ?? 0,
                renderer!.DeviceName,
                renderer.DriverInfo,
                renderer.RenderWidth,
                renderer.RenderHeight,
                renderer.TextureMetrics,
                Triangles = bytes / 48,
                VertexBytes = bytes,
                MeshMs = Median(meshMs),
                AllocatedBytes = Median(allocated),
                TemporaryBytes = Median(allocated) - bytes,
                RetainedHaloPerWorker = mode == AoMode.Off ? 0 : 34 * 34 * 34,
                GpuMs = gpu.Average(),
                RunGpuP95Ms = gpu.Order().ElementAt(227),
                CpuRecordSubmitMs = cpu.Average(),
                EditMs = editMs,
                NextEditMedianMs = Median(editMs.Skip(1)),
                EditedBricks = affected.Length,
                Quality = quality
            };
            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(directory, "result.json"), json);
            Console.WriteLine(json);
            return 0;
        }
        finally { renderer?.Dispose(); }
    }
}
