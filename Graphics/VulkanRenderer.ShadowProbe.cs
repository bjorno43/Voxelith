using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Voxelith.World;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private Image shadowImage;
    private ImageView shadowView;
    private DeviceMemory shadowMemory;
    private Sampler shadowSampler;
    private Pipeline shadowPipeline;
    private bool shadowReadable, shadowTimestampPending;
    internal double LastShadowGpuMs, ShadowRecordMs;
    internal int ShadowDrawCalls, ShadowVertices;
    internal ulong ShadowBytes;

    private void CreateShadowAtlas(PointShadowProbe probe, PhysicalDeviceLimits limits)
    {
        uint w = (uint)(6 * probe.Resolution), h = (uint)(probe.Rows.Length * probe.Resolution);
        vk.GetPhysicalDeviceFormatProperties(physicalDevice, Format.D32Sfloat, out var properties);
        var required = FormatFeatureFlags.DepthStencilAttachmentBit | FormatFeatureFlags.SampledImageBit;
        if ((properties.OptimalTilingFeatures & required) != required || Math.Max(w, h) > limits.MaxImageDimension2D ||
            w > limits.MaxFramebufferWidth || h > limits.MaxFramebufferHeight || limits.MaxPerStageDescriptorSamplers < (textured ? 2 : 1))
            throw new NotSupportedException("Device cannot sample the requested D32 point-shadow atlas.");
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.D32Sfloat,
            Extent = new(w, h, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive
        };
        Check(vk.CreateImage(device, &info, null, out shadowImage), "Create shadow atlas");
        vk.GetImageMemoryRequirements(device, shadowImage, out var req);
        ShadowBytes = req.Size;
        shadowMemory = Allocate(req, MemoryPropertyFlags.DeviceLocalBit, out _, checkBudget: true);
        Check(vk.BindImageMemory(device, shadowImage, shadowMemory, 0), "Bind shadow atlas");
        shadowView = CreateImageView(shadowImage, Format.D32Sfloat, ImageAspectFlags.DepthBit);
        var sampler = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MinFilter = Filter.Nearest,
            MagFilter = Filter.Nearest,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge
        };
        Check(vk.CreateSampler(device, &sampler, null, out shadowSampler), "Create shadow sampler");
    }

    private void RecordShadows(PointShadowProbe probe, bool timed)
    {
        long start = Stopwatch.GetTimestamp();
        ShadowDrawCalls = ShadowVertices = 0;
        var tests = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        if (probe.Updates == 0 || !lighting!.Enabled)
        {
            if (!shadowReadable)
                Transition(shadowImage, ImageAspectFlags.DepthBit, ImageLayout.Undefined, ImageLayout.DepthStencilReadOnlyOptimal,
                    PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.FragmentShaderBit, 0, AccessFlags.ShaderReadBit);
            shadowReadable = true;
            ShadowRecordMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return;
        }
        shadowTimestampPending = timed && timestampQueries.Handle != 0;
        if (shadowTimestampPending) vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.BottomOfPipeBit, timestampQueries, 4);
        Transition(shadowImage, ImageAspectFlags.DepthBit, shadowReadable ? ImageLayout.DepthStencilReadOnlyOptimal : ImageLayout.Undefined,
            ImageLayout.DepthStencilAttachmentOptimal, shadowReadable ? PipelineStageFlags.FragmentShaderBit : PipelineStageFlags.TopOfPipeBit,
            tests, shadowReadable ? AccessFlags.ShaderReadBit : 0, AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = shadowView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new(1, 0) }
        };
        int side = probe.Resolution;
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Graphics, shadowPipeline);
        var buffer = vertexArena.Buffer;
        ulong offset = 0;
        if (buffer.Handle != 0) vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &buffer, &offset);
        for (int slot = 0; slot < probe.Rows.Length; slot++)
        {
            var row = probe.Rows[slot];
            if (!row.Draw) continue;
            var rendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                LayerCount = 1,
                PDepthAttachment = &depth,
                RenderArea = new(new(0, slot * side), new((uint)(6 * side), (uint)side))
            };
            vk.CmdBeginRendering(commandBuffer, &rendering);
            for (int f = 0; f < 6; f++)
            {
                var viewport = new Viewport(f * side, slot * side, side, side, 0, 1);
                var scissor = new Rect2D(new(f * side, slot * side), new((uint)side, (uint)side));
                vk.CmdSetViewport(commandBuffer, 0, 1, &viewport);
                vk.CmdSetScissor(commandBuffer, 0, 1, &scissor);
                vk.CmdPushConstants(commandBuffer, layout, DrawStages, 16, 4, &f);
                foreach (var volume in row.Casters)
                {
                    var origin = -row.Light.RelativeTo(volume.Brick.Origin);
                    float half = volume.Brick.Size * .5f;
                    var c = origin + new Vector3(half);
                    float axial = f < 2 ? c.X : f < 4 ? c.Y : c.Z;
                    if ((f & 1) != 0) axial = -axial;
                    float a = f < 2 ? c.Y : c.X, b = f < 4 ? c.Z : c.Y;
                    if (axial + half < PointShadowProbe.Near || axial - half > row.Light.Range ||
                        Math.Abs(a) - half > axial + half || Math.Abs(b) - half > axial + half) continue;
                    var mesh = meshes[MeshKey.Volume(volume)];
                    var push = new Vector4(origin, row.Light.Range);
                    vk.CmdPushConstants(commandBuffer, layout, DrawStages, 0, 16, &push);
                    vk.CmdDraw(commandBuffer, mesh.VertexCount, 1, mesh.FirstVertex, 0);
                    ShadowDrawCalls++; ShadowVertices += (int)mesh.VertexCount;
                }
            }
            vk.CmdEndRendering(commandBuffer);
            row.Ready = true;
        }
        Transition(shadowImage, ImageAspectFlags.DepthBit, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.DepthStencilReadOnlyOptimal,
            tests, PipelineStageFlags.FragmentShaderBit, AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.ShaderReadBit);
        shadowReadable = true;
        if (shadowTimestampPending) vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.BottomOfPipeBit, timestampQueries, 5);
        ShadowRecordMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private void DestroyShadowAtlas()
    {
        if (shadowSampler.Handle != 0) vk.DestroySampler(device, shadowSampler, null);
        if (shadowView.Handle != 0) vk.DestroyImageView(device, shadowView, null);
        if (shadowImage.Handle != 0) vk.DestroyImage(device, shadowImage, null);
        if (shadowMemory.Handle != 0) FreeMemory(shadowMemory);
    }
}
