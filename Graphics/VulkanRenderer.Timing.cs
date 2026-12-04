using Silk.NET.Vulkan;

namespace Voxelith.Graphics;

internal readonly record struct DrawTiming(
    double FenceMs, double UploadMs, int UploadedMeshes, double AcquireMs,
    double RecordAndSubmitMs, double PresentMs, double? PreviousGpuMs, TerrainTiming Terrain);

internal readonly record struct TerrainTiming(uint Candidates, uint DrawCalls, uint? CpuVisible, double CpuMs);

internal sealed unsafe partial class VulkanRenderer
{
    private readonly bool measure;
    private QueryPool timestampQueries;
    private uint timestampBits;
    private float timestampPeriod;
    private uint TimestampCount => sunImage.Handle != 0 ? 8u : lighting?.Shadows == null ? 4u : 6u;
    private bool timestampPending;
    private bool arenaTimestampPending;

    public string DeviceName { get; private set; } = "";
    public string DriverInfo { get; private set; } = "";
    public uint DriverVersion { get; private set; }
    public uint RenderWidth => extent.Width;
    public uint RenderHeight => extent.Height;
    public PresentModeKHR PresentMode { get; private set; } = PresentModeKHR.FifoKhr;

    private void CreateTimestampQueries()
    {
        uint count = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* ptr = families)
            vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, ptr);
        timestampBits = families[queueFamily].TimestampValidBits;
        if (timestampBits == 0 || timestampPeriod <= 0)
            return;

        var info = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo,
            QueryType = QueryType.Timestamp,
            QueryCount = TimestampCount
        };
        Check(vk.CreateQueryPool(device, &info, null, out timestampQueries), "Create timestamp queries");
    }

    private double? ReadGpuTime()
    {
        if (!timestampPending)
            return null;
        timestampPending = false;
        LastSunGpuMs = sunTimestampPending ? ReadTimestampPair(6) : 0;
        sunTimestampPending = false;
        LastShadowGpuMs = shadowTimestampPending ? ReadTimestampPair(4) : 0;
        shadowTimestampPending = false;
        return ReadTimestampPair(0);
    }

    private double ReadTimestampPair(uint first)
    {
        ulong* times = stackalloc ulong[2];
        Check(vk.GetQueryPoolResults(device, timestampQueries, first, 2, 16, times, 8, QueryResultFlags.Result64Bit),
            "Read GPU timestamps");
        ulong ticks = unchecked(times[1] - times[0]);
        if (timestampBits < 64)
            ticks &= (1UL << (int)timestampBits) - 1;
        return ticks * (double)timestampPeriod / 1_000_000;
    }

    public double? FinishGpuTiming()
    {
        var fence = frameFence;
        Check(vk.WaitForFences(device, 1, &fence, true, ulong.MaxValue), "Wait for final benchmark frame");
        VerifyCulling();
        FramePhases phases = default;
        RetireArena(ref phases);
        return ReadGpuTime();
    }
}
