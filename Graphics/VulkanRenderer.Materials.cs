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
        var binding = new DescriptorSetLayoutBinding(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.FragmentBit);
        var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1, PBindings = &binding };
        Check(vk.CreateDescriptorSetLayout(device, &layoutInfo, null, out materialSetLayout), "Create material layout");
        var size = new DescriptorPoolSize(DescriptorType.StorageBuffer, 1);
        var pool = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &size };
        Check(vk.CreateDescriptorPool(device, &pool, null, out materialPool), "Create material pool");
        var layoutCopy = materialSetLayout;
        var allocate = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = materialPool, DescriptorSetCount = 1, PSetLayouts = &layoutCopy };
        Check(vk.AllocateDescriptorSets(device, &allocate, out materialSet), "Allocate material descriptor");
        var buffer = new DescriptorBufferInfo(materialTable.Buffer, 0, bytes);
        var write = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = materialSet,
            DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer };
        vk.UpdateDescriptorSets(device, 1, &write, 0, null);
    }

    private void DestroyMaterialTable()
    {
        if (materialPool.Handle != 0) vk.DestroyDescriptorPool(device, materialPool, null);
        if (materialSetLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, materialSetLayout, null);
        DestroyMappedBuffer(materialTable);
    }
}
