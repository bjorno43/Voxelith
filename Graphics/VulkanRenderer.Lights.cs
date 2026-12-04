using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Voxelith.World;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private readonly PointLightFrame? lighting;
    private MappedBuffer lightBuffer, emissionTable;
    private MappedBuffer tileRecords, tileMasks;
    private Pipeline lightPipeline, tilePipeline;
    private byte[]? tileFragment;
    internal ulong TileGpuBytes => tileRecords.Bytes + tileMasks.Bytes;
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
        if (lighting.UseTiles && lighting.Tiles is { } grid)
        {
            lighting.BuildTiles();
            LightSelectionMs = grid.ProjectMs;
            long copy = Stopwatch.GetTimestamp();
            grid.Records.AsSpan(0, grid.Count).CopyTo(new Span<GpuPointLight>((void*)tileRecords.Address, grid.Count));
            grid.Masks.AsSpan(0, grid.MaskWords).CopyTo(new Span<uint>((void*)tileMasks.Address, grid.MaskWords));
            *(Cell*)ptr = lighting.Origin;
            *(int*)(ptr + 12) = grid.Words;
            int edgeBytes = 0;
            if (grid.Clusters is { } clusters)
            {
                *(int*)(ptr + 12) |= grid.Rows << 8;
                int slices = clusters.Config.Slices;
                clusters.Edges.AsSpan(0, slices).CopyTo(new Span<float>(ptr + 32, slices));
                edgeBytes = slices * sizeof(float);
            }
            *(Vector4*)(ptr + 16) = new(lighting.Ambient, grid.Columns, grid.Width / (float)extent.Width, grid.Height / (float)extent.Height);
            SelectedLights = grid.Count;
            LightUploadBytes = 32 + edgeBytes + grid.Count * sizeof(GpuPointLight) + grid.MaskWords * sizeof(uint);
            LightUploadMs = Stopwatch.GetElapsedTime(copy).TotalMilliseconds;
            return;
        }
        SelectedLights = lighting.Select(new Span<GpuPointLight>(ptr + 32, PointLightFrame.MaxSelected));
        if (lighting.Shadows is { } shadows)
        {
            if (shadows.Enabled && shadowPipeline.Handle == 0) EnsureShadowResources(shadows);
            shadows.Prepare(lighting, new Span<GpuPointLight>(ptr + 32, SelectedLights));
        }
        if (measure) LightSelectionMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        *(Cell*)ptr = lighting.Origin;
        *(int*)(ptr + 12) = SelectedLights;
        *(Vector4*)(ptr + 16) = new(lighting.Ambient, 0, 0, 0);
        LightUploadBytes = 32 + SelectedLights * sizeof(GpuPointLight);
        if (measure) LightUploadMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
