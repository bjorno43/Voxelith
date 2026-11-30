using System.Globalization;
using Voxelith.World;

namespace Voxelith.Graphics;

internal readonly record struct TerrainSubmission(int Chunks, int Tiles, ulong Triangles)
{
    public TerrainSubmission Add(bool coarse, uint vertices) => new(
        Chunks + (coarse ? 0 : 1), Tiles + (coarse ? 1 : 0), Triangles + vertices / 3);
}

internal sealed class EngineProfiler
{
    private const int Width = 540;
    private const int Height = 470;
    private const uint Background = 0xF4201913;
    private const uint Border = 0xFF473629;
    private const uint Label = 0xFFCCBEB0;
    private const uint Value = 0xFFF4EEE7;
    private const uint Accent = 0xFFB3E582;
    private int frames, gpuFrames;
    private double frameSeconds, cpuMs, gpuMs;
    private long allocated = GC.GetTotalAllocatedBytes();
    private int collections = GC.CollectionCount(0);

    public OverlayCanvas Canvas { get; } = new(Width, Height, capacity: 4096);

    public EngineProfiler() => Build(null);

    public void Restart()
    {
        frames = gpuFrames = 0;
        frameSeconds = cpuMs = gpuMs = 0;
        allocated = GC.GetTotalAllocatedBytes();
        collections = GC.CollectionCount(0);
        Build(null);
    }

    public void Sample(double delta, double cpu, DrawTiming timing, ProfilerState state)
    {
        frames++;
        frameSeconds += delta;
        cpuMs += cpu;
        if (timing.PreviousGpuMs is double gpu)
        {
            gpuMs += gpu;
            gpuFrames++;
        }
        if (frameSeconds < .25)
            return;

        Build(state with { AllocatedPerSecond = (GC.GetTotalAllocatedBytes() - allocated) / frameSeconds,
            Collections = GC.CollectionCount(0) - collections });
        allocated = GC.GetTotalAllocatedBytes();
        collections = GC.CollectionCount(0);
        frames = gpuFrames = 0;
        frameSeconds = cpuMs = gpuMs = 0;
    }

    private void Build(ProfilerState? state)
    {
        Canvas.Clear();
        Canvas.Rect(12, 12, Width - 12, Height - 12, Background);
        Canvas.Rect(12, 12, Width - 12, 2, Accent);
        Canvas.Text("VOXELITH / ENGINE PROFILER", 26, 29, 2, Value);
        Right(state.HasValue ? F($"{frames / frameSeconds:F0} FPS") : "SAMPLING", 29, Accent);
        Line(55);
        if (state is not { } s)
            return;

        int y = 69;
        Row("FRAME INTERVAL", F($"{1000 * frameSeconds / frames:F2} MS"));
        Row("MAIN THREAD CPU", F($"{cpuMs / frames:F2} MS"));
        Row("GPU FRAME", gpuFrames == 0 ? "N/A" : F($"{gpuMs / gpuFrames:F2} MS"));
        Line(y); y += 13;
        Row("DETAIL REGION", s.DetailHeight == 0 ? F($"{s.DetailWidth} X {s.DetailWidth}") :
            F($"{s.DetailWidth} X {s.DetailWidth} X {s.DetailHeight}"));
        Row("DETAIL LOADED / TARGET", F($"{s.Resident:N0} / {s.Target:N0}"));
        Row("DETAIL DRAWN / SELECTED", F($"{s.Submission.Chunks:N0} / {s.SelectedChunks:N0}"));
        Row("LOD DRAWN / SELECTED", F($"{s.Submission.Tiles:N0} / {s.SelectedTiles:N0}"));
        Row("TERRAIN TRIANGLES", F($"{s.Submission.Triangles:N0}"));
        Row("TERRAIN DRAW CALLS", F($"{s.DrawCalls:N0}"));
        Line(y); y += 13;
        Row("GENERATION MISSING / JOBS", F($"{s.Missing:N0} / {s.GenerationJobs:N0}"));
        Row("MESHING DIRTY / JOBS", F($"{s.Dirty:N0} / {s.MeshJobs:N0}"));
        Row("LOD RESIDENT / JOBS", F($"{s.ResidentTiles:N0} / {s.LodJobs:N0}"));
        Row("UPLOAD READY / APPLIED", F($"{s.ReadyUploads:N0} / {s.Uploaded:N0}"));
        Line(y); y += 13;
        Row("PROCESS RAM", F($"{Environment.WorkingSet / 1048576.0:F1} MIB"));
        Row("VULKAN DEVICE LOCAL", F($"{s.DeviceLocal / 1048576.0:F1} MIB"));
        Row("GC ALLOC / GEN0", F($"{s.AllocatedPerSecond / 1048576:F2} MIB/S / {s.Collections}"));
        Canvas.Text($"{s.Mode.ToString().ToUpperInvariant()} CULLING", 26, 443, 2, Label);
        Right("F3 CLOSE", 443, Accent);

        void Row(string name, string value)
        {
            Canvas.Text(name, 26, y, 2, Label);
            Right(value, y, Value);
            y += 21;
        }
    }

