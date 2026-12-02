using Silk.NET.Vulkan;
using VkImage = Silk.NET.Vulkan.Image;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private readonly bool textured;
    private VkImage albedoImage;
    private DeviceMemory albedoMemory;
    private ImageView albedoView;
    private Sampler albedoSampler;
    private MappedBuffer faceLayers;
    internal float Anisotropy { get; private set; }
    private uint layerCapacity;
    internal int TextureLayers { get; private set; }
    internal ulong TextureAllocation { get; private set; }
    internal object TextureMetrics => new
    {
        Enabled = textured,
        Anisotropy,
        TextureLayers,
        MipLevels = textured ? TextureArrayData.Levels : 0,
        DeviceLayerLimit = layerCapacity,
        TexelBytes = TextureLayers * TextureArrayData.LayerBytes,
        ImageAllocationBytes = TextureAllocation,
        FaceTableBytes = faceLayers.Bytes
    };

    private void CreateTextures(PhysicalDeviceLimits limits)
    {
        const Format format = Format.R8G8B8A8Srgb;
        const ImageUsageFlags usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit;
        const int side = TextureArrayData.Side, levels = TextureArrayData.Levels;
        vk.GetPhysicalDeviceFormatProperties(physicalDevice, format, out var features);
        const FormatFeatureFlags required = FormatFeatureFlags.SampledImageBit | FormatFeatureFlags.SampledImageFilterLinearBit | FormatFeatureFlags.TransferDstBit;
        if ((features.OptimalTilingFeatures & required) != required)
            throw new NotSupportedException("Device cannot sample and filter an optimal sRGB RGBA8 array.");
        Check(vk.GetPhysicalDeviceImageFormatProperties(physicalDevice, format, ImageType.Type2D, ImageTiling.Optimal, usage, 0,
            out var imageLimits), "Check texture image limits");
        if (imageLimits.MaxExtent.Width < side || imageLimits.MaxExtent.Height < side || imageLimits.MaxMipLevels < levels ||
            limits.MaxPerStageDescriptorStorageBuffers < 2 || limits.MaxPerStageDescriptorSamplers < 1 ||
            limits.MaxPerStageDescriptorSampledImages < 1 || limits.MaxDescriptorSetStorageBuffers < 2 ||
            limits.MaxDescriptorSetSamplers < 1 || limits.MaxDescriptorSetSampledImages < 1)
            throw new NotSupportedException("Insufficient terrain texture or descriptor capacity.");
        layerCapacity = Math.Min(limits.MaxImageArrayLayers, imageLimits.MaxArrayLayers);
        var data = new TextureArrayData(materials, layerCapacity, TextureOptions.Directory);
        TextureLayers = data.Layers.Count;
        ulong bytes = (ulong)TextureLayers * TextureArrayData.LayerBytes;
        if (bytes > imageLimits.MaxResourceSize) throw new NotSupportedException("Texture array exceeds maxResourceSize.");
        if (data.Missing.Count > 0) Console.WriteLine("Missing texture assets: " + string.Join(", ", data.Missing));
        ulong faceBytes = (ulong)materials.RenderSlotCount * 6 * sizeof(uint);
        if (faceBytes > limits.MaxStorageBufferRange) throw new NotSupportedException("Texture face table exceeds maxStorageBufferRange.");
        faceLayers = CreateMappedBuffer(faceBytes, BufferUsageFlags.StorageBufferBit, checkBudget: true);
        var indices = new Span<uint>((void*)faceLayers.Address, checked((int)(faceBytes / 4)));
        foreach (ref readonly var entry in materials.Entries)
            for (int face = 0; face < 6; face++)
                indices[(int)entry.GpuSlot * 6 + face] = data.Layer(entry.Definition.Textures?[face]);

        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new(side, side, 1),
            MipLevels = levels,
            ArrayLayers = (uint)TextureLayers,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };
        Check(vk.CreateImage(device, &info, null, out albedoImage), "Create terrain texture array");
        vk.GetImageMemoryRequirements(device, albedoImage, out var req);
        TextureAllocation = req.Size;
        albedoMemory = Allocate(req, MemoryPropertyFlags.DeviceLocalBit, out _, checkBudget: true);
        Check(vk.BindImageMemory(device, albedoImage, albedoMemory, 0), "Bind terrain texture memory");
        var view = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = albedoImage,
            Format = format,
            ViewType = ImageViewType.Type2DArray,
            SubresourceRange = new(ImageAspectFlags.ColorBit, 0, levels, 0, (uint)TextureLayers)
        };
        Check(vk.CreateImageView(device, &view, null, out albedoView), "Create terrain texture view");
        var sampler = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            MaxLod = levels - 1,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            AnisotropyEnable = Anisotropy > 1,
            MaxAnisotropy = Anisotropy
        };
        Check(vk.CreateSampler(device, &sampler, null, out albedoSampler), "Create terrain sampler");
        UploadTextures(data, bytes);
    }

    private void UploadTextures(TextureArrayData data, ulong bytes)
    {
        var staging = CreateMappedBuffer(bytes, BufferUsageFlags.TransferSrcBit, checkBudget: true);
        try
        {
            var dest = new Span<byte>((void*)staging.Address, checked((int)bytes));
            var regions = new BufferImageCopy[TextureLayers * TextureArrayData.Levels];
            int offset = 0, region = 0;
            for (int layer = 0; layer < TextureLayers; layer++)
            {
                data.Layers[layer].CopyTo(dest[offset..]);
                uint mip = 0;
                for (uint size = TextureArrayData.Side; size != 0; size /= 2)
                {
                    regions[region++] = new()
                    {
                        BufferOffset = (ulong)offset,
                        ImageExtent = new(size, size, 1),
                        ImageSubresource = new(ImageAspectFlags.ColorBit, mip++, (uint)layer, 1)
                    };
                    offset += (int)(4 * size * size);
                }
            }
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            Check(vk.BeginCommandBuffer(commandBuffer, &begin), "Begin texture upload");
            Transition(albedoImage, ImageAspectFlags.ColorBit, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, AccessFlags.TransferWriteBit, TextureArrayData.Levels, (uint)TextureLayers);
            fixed (BufferImageCopy* copies = regions)
                vk.CmdCopyBufferToImage(commandBuffer, staging.Buffer, albedoImage, ImageLayout.TransferDstOptimal, (uint)regions.Length, copies);
            Transition(albedoImage, ImageAspectFlags.ColorBit, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit,
                TextureArrayData.Levels, (uint)TextureLayers);
            Check(vk.EndCommandBuffer(commandBuffer), "End texture upload");
            var command = commandBuffer;
            var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &command };
            Check(vk.QueueSubmit(queue, 1, &submit, default), "Submit startup texture upload");
            Check(vk.QueueWaitIdle(queue), "Finish startup texture upload");
        }
        finally { DestroyMappedBuffer(staging); }
    }

    private void DestroyTextures()
    {
        if (albedoSampler.Handle != 0) vk.DestroySampler(device, albedoSampler, null);
        if (albedoView.Handle != 0) vk.DestroyImageView(device, albedoView, null);
        if (albedoImage.Handle != 0) vk.DestroyImage(device, albedoImage, null);
        if (albedoMemory.Handle != 0) FreeMemory(albedoMemory);
        DestroyMappedBuffer(faceLayers);
    }
}
