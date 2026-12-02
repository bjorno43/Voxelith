using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Voxelith.World;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private readonly PointLightFrame? lighting;
    private MappedBuffer lightBuffer, emissionTable;
    private Pipeline lightPipeline;
    private byte[]? lightFragment;
    internal int SelectedLights { get; private set; }
    internal int LightUploadBytes { get; private set; }
    internal ulong LightBufferBytes => lightBuffer.Bytes;
    internal ulong EmissionBytes => emissionTable.Bytes;
    internal double LightSelectionMs { get; private set; }
    internal double LightUploadMs { get; private set; }

    // One frame in flight. Draw has waited for the reader's fence before touching this coherent mapping.
    private void UploadLights()
    {
        SelectedLights = LightUploadBytes = 0;
        LightSelectionMs = LightUploadMs = 0;
        if (!lighting!.Enabled) return;
        long start = measure ? Stopwatch.GetTimestamp() : 0;
        var ptr = (byte*)lightBuffer.Address;
        SelectedLights = lighting.Select(new Span<GpuPointLight>(ptr + 32, PointLightFrame.MaxSelected));
        if (measure) LightSelectionMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        *(Cell*)ptr = lighting.Origin;
        *(int*)(ptr + 12) = SelectedLights;
        *(Vector4*)(ptr + 16) = new(lighting.Ambient, 0, 0, 0);
        LightUploadBytes = 32 + SelectedLights * sizeof(GpuPointLight);
        if (measure) LightUploadMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
