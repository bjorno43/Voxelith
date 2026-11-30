using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text;
using Silk.NET.Vulkan;

namespace Voxelith.Graphics;

internal sealed class ProfilerCapture
{
    private const int DurationSeconds = 15;
    private const int FrameCapacity = 65_536;
    private readonly Stopwatch clock = new();
    private readonly Frame[] frames = new Frame[FrameCapacity];
    private int count;
    private long allocated;
    private int gen0, gen1, gen2;
    private double nextRamSample;
    private long workingSet;

    private readonly record struct Frame(double Elapsed, double IntervalMs, Vector3 Eye, double MainCpuMs, DrawTiming Draw,
        ProfilerState State, PresentModeKHR Mode, long WorkingSet, long Allocation, int Gen0, int Gen1, int Gen2,
        FramePhases Phases, long MainThreadAllocBytes, PhaseMeasurement CaptureWork);

    public ProfilerCapture() => Array.Clear(frames);

    public void Start()
    {
        count = 0;
        allocated = GC.GetTotalAllocatedBytes();
        gen0 = GC.CollectionCount(0);
        gen1 = GC.CollectionCount(1);
        gen2 = GC.CollectionCount(2);
        nextRamSample = 0;
        clock.Restart();
    }

    public int SecondsRemaining => Math.Max(0, (int)Math.Ceiling(DurationSeconds - clock.Elapsed.TotalSeconds));
    public bool Complete => count == frames.Length || clock.Elapsed.TotalSeconds >= DurationSeconds;
    public bool HasFrames => count != 0;

    public void Sample(double delta, Vector3 eye, double mainCpu, DrawTiming timing, ProfilerState state, PresentModeKHR mode,
        in FramePhases phases, long mainThreadAllocBytes)
    {
        if (count == frames.Length)
            return;
        var start = FramePhases.StartMeasured();
        double elapsed = clock.Elapsed.TotalSeconds;
        if (elapsed >= nextRamSample)
        {
            workingSet = Environment.WorkingSet;
            nextRamSample = elapsed + .25;
        }
        long nextAllocated = GC.GetTotalAllocatedBytes();
        int nextGen0 = GC.CollectionCount(0), nextGen1 = GC.CollectionCount(1), nextGen2 = GC.CollectionCount(2);
        ref var frame = ref frames[count++];
        frame = new(elapsed, delta * 1000, eye, mainCpu, timing, state, mode, workingSet,
            nextAllocated - allocated, nextGen0 - gen0, nextGen1 - gen1, nextGen2 - gen2, phases,
            mainThreadAllocBytes, default);
        allocated = nextAllocated;
        gen0 = nextGen0;
        gen1 = nextGen1;
        gen2 = nextGen2;
        var work = new PhaseMeasurement();
        work.End(start);
        frame = frame with { CaptureWork = work };
    }

    public void Save(string? directory = null)
    {
        if (count == 0)
            return;

        directory ??= Path.GetFullPath(Path.Combine("artifacts", "profiler"));
        string path = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}.csv");
        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var writeStart = FramePhases.StartMeasured();
            using (var writer = new StreamWriter(temporary))
            {
                writer.Write("elapsed_s,frame_ms,eye_x,eye_y,eye_z,main_cpu_ms,previous_gpu_ms,fence_ms,acquire_ms,present_ms," +
                    "detail_width,detail_resident,detail_target,detail_selected,lod_selected,detail_drawn,lod_drawn,terrain_triangles,draw_calls," +
                    "generation_missing,generation_jobs,mesh_dirty,mesh_jobs,lod_resident,lod_jobs,uploads_ready,uploads_applied," +
                    "working_set_bytes,device_local_bytes,allocated_bytes,gen0,gen1,gen2,terrain_mode,present_mode," +
                    "main_thread_alloc_bytes,capture_sample_ms,capture_sample_alloc_bytes,capture_capacity_before,capture_capacity,capture_slot_bytes");
                FramePhases.WriteHeader(writer);
                writer.WriteLine();
                var line = new StringBuilder(1024);
                for (int i = 0; i < count; i++)
                {
                    ref readonly var frame = ref frames[i];
                    var draw = frame.Draw;
                    var s = frame.State;
                    line.Clear();
                    line.Append(CultureInfo.InvariantCulture, $"{frame.Elapsed:F6},{frame.IntervalMs:F6},{frame.Eye.X:R},{frame.Eye.Y:R},{frame.Eye.Z:R},{frame.MainCpuMs:F6},{draw.PreviousGpuMs:F6},{draw.FenceMs:F6},{draw.AcquireMs:F6},{draw.PresentMs:F6},");
                    line.Append(CultureInfo.InvariantCulture, $"{s.DetailWidth},{s.Resident},{s.Target},{s.SelectedChunks},{s.SelectedTiles},{s.Submission.Chunks},{s.Submission.Tiles},{s.Submission.Triangles},{s.DrawCalls},");
                    line.Append(CultureInfo.InvariantCulture, $"{s.Missing},{s.GenerationJobs},{s.Dirty},{s.MeshJobs},{s.ResidentTiles},{s.LodJobs},{s.ReadyUploads},{s.Uploaded},");
                    line.Append(CultureInfo.InvariantCulture, $"{frame.WorkingSet},{s.DeviceLocal},{frame.Allocation},{frame.Gen0},{frame.Gen1},{frame.Gen2},{s.Mode},{frame.Mode},{frame.MainThreadAllocBytes},{frame.CaptureWork.Ms:F6},{frame.CaptureWork.Bytes},{FrameCapacity},{FrameCapacity},{Unsafe.SizeOf<Frame>()}");
                    frame.Phases.Append(line);
                    writer.Write(line);
                    writer.WriteLine();
                }
            }
            File.Move(temporary, path);
            var serialize = new PhaseMeasurement();
            serialize.End(writeStart);
            if (count == frames.Length)
                Console.WriteLine($"Profiler reached its capacity of {FrameCapacity:N0} frames.");
            Console.WriteLine($"Profiler capture saved ({count:N0} frames): {path}");
            Console.WriteLine(FormattableString.Invariant($"CSV output after capture: {serialize.Ms:F2} ms and {serialize.Bytes:N0} managed bytes."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not write profiler capture '{path}': {error.Message}");
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
