using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Off unless requested for a benchmark process. Nested phase times/allocations are inclusive.
internal static class SectionWorkStudy
{
    internal enum Phase { Generate, Pack, Unpack, Mesh, LodGenerate }
    internal readonly record struct Timer(long Start, long Bytes, Phase Phase) : IDisposable
    {
        public void Dispose()
        {
            if (Start == 0) return;
            int i = (int)Phase;
            Interlocked.Add(ref ticks[i], Stopwatch.GetTimestamp() - Start);
            Interlocked.Add(ref allocations[i], GC.GetAllocatedBytesForCurrentThread() - Bytes);
            Interlocked.Increment(ref calls[i]);
        }
    }

    public static readonly bool Enabled = Environment.GetEnvironmentVariable("VOXELITH_SECTION_METRICS") == "1";
    private static readonly long[] ticks = new long[5], allocations = new long[5], calls = new long[5];
    private static long processStart, peakMeta, peakHeaders, peakResident;
    private static int dictSlot, setSlot;
    private static long emptyContainers, arrayHeader;
    public static void Begin()
    {
        if (!Enabled) return;
        var dict = new Dictionary<SectionCoord, SectionData>();
        var set = new HashSet<ChunkCoord>();
        dictSlot = SlotSize(dict);
        setSlot = SlotSize(set);
        long start = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(new Dictionary<SectionCoord, SectionData>());
        GC.KeepAlive(new HashSet<ChunkCoord>());
        emptyContainers = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(new ulong[1]);
        arrayHeader = GC.GetAllocatedBytesForCurrentThread() - start - sizeof(ulong);
        processStart = GC.GetTotalAllocatedBytes(true);
    }

    private static int SlotSize(object container)
    {
        var slot = container.GetType().GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!
            .FieldType.GetElementType()!;
        return (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(slot).Invoke(null, null)!;
    }

    internal static Timer Measure(Phase phase) => Enabled ? new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread(), phase) : default;
    public static void Resident(int capacity, int columns, long bytes, long arrayCount, long padding)
    {
        if (!Enabled) return;
        long headers = arrayHeader * arrayCount;
        long meta = headers + padding + emptyContainers + ContainerBytes(capacity, dictSlot) + ContainerBytes(columns, setSlot);
        peakMeta = Math.Max(peakMeta, meta);
        peakHeaders = Math.Max(peakHeaders, headers);
        peakResident = Math.Max(peakResident, bytes + meta);
    }

    private static long ContainerBytes(int capacity, int slot) => capacity == 0 ? 0 :
        arrayHeader * 2 + Align((long)capacity * sizeof(int)) + Align((long)capacity * slot);
    private static long Align(long n) => (n + IntPtr.Size - 1) & -IntPtr.Size;

    public static object? Report(Terrain? terrain = null, VolumeLodStreamer? volume = null) => !Enabled ? null : new
    {
        ProcessAllocated = GC.GetTotalAllocatedBytes(true) - processStart, PeakSectionMetadata = peakMeta,
        PeakVoxelArrayHeaders = peakHeaders, PeakResidentSectionBytes = peakResident, ArrayHeader = arrayHeader,
        DictionarySlot = dictSlot, SetSlot = setSlot, EmptyContainers = emptyContainers,
        WorkerLiveBytes = SectionMeshWork.Memory.LiveBytes, WorkerPeakBytes = SectionMeshWork.Memory.PeakBytes,
        WorkerPeakLeases = SectionMeshWork.Memory.PeakLeases,
        SettledStore = terrain == null ? null : SectionStoreFootprint.Measure(terrain, volume, arrayHeader),
        Phases = Enum.GetValues<Phase>().ToDictionary(p => p.ToString(), p => new
            { Calls = calls[(int)p], Ms = ticks[(int)p] * 1000d / Stopwatch.Frequency, Bytes = allocations[(int)p] })
    };
}
