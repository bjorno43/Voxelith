using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Voxelith.World;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private const int SunUniformBytes = (4 + 4 * 4) * 16;
    private MappedBuffer sunUniform;
    private Image sunImage;
    private ImageView sunView;
    private Sampler sunSampler;
    private DeviceMemory sunMemory;
    private Pipeline sunDepth;
    private byte[]? sunDepthCode;
    private bool sunReadable, sunTimestampPending;
    internal ulong SunAtlasBytes;
    internal double LastSunGpuMs, SunPrepareMs, SunRecordMs;
    internal int SunDraws, SunVertices;

    private void PrepareSun(SunShadowMaps sun)
    {
        long start = measure ? Stopwatch.GetTimestamp() : 0;
        var origin = lighting!.Origin;
        sun.Prepare(origin, lighting.EyeFraction);
        var data = (Vector4*)sunUniform.Address;
        data[0] = new(sun.Light.TowardSource, sun.Light.Intensity);
        data[1] = new(sun.Light.Color, 0);
        data[2] = new(sun.Sky, 0);
        data[3] = new(lighting.EyeFraction, 0);
        for (int i = 0; i < sun.Cascades.Length; i++)
        {
            var c = sun.Cascades[i];
            int at = 4 + i * 4;
            if (sun.Cast && c.Valid && sun.Light.Intensity > 0)
            {
                *(SunTransform*)(data + at) = c.Map.At(origin);
                data[at + 3] = new(c.Radius, 2 * c.Map.Half / sun.Side, c.Map.Depth, 1);
            }
            else data[at + 3] = default;
        }
        SunPrepareMs = measure ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
    }

    private void RecordSun(SunShadowMaps sun, bool timed)
    {
        SunDraws = SunVertices = 0;
        SunRecordMs = 0;
        if (sun.Updates == 0)
        {
            if (!sunReadable)
                Transition(sunImage, ImageAspectFlags.DepthBit, ImageLayout.Undefined, ImageLayout.DepthStencilReadOnlyOptimal,
                    PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.FragmentShaderBit, 0, AccessFlags.ShaderReadBit);
            sunReadable = true;
            return;
        }
        long start = timed ? Stopwatch.GetTimestamp() : 0;
        sunTimestampPending = timed && timestampQueries.Handle != 0;
        if (sunTimestampPending) vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.BottomOfPipeBit, timestampQueries, 6);
        var tests = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        Transition(sunImage, ImageAspectFlags.DepthBit, sunReadable ? ImageLayout.DepthStencilReadOnlyOptimal : ImageLayout.Undefined,
            ImageLayout.DepthStencilAttachmentOptimal, sunReadable ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit,
            tests, sunReadable ? AccessFlags.ShaderReadBit : 0, AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = sunView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new(1, 0) }
        };
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Graphics, sunDepth);
        ulong offset = 0;
        var buffer = vertexArena.Buffer;
        if (buffer.Handle != 0) vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &buffer, &offset);
        int side = sun.Side;
        for (int i = 0; i < sun.Cascades.Length; i++)
        {
            var c = sun.Cascades[i];
            if (!c.Dirty) continue;
            var rect = new Rect2D(new(i * side, 0), new((uint)side, (uint)side));
            var rendering = new RenderingInfo { SType = StructureType.RenderingInfo, LayerCount = 1, RenderArea = rect, PDepthAttachment = &depth };
            vk.CmdBeginRendering(commandBuffer, &rendering);
            var view = new Viewport(i * side, 0, side, side, 0, 1);
            vk.CmdSetViewport(commandBuffer, 0, 1, &view);
            vk.CmdSetScissor(commandBuffer, 0, 1, &rect);
            foreach (var volume in c.Casters)
            {
                var transform = c.Map.At(volume.Brick.Origin);
                vk.CmdPushConstants(commandBuffer, layout, DrawStages, 0, (uint)sizeof(SunTransform), &transform);
                var mesh = meshes[MeshKey.Volume(volume)];
                vk.CmdDraw(commandBuffer, mesh.VertexCount, 1, mesh.FirstVertex, 0);
                SunDraws++;
                SunVertices += (int)mesh.VertexCount;
            }
            vk.CmdEndRendering(commandBuffer);
            c.Dirty = false;
        }
        Transition(sunImage, ImageAspectFlags.DepthBit, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.DepthStencilReadOnlyOptimal,
            tests, PipelineStageFlags.FragmentShaderBit, AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.ShaderReadBit);
        sunReadable = true;
        if (sunTimestampPending) vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.BottomOfPipeBit, timestampQueries, 7);
        SunRecordMs = timed ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
    }

    private void DestroySunAtlas()
    {
        if (sunSampler.Handle != 0) vk.DestroySampler(device, sunSampler, null);
        if (sunView.Handle != 0) vk.DestroyImageView(device, sunView, null);
        if (sunImage.Handle != 0) vk.DestroyImage(device, sunImage, null);
        if (sunMemory.Handle != 0) FreeMemory(sunMemory);
        sunSampler = default; sunView = default; sunImage = default; sunMemory = default;
        SunAtlasBytes = 0;
    }
}
