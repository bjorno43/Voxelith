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
    private Pipeline shadowPipeline, shadowLightPipeline;
    private byte[]? shadowVertexCode, shadowFragmentCode;

    // Called after the previous frame fence. The unused descriptor may stay unwritten
    // while drawing the original global-light pipeline. The atlas survives a resize.
    private void EnsureShadowResources(PointShadowMaps maps)
    {
        try
        {
            bool newAtlas = shadowImage.Handle == 0;
            if (newAtlas)
            {
                vk.GetPhysicalDeviceProperties(physicalDevice, out var properties);
                CreateShadowAtlas(maps, properties.Limits);
            }
            CreateShadowPipelines();
            if (newAtlas)
            {
                var image = new DescriptorImageInfo(shadowSampler, shadowView, ImageLayout.DepthStencilReadOnlyOptimal);
                var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = materialSet,
                    DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image };
                vk.UpdateDescriptorSets(device, 1, &write, 0, null);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or GpuMemoryUnavailableException)
        {
            DestroyShadowPipelines();
            DestroyShadowAtlas();
            maps.DeviceError = ex.Message;
            maps.Enabled = false;
            Console.Error.WriteLine(ex.Message + " Using unshadowed point lights.");
        }
    }

    private void CreateShadowPipelines()
    {
        string palette = (textured ? "#define TEXTURED_TERRAIN 1\n" : "") +
            FormattableString.Invariant($"const float worldHeight = {terrainHeight}.0;\n#define POINT_LIGHTS 1\n#define POINT_SHADOWS 1\n");
        shadowFragmentCode ??= CompileShader("terrain.frag.glsl", Silk.NET.Shaderc.ShaderKind.FragmentShader, palette);
        shadowVertexCode ??= CompileShader("shadow-depth.vert.glsl", Silk.NET.Shaderc.ShaderKind.VertexShader,
            ao == null ? "" : "#define PACKED_AO 1\n");
        shadowLightPipeline = CreateGraphicsPipeline(swapchainColorFormat, vertexCode!, shadowFragmentCode, false);
        shadowPipeline = CreateGraphicsPipeline(swapchainColorFormat, shadowVertexCode, null, false);
    }

    private void DestroyShadowPipelines()
    {
        if (shadowPipeline.Handle != 0) vk.DestroyPipeline(device, shadowPipeline, null);
        shadowPipeline = default;
        if (shadowLightPipeline.Handle != 0) vk.DestroyPipeline(device, shadowLightPipeline, null);
        shadowLightPipeline = default;
    }

    private bool shadowReadable, shadowTimestampPending;
    internal double LastShadowGpuMs, ShadowRecordMs;
    internal int ShadowDrawCalls, ShadowVertices;
    internal ulong ShadowBytes;

    private void CreateShadowAtlas(PointShadowMaps probe, PhysicalDeviceLimits limits)
    {
        uint w = (uint)(6 * probe.Resolution), h = (uint)(probe.Rows.Length * probe.Resolution);
        CreateSampledDepthAtlas(w, h, limits, textured ? 2u : 1u, ref shadowImage, ref shadowMemory, ref shadowView, ref shadowSampler, out ShadowBytes);
    }

    private void CreateSampledDepthAtlas(uint w, uint h, PhysicalDeviceLimits limits, uint samplers,
        ref Image image, ref DeviceMemory memory, ref ImageView view, ref Sampler depthSampler, out ulong bytes)
    {
        vk.GetPhysicalDeviceFormatProperties(physicalDevice, Format.D32Sfloat, out var properties);
        var required = FormatFeatureFlags.DepthStencilAttachmentBit | FormatFeatureFlags.SampledImageBit;
        if ((properties.OptimalTilingFeatures & required) != required || Math.Max(w, h) > limits.MaxImageDimension2D ||
            w > limits.MaxFramebufferWidth || h > limits.MaxFramebufferHeight || limits.MaxPerStageDescriptorSamplers < samplers)
            throw new NotSupportedException("Device cannot sample the requested D32 depth atlas.");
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
        Check(vk.CreateImage(device, &info, null, out image), "Create shadow atlas");
        vk.GetImageMemoryRequirements(device, image, out var req);
        bytes = req.Size;
        memory = Allocate(req, MemoryPropertyFlags.DeviceLocalBit, out _, checkBudget: true);
        Check(vk.BindImageMemory(device, image, memory, 0), "Bind shadow atlas");
        view = CreateImageView(image, Format.D32Sfloat, ImageAspectFlags.DepthBit);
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
        Check(vk.CreateSampler(device, &sampler, null, out depthSampler), "Create shadow sampler");
    }

    private void RecordShadows(PointShadowMaps probe, bool timed)
    {
        long start = timed ? Stopwatch.GetTimestamp() : 0;
        ShadowDrawCalls = ShadowVertices = 0;
        var tests = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        if (probe.Updates == 0 || !lighting!.Enabled)
        {
            if (!shadowReadable)
                Transition(shadowImage, ImageAspectFlags.DepthBit, ImageLayout.Undefined, ImageLayout.DepthStencilReadOnlyOptimal,
                    PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.FragmentShaderBit, 0, AccessFlags.ShaderReadBit);
            shadowReadable = true;
            ShadowRecordMs = timed ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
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
                    if (axial + half < PointShadowMaps.Near || axial - half > row.Light.Range ||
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
        ShadowRecordMs = timed ? Stopwatch.GetElapsedTime(start).TotalMilliseconds : 0;
    }

    private void DestroyShadowAtlas()
    {
        if (shadowSampler.Handle != 0) vk.DestroySampler(device, shadowSampler, null);
        if (shadowView.Handle != 0) vk.DestroyImageView(device, shadowView, null);
        if (shadowImage.Handle != 0) vk.DestroyImage(device, shadowImage, null);
        if (shadowMemory.Handle != 0) FreeMemory(shadowMemory);
        shadowMemory = default;
        shadowSampler = default;
        shadowView = default;
        shadowImage = default;
        ShadowBytes = 0;
    }
}
