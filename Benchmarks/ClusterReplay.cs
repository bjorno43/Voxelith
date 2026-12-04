using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class ClusterReplay
{
    // Adjacent pose pairs include the outward flight, reversal and return.
    private static readonly int[] Steps = [0, 1, 23, 24, 46, 47, 69, 70, 71, 92, 93, 115, 116, 139, 140];
    private readonly record struct Contribution(int Source, Vector3 Value);
    private readonly record struct Receiver(int Pixel, float Depth, float OldX, float OldY, float OldDepth,
        Vector3 Ambient, Vector3 All, int Start, int End);
    private sealed record Pose(Receiver[] Receivers, Contribution[] Parts);

    private static Pose Load(string folder, int step, PointLight[] sources)
    {
        using var r = new BinaryReader(File.OpenRead(Path.Combine(folder, ClusterReceivers.Name(step))));
        Vector3 Read3() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var receivers = new List<Receiver>();
        var parts = new List<Contribution>();
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            int pixel = r.ReadInt32();
            float z = r.ReadSingle(), ox = r.ReadSingle(), oy = r.ReadSingle(), oz = r.ReadSingle();
            var p = Read3(); var normal = Read3(); var albedo = Read3();
            float face = normal.X > 0 ? .76f : normal.X < 0 ? .65f : normal.Y > 0 ? 1 : normal.Y < 0 ? .53f : normal.Z > 0 ? .86f : .70f;
            int start = parts.Count;
            var all = Vector3.Zero;
            for (int i = 0; i < sources.Length; i++)
            {
                var lamp = sources[i];
                var v = new Vector3((float)lamp.Position.X, (float)lamp.Position.Y, (float)lamp.Position.Z) - p;
                float d2 = v.LengthSquared(), cosine = Vector3.Dot(v, normal);
                if (d2 >= lamp.Range * lamp.Range || cosine <= 0) continue;
                float window = 1 - d2 / (lamp.Range * lamp.Range);
                var light = albedo * lamp.Color * (lamp.Intensity * cosine * window * window / ((1 + d2) * MathF.Sqrt(Math.Max(d2, 1e-8f))));
                if (light == Vector3.Zero) continue;
                parts.Add(new(i, light));
                all += light;
            }
            receivers.Add(new(pixel, z, ox, oy, oz, .18f * (face * albedo), all, start, parts.Count));
        }
        return new(receivers.ToArray(), parts.ToArray());
    }

    private sealed class Selection(TileLightGrid? grid, PointLights registry, int limit, int sources, PointLightFrame? global)
    {
        private readonly PointLightFrame frame = global ?? new(registry) { Tiles = grid, Limit = limit, Stabilize = true };
        private readonly int[] rank = new int[sources];
        private int globalCount;
        internal void Build(Vector3 eye, Vector3 dir, Matrix4x4 projection)
        {
            frame.SetCamera(eye, dir, projection);
            Array.Fill(rank, -1);
            if (grid != null)
            {
                frame.BuildTiles();
                for (int i = 0; i < grid.Count; i++) rank[grid.Id(i) - 1] = i;
            }
            else
            {
                Span<GpuPointLight> buffer = stackalloc GpuPointLight[64];
                globalCount = frame.Select(buffer);
                for (int i = 0; i < globalCount; i++) rank[frame.SelectedId(i) - 1] = i;
            }
        }
        internal int Address(float x, float y, float z, int scale)
        {
            if (grid == null) return 0;
            int tx = Math.Min((int)(x * scale) / 32, grid.Columns - 1);
            int ty = Math.Min((int)(y * scale) / 32, grid.Rows - 1);
            return ((grid.Clusters?.Slice(z) ?? 0) * grid.Rows + ty) * grid.Columns + tx;
        }
        internal int Length(int address)
        {
            if (grid == null) return globalCount;
            if (grid.Clusters != null) return (int)(grid.Masks[address] & 127);
            int n = 0;
            foreach (uint w in grid.Masks.AsSpan(address * grid.Words, grid.Words)) n += BitOperations.PopCount(w);
            return n;
        }
        internal bool Has(int address, int source)
        {
            int i = rank[source];
            if (i < 0 || grid == null) return i >= 0;
            if (grid.Clusters is { } cl) return ClusterLightLists.Contains(grid.Masks, grid.Masks[address], i, cl.Config.Packed);
            return (grid.Masks[address * grid.Words + (i >> 5)] & (1u << (i & 31))) != 0;
        }
        internal TileLightGrid? Grid => grid;
    }

    internal static int Run(string world, int w, int h, int count, string fixture, string folder, string study)
    {
        if (study != "sweep") return 2;
        ISectionGenerator gen = world == "settlement" ? new TorchVillage() : DemoWorlds.Generators.CreateSections(new(1337, world, 1));
        var sources = OpenLightScene.Sources(gen, count, fixture == "sparse");
        if (fixture != "mixed") TileLightChecks.Fixture(sources, fixture);
        var registry = new PointLights();
        foreach (var source in sources) registry.Add(source);
        var poses = Steps.ToDictionary(step => step, step => Load(folder, step, sources));
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, w / (float)h, .1f, ClusterExperiment.Coverage.FarClip);
        projection.M22 = -projection.M22;
        int scale = w == 1920 ? 4 : 5, probeWidth = w / scale;
        using var csv = File.CreateText(Path.Combine(folder, study + ".csv"));
        csv.WriteLine("world,width,sources,fixture,cap,slices,distribution,priority,layout,poses,samples,matched,reference,kept,retainedPct,meanError,p95Error,maxError,jump2Pct,jump10Pct,meanEvals,maxEvals,overflow,dropped,poolDrops,meanCpuMs,meanUploadBytes,cpuArrayBytes,gpuListBytes");
        foreach (int cap in new[] {32, 64})
        {
            Measure(cap, -1, false, false); // global
            Measure(cap, 0, false, false); // original 2D
            foreach (int slices in new[] {1, 4, 8, 16, 32})
            foreach (bool log in slices == 1 ? new[] {false} : new[] {false, true})
            foreach (bool local in new[] {false, true})
                Measure(cap, slices, log, local);
        }
        return 0;

        void Measure(int cap, int slices, bool log, bool local)
        {
            PointLightFrame? global = slices < 0 ? new(registry) { Limit = cap, Stabilize = true } : null;
            Selection Create() => new(slices < 0 ? null : new TileLightGrid(w, h, 32, cap, slices == 0 ? null :
                new ClusterConfig(slices, log, local, true, .1f, ClusterExperiment.Coverage.FarClip)), registry, cap, count, global);
            var active = Create(); var old = Create();
            long drops = 0, overflow = 0, pool = 0, matched = 0, jump2 = 0, jump10 = 0, eval = 0, bytes = 0;
            int maxEval = 0;
            var errors = new List<float>();
            double error = 0, kept = 0, all = 0, cpu = 0;
            for (int step = 0; step <= Steps[^1]; step++)
            {
                if (!poses.ContainsKey(step) && slices >= 0) continue;
                (old, active) = (active, old);
                var (eye, dir) = OpenLightScene.Camera(world, step, true);
                long before = Stopwatch.GetTimestamp();
                active.Build(eye, dir, projection);
                if (!poses.TryGetValue(step, out var pose)) continue;
                cpu += Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                var g = active.Grid;
                drops += g?.Dropped ?? 0; overflow += g?.Overflow ?? 0; pool += g?.Clusters?.PoolDrops ?? 0;
                bytes += 32 + (g == null ? active.Length(0) * 32 : g.Count * 32 + g.MaskWords * 4 + (g.Clusters?.Config.Slices ?? 0) * 4);
                foreach (var r in pose.Receivers)
                {
                    int addr = active.Address(r.Pixel % probeWidth + .5f, r.Pixel / probeWidth + .5f, r.Depth, scale);
                    int n = active.Length(addr);
                    eval += n; maxEval = Math.Max(maxEval, n);
                    bool match = r.OldDepth > 0 && poses.ContainsKey(step - 1);
                    int prior = match ? old.Address(r.OldX, r.OldY, r.OldDepth, scale) : 0;
                    var value = Vector3.Zero; var previous = Vector3.Zero;
                    foreach (var p in pose.Parts.AsSpan(r.Start, r.End - r.Start))
                    {
                        if (active.Has(addr, p.Source)) value += p.Value;
                        else if (g != null && n < cap && (g.Clusters?.PoolDrops ?? 0) == 0)
                            throw new InvalidDataException($"Lost a contributing light in unsaturated cell at {step}.");
                        if (match && old.Has(prior, p.Source)) previous += p.Value;
                    }
                    kept += OpenLightQuality.Luma(value); all += OpenLightQuality.Luma(r.All);
                    var shown = OpenLightQuality.Display(r.Ambient + value);
                    float e = Math.Abs(OpenLightQuality.Luma(OpenLightQuality.Display(r.Ambient + r.All) - shown));
                    error += e; errors.Add(e);
                    if (match)
                    {
                        float jump = Math.Abs(OpenLightQuality.Luma(shown - OpenLightQuality.Display(r.Ambient + previous)));
                        matched++; if (jump > 2) jump2++; if (jump > 10) jump10++;
                    }
                }
            }
            errors.Sort();
            double samples = errors.Count;
            var grid = active.Grid;
            object[] fields = [world,w,count,fixture,cap,slices,log ? "log" : "linear",local ? "local" : "camera",
                slices == -1 ? "global" : slices == 0 ? "tile" : "packed", Steps.Length, samples, matched, all, kept,
                all > 0 ? 100*kept/all : double.NaN,error/samples,errors[(int)(.95*samples)],errors[^1],
                100d*jump2/matched,100d*jump10/matched,eval/samples,maxEval,overflow,drops,pool,cpu/Steps.Length,bytes/(double)Steps.Length,
                grid?.CpuArrayBytes ?? 0, (grid?.Masks.LongLength ?? 0)*4];
            csv.WriteLine(string.Join(",", fields.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))));
            csv.Flush();
        }
    }
}