    private static string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
    private void Line(int y) => Canvas.Rect(26, y, Width - 52, 1, Border);
    private void Right(string text, int y, uint color) => Canvas.Text(text, Width - 24 - text.Length * 12, y, 2, color);
}

internal readonly record struct ProfilerState(int DetailWidth, int Resident, int Target, int SelectedChunks,
    int SelectedTiles, TerrainSubmission Submission, uint DrawCalls, int Missing, int GenerationJobs, int Dirty,
    int MeshJobs, int ResidentTiles, int LodJobs, int ReadyUploads, int Uploaded, ulong DeviceLocal, TerrainRenderMode Mode,
    double AllocatedPerSecond = 0, int Collections = 0, int DetailHeight = 0)
{
    public static ProfilerState Read(Terrain terrain, TerrainStreamer? streamer, LodStreamer? lod,
        VulkanRenderer renderer, DrawTiming timing, SectionStreamer? sections = null, VolumeLodStreamer? volumeLod = null)
    {
        if (sections != null)
            return new(sections.HorizontalRadius * 2 + 1, terrain.ResidentSections, sections.TargetCount,
                volumeLod?.DrawList.Volumes?.Count(mesh => mesh.Brick.Level == 0) ?? sections.DrawList.Sections!.Count,
                volumeLod?.DrawList.Volumes?.Count(mesh => mesh.Brick.Level > 0) ?? 0,
                renderer.ProfileSubmission, timing.Terrain.DrawCalls,
                sections.TargetCount - terrain.ResidentSections, sections.GenerationJobs, sections.DirtyCount,
                sections.MeshJobs, volumeLod?.ResidentGrids ?? 0, volumeLod?.InFlight ?? 0, sections.ReadyUploads,
                timing.UploadedMeshes, renderer.DeviceLocalBytes, renderer.TerrainMode,
                DetailHeight: sections.VerticalRadius * 2 + 1);
        int resident = terrain.LoadedCount;
        int target = streamer?.ResidentLimit ?? resident;
        int width = streamer != null ? streamer.DetailRadius * 2 + 1 : 6;
        return new(width, resident, target, lod?.VisibleChunks.Count ?? resident, lod?.VisibleTiles.Count ?? 0,
            renderer.ProfileSubmission, timing.Terrain.DrawCalls, target - resident, streamer?.GenerationJobs ?? 0,
            streamer?.DirtyCount ?? 0, streamer?.MeshJobs ?? 0, lod?.TileCount ?? 0, lod?.InFlight ?? 0,
            (streamer?.ReadyUploads ?? 0) + (lod?.ReadyUploads ?? 0), timing.UploadedMeshes,
            renderer.DeviceLocalBytes, renderer.TerrainMode);
    }
}
