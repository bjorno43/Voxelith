using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class PointLightStudy(string output, string mode, bool large, bool reverse)
{
    internal const int Warmup = 48, Frames = 192;
    private readonly record struct Case(int Registered, int InView, int Limit);
    private static readonly Case[] Cases = [new(0,0,32), new(1,1,32), new(8,8,32), new(32,8,32), new(32,32,32),
        new(128,8,32), new(128,128,32), new(512,0,32), new(512,8,32), new(512,512,8), new(512,512,32), new(512,512,64)];
    private readonly record struct Geometry(long Jobs, long Generated, long Published, long Commits, long EditRevision,
        long VertexBytes);
    private Geometry baseline;
    private LodDrawList publishedDraw;
    private readonly List<object> rows = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly double[] gpu = new double[Frames], cpu = new double[Frames], intervals = new double[Frames],
        selection = new double[Frames];
    private object? checks;
    private long previous;
    private int index, step, movingId, positionUpdates;
    private PointLight moving;
    internal bool Started { get; private set; }
    internal bool Complete { get; private set; }
    internal bool Expired => clock.Elapsed.TotalSeconds > 180;

    internal bool Draw(VulkanRenderer g, Matrix4x4 view, PointLights lights, PointLightFrame frame, GalleryLights gallery,
        VolumeLodStreamer lod, Terrain terrain, bool settled)
    {
        if (!settled) throw new InvalidDataException("A light update restarted streaming.");
        var state = new Geometry(lod.MeshJobs, lod.Generated, lod.Published, lod.Commits, terrain.EditRevision, lod.ActiveMeshBytes);
        if (!Started)
        {
            Directory.CreateDirectory(output);
            baseline = state;
            publishedDraw = lod.DrawList;
            Started = true;
            if (!lod.ActiveSeamsMatch() || !lod.DrawList.Volumes!.Any(m => m.Brick.Level == 0) ||
                !lod.DrawList.Volumes!.Any(m => m.Brick.Level == 1))
                throw new InvalidDataException("Gallery needs published L0 and L1 meshes.");
            checks = PointLightChecks.Images(output, mode, large, g, view, lights, frame, gallery, lod.DrawList);
        }
        if (state != baseline || !ReferenceEquals(lod.DrawList.Volumes, publishedDraw.Volumes))
            throw new InvalidDataException("Lights changed terrain work or publication.");
        var test = Cases[reverse ? Cases.Length - 1 - index : index];
        if (step == 0)
        {
            lights.Clear();
            frame.Ambient = .055f;
            frame.Limit = test.Limit;
            frame.Enabled = mode != "reference";
            for (int i = 0; i < test.Registered; i++)
            {
                double x = (i % 9) - 4, z = i < test.InView ? -4 - i % 11 : 600 + i;
                var light = new PointLight(gallery.Position(x, 6 + i % 4, z),
                    new(.4f + .1f * (i % 5), .33f, .8f), 5, 25);
                int id = lights.Add(light);
                if (i == 0) { moving = light; movingId = id; }
            }
        }
        long begin = Stopwatch.GetTimestamp();
        if (test.Registered != 0)
        {
            var p = moving.Position;
            p.X += .75 * Math.Sin(step * .12);
            positionUpdates++;
            lights.Update(movingId, moving with { Position = p });
        }
        double updateMs = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        if (!g.Draw(view, out var timing, lod.DrawList)) return false;
        if (timing.UploadedMeshes != 0 || g.SelectedLights != Math.Min(test.InView, test.Limit) ||
            frame.Relevant != test.InView || g.RenderWidth != 1920 || g.RenderHeight != 1080)
            throw new InvalidDataException("Unexpected upload, light count or framebuffer.");
        if (step >= Warmup)
        {
            int i = step - Warmup;
            gpu[i] = timing.PreviousGpuMs ?? throw new InvalidDataException("Missing GPU timestamp.");
            cpu[i] = updateMs + timing.UploadMs + timing.RecordAndSubmitMs;
            selection[i] = g.LightUploadMs;
            intervals[i] = Stopwatch.GetElapsedTime(previous, begin).TotalMilliseconds;
        }
        previous = begin;
        if (++step != Warmup + Frames) return false;
        Array.Sort(intervals); Array.Sort(gpu);
        double P(double[] samples, double q) => samples[(int)Math.Ceiling(q * Frames) - 1];
        rows.Add(new
        {
            test.Registered,
            frame.Relevant,
            g.SelectedLights,
            test.Limit,
            g.LightUploadBytes,
            GpuMean = gpu.Average(),
            GpuP95 = P(gpu, .95),
            CpuWorkMean = cpu.Average(),
            SelectUploadMean = selection.Average(),
            FrameP50 = P(intervals, .5),
            FrameP95 = P(intervals, .95),
            FrameP99 = P(intervals, .99),
            FrameMax = intervals[^1]
        });
        step = 0;
        if (++index < Cases.Length && mode is ("gpu" or "cpu") && !large) return false;
        File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            mode,
            large,
            reverse,
            positionUpdates,
            g.DeviceName,
            g.DriverInfo,
            g.RenderWidth,
            g.RenderHeight,
            g.TextureMetrics,
            g.AoRadius,
            Frames,
            Warmup,
            g.LightBufferBytes,
            g.EmissionBytes,
            g.VerifiedCandidates,
            g.VerifiedArenaCopies,
            Geometry = state,
            AdditionalMeshJobs = state.Jobs - baseline.Jobs,
            AdditionalPublications = state.Published - baseline.Published,
            Levels = lod.DrawList.Volumes!.GroupBy(m => m.Brick.Level).ToDictionary(a => a.Key, a => a.Count()),
            Checks = checks,
            Rows = rows
        }, new JsonSerializerOptions { WriteIndented = true }));
        Complete = true;
        return true;
    }
}
