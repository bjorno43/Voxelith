using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Voxelith.World;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MaterialRow(Vector4 Top, Vector4 Side, Vector4 Bottom);
    private MappedBuffer materialTable;
    private DescriptorSetLayout materialSetLayout;
    private DescriptorPool materialPool;
    private DescriptorSet materialSet;
    internal bool HasMemoryBudget { get; private set; }
    internal ulong MaterialTableBytes => materialTable.Bytes;
    internal int FragmentShaderBytes => fragmentCode?.Length ?? 0;

    internal static ulong CheckMaterialCapacity(int entries, uint storageLimit)
    {
        ulong bytes = (ulong)Math.Max(entries, 0) * (ulong)sizeof(MaterialRow);
        if (entries <= 0 || entries > (1 << 24) || bytes > storageLimit)
            throw new InvalidOperationException($"Material table requires {entries} slots and {bytes} bytes; device range {storageLimit} bytes, 24-bit slot limit.");
        return bytes;
    }

    private void CreateMaterialTable()
    {
        vk.GetPhysicalDeviceProperties(physicalDevice, out var properties);
        ulong bytes = CheckMaterialCapacity(materials.RenderSlotCount, properties.Limits.MaxStorageBufferRange);
        materialTable = CreateMappedBuffer(bytes, BufferUsageFlags.StorageBufferBit, checkBudget: true);
        var rows = new Span<MaterialRow>((void*)materialTable.Address, materials.RenderSlotCount);
        int written = 0;
        foreach (ref readonly var entry in materials.Entries)
        {
            // Slots increase in registration order. Later absent keys reuse the first fallback.
            if (entry.GpuSlot < written) continue;
            var d = entry.Definition;
            float tint = d.LandscapeTint ? 1f : 0f;
            rows[written++] = new(new(d.Top, tint), new(d.Side, tint), new(d.Bottom, tint));
        }
        if (textured) CreateTextures(properties.Limits);
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[8];
        bindings[0] = new(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
        bindings[1] = new(1, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
        bindings[2] = new(2, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
        uint bindingCount = textured ? 3u : 1u;
        uint storageCount = textured ? 2u : 1u;
        if (lighting != null)
        {
            if (properties.Limits.MaxUniformBufferRange < PointLightFrame.BufferBytes ||
                properties.Limits.MaxPerStageDescriptorStorageBuffers < storageCount + 1)
                throw new NotSupportedException("Point light buffer exceeds device limits.");
            lightBuffer = CreateMappedBuffer(PointLightFrame.BufferBytes, BufferUsageFlags.UniformBufferBit);
            emissionTable = CreateMappedBuffer((ulong)materials.RenderSlotCount * 16, BufferUsageFlags.StorageBufferBit, checkBudget: true);
            var emission = new Span<Vector4>((void*)emissionTable.Address, materials.RenderSlotCount);
            foreach (ref readonly var entry in materials.Entries) emission[(int)entry.GpuSlot] = new(entry.Definition.Emission, 0);
            bindings[bindingCount++] = new(3, DescriptorType.UniformBuffer, 1, ShaderStageFlags.FragmentBit);
            bindings[bindingCount++] = new(4, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
            storageCount++;
            if (lighting.Shadows != null)
            {
                if (lighting.Tiles != null || !SharedTerrain) throw new NotSupportedException("Point shadows require global lights and the terrain arena.");
                bindings[bindingCount++] = new(5, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
            }
            if (lighting.Tiles is { } grid)
            {
                ulong maskBytes = (ulong)grid.Masks.Length * sizeof(uint);
                ulong recordBytes = (ulong)PointLights.Capacity * (ulong)sizeof(GpuPointLight);
                if (properties.Limits.MaxPerStageDescriptorStorageBuffers < storageCount + 2 ||
                    properties.Limits.MaxDescriptorSetStorageBuffers < storageCount + 2 ||
                    Math.Max(maskBytes, recordBytes) > properties.Limits.MaxStorageBufferRange)
                    throw new NotSupportedException("Tile light SSBO limits exceeded.");
                tileRecords = CreateMappedBuffer(recordBytes, BufferUsageFlags.StorageBufferBit, checkBudget: true);
                tileMasks = CreateMappedBuffer(maskBytes, BufferUsageFlags.StorageBufferBit, checkBudget: true);
                bindings[bindingCount++] = new(5, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
                bindings[bindingCount++] = new(6, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
                storageCount += 2;
            }
        }
        if (lighting?.Sun is { } sun)
        {
            if (lighting.Tiles != null || !SharedTerrain) throw new NotSupportedException("Sunlight requires the volumetric global-light path.");
            sunUniform = CreateMappedBuffer(SunUniformBytes, BufferUsageFlags.UniformBufferBit);
            bindings[bindingCount++] = new(6, DescriptorType.UniformBuffer, 1, ShaderStageFlags.FragmentBit);
            if (sun.Cascades.Length > 0)
            {
                try
                {
                    CreateSampledDepthAtlas((uint)(sun.Side * sun.Cascades.Length), (uint)sun.Side, properties.Limits,
                        (textured ? 2u : 1u) + (lighting.Shadows == null ? 0u : 1u),
                        ref sunImage, ref sunMemory, ref sunView, ref sunSampler, out SunAtlasBytes);
                    bindings[bindingCount++] = new(7, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
                }
                catch (Exception ex) when (ex is NotSupportedException or GpuMemoryUnavailableException)
                {
                    DestroySunAtlas();
                    sun.DisableMaps(ex.Message);
                    Console.Error.WriteLine($"{ex.Message} Using direct sunlight.");
                }
            }
        }
        var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = bindingCount, PBindings = bindings };
        Check(vk.CreateDescriptorSetLayout(device, &layoutInfo, null, out materialSetLayout), "Create material layout");
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[3];
        uint sizeCount = 1;
        sizes[0] = new(DescriptorType.StorageBuffer, storageCount);
        uint samplers = (textured ? 1u : 0u) + (lighting?.Shadows == null ? 0u : 1u);
        if (sunImage.Handle != 0) samplers++;
        if (samplers != 0) sizes[sizeCount++] = new(DescriptorType.CombinedImageSampler, samplers);
        if (lighting != null) sizes[sizeCount++] = new(DescriptorType.UniformBuffer, lighting.Sun == null ? 1u : 2u);
        var pool = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1, PoolSizeCount = sizeCount, PPoolSizes = sizes };
        Check(vk.CreateDescriptorPool(device, &pool, null, out materialPool), "Create material pool");
        var layoutCopy = materialSetLayout;
        var allocate = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = materialPool, DescriptorSetCount = 1, PSetLayouts = &layoutCopy };
        Check(vk.AllocateDescriptorSets(device, &allocate, out materialSet), "Allocate material descriptor");
        var buffer = new DescriptorBufferInfo(materialTable.Buffer, 0, bytes);
        var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = materialSet,
            DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer };
        vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        if (lighting != null)
        {
            var frame = new DescriptorBufferInfo(lightBuffer.Buffer, 0, lightBuffer.Bytes);
            write.DstBinding = 3;
            write.DescriptorType = DescriptorType.UniformBuffer;
            write.PBufferInfo = &frame;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
            var emission = new DescriptorBufferInfo(emissionTable.Buffer, 0, emissionTable.Bytes);
            write.DstBinding = 4;
            write.DescriptorType = DescriptorType.StorageBuffer;
            write.PBufferInfo = &emission;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        }
        if (lighting?.Sun != null)
        {
            var uniform = new DescriptorBufferInfo(sunUniform.Buffer, 0, SunUniformBytes);
            var solarWrite = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = materialSet,
                DescriptorCount = 1, DstBinding = 6, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &uniform };
            vk.UpdateDescriptorSets(device, 1, &solarWrite, 0, null);
            if (sunImage.Handle != 0)
            {
                var atlas = new DescriptorImageInfo(sunSampler, sunView, ImageLayout.DepthStencilReadOnlyOptimal);
                solarWrite.DstBinding = 7;
                solarWrite.DescriptorType = DescriptorType.CombinedImageSampler;
                solarWrite.PBufferInfo = null;
                solarWrite.PImageInfo = &atlas;
                vk.UpdateDescriptorSets(device, 1, &solarWrite, 0, null);
            }
        }
        if (lighting?.Tiles != null)
        {
            var records = new DescriptorBufferInfo(tileRecords.Buffer, 0, tileRecords.Bytes);
            write.DstBinding = 5;
            write.PBufferInfo = &records;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
            var masks = new DescriptorBufferInfo(tileMasks.Buffer, 0, tileMasks.Bytes);
            write.DstBinding = 6;
            write.PBufferInfo = &masks;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        }
        if (textured)
        {
            var image = new DescriptorImageInfo(albedoSampler, albedoView, ImageLayout.ShaderReadOnlyOptimal);
            var faces = new DescriptorBufferInfo(faceLayers.Buffer, 0, faceLayers.Bytes);
            write.DstBinding = 2;
            write.PBufferInfo = &faces;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
            write.DstBinding = 1;
            write.DescriptorType = DescriptorType.CombinedImageSampler;
            write.PImageInfo = &image;
            write.PBufferInfo = null;
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        }
    }

    private void DestroyMaterialTable()
    {
        if (materialPool.Handle != 0) vk.DestroyDescriptorPool(device, materialPool, null);
        if (materialSetLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, materialSetLayout, null);
        DestroySunAtlas();
        DestroyMappedBuffer(sunUniform);
        DestroyShadowAtlas();
        DestroyMappedBuffer(tileMasks);
        DestroyMappedBuffer(tileRecords);
        DestroyMappedBuffer(lightBuffer);
        DestroyMappedBuffer(emissionTable);
        DestroyTextures();
        DestroyMappedBuffer(materialTable);
    }
}
