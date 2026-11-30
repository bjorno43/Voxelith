using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private DescriptorSetLayout cullSetLayout;
    private DescriptorPool cullPool;
    private DescriptorSet cullSet;
    private PipelineLayout cullLayout;
    private Pipeline cullPipeline;
    private MappedBuffer indirect;
    private uint verificationCount;
    private bool[] expectedVisibility = new bool[InitialTerrainCandidates + 1];
    private uint maxIndirectDrawCount;
    public long VerifiedFrames { get; private set; }
    public long VerifiedCandidates { get; private set; }

    private readonly record struct CullParameters(TerrainFrustum Planes, uint Count);

    private bool SupportsGpuCulling()
    {
        vk.GetPhysicalDeviceFeatures(physicalDevice, out var features);
        vk.GetPhysicalDeviceProperties(physicalDevice, out var properties);
        maxIndirectDrawCount = properties.Limits.MaxDrawIndirectCount;
        uint count = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* ptr = families)
            vk.GetPhysicalDeviceQueueFamilyProperties(physicalDevice, &count, ptr);
        return features.MultiDrawIndirect && features.DrawIndirectFirstInstance &&
            (families[queueFamily].QueueFlags & QueueFlags.ComputeBit) != 0;
    }

    private void CreateCullingPipeline()
    {
        indirect = CreateIndirectBuffer(InitialTerrainCandidates);
        CreateCullingDescriptors();
        var range = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CullParameters));
        var setLayout = cullSetLayout;
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1, PSetLayouts = &setLayout,
            PushConstantRangeCount = 1, PPushConstantRanges = &range
        };
        Check(vk.CreatePipelineLayout(device, &layoutInfo, null, out cullLayout), "Create culling pipeline layout");

        var shader = CreateShaderModule(CompileShader("terrain-cull.comp.glsl", ShaderKind.ComputeShader));
        try
        {
            var entry = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
            var pipelineInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Module = shader, Stage = ShaderStageFlags.ComputeBit, PName = entry
                },
                Layout = cullLayout, BasePipelineIndex = -1
            };
            Check(vk.CreateComputePipelines(device, default, 1, &pipelineInfo, null, out cullPipeline),
                "Create terrain culling pipeline");
        }
        finally
        {
            vk.DestroyShaderModule(device, shader, null);
        }
    }

    private MappedBuffer CreateIndirectBuffer(ulong capacity) =>
        CreateMappedBuffer(capacity * (ulong)sizeof(DrawIndirectCommand),
            BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.StorageBufferBit);

    private void CreateCullingDescriptors()
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[2];
        for (uint i = 0; i < 2; i++)
        {
            bindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit
            };
        }
        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings
        };
        Check(vk.CreateDescriptorSetLayout(device, &setInfo, null, out cullSetLayout), "Create culling descriptor layout");
        var storage = new DescriptorPoolSize(DescriptorType.StorageBuffer, 2);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &storage
        };
        Check(vk.CreateDescriptorPool(device, &poolInfo, null, out cullPool), "Create culling descriptor pool");
        var setLayout = cullSetLayout;
        var setAllocation = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = cullPool,
            DescriptorSetCount = 1, PSetLayouts = &setLayout
        };
        Check(vk.AllocateDescriptorSets(device, &setAllocation, out cullSet), "Allocate culling descriptors");
        UpdateCullingDescriptors();
    }

    private void UpdateCullingDescriptors()
    {
        var buffers = stackalloc DescriptorBufferInfo[2];
        buffers[0] = new DescriptorBufferInfo(candidates.Buffer, 0, candidates.Bytes);
        buffers[1] = new DescriptorBufferInfo(indirect.Buffer, 0, indirect.Bytes);
        var writes = stackalloc WriteDescriptorSet[2];
        for (uint i = 0; i < 2; i++)
        {
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = cullSet, DstBinding = i,
                DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffers[i]
            };
        }
        vk.UpdateDescriptorSets(device, 2, writes, 0, null);
    }

    private uint DrawTerrainIndirect()
    {
        uint calls = 0;
        uint stride = (uint)sizeof(DrawIndirectCommand);
        for (uint first = 0; first < candidateCount;)
        {
            uint count = Math.Min(candidateCount - first, maxIndirectDrawCount);
            vk.CmdDrawIndirect(commandBuffer, indirect.Buffer, first * (ulong)stride, count, stride);
            first += count;
            calls++;
        }
        return calls;
    }

    private void RecordCulling(bool profile)
    {
        var parameters = new CullParameters(frustum, candidateCount);
        var set = cullSet;
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Compute, cullPipeline);
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Compute, cullLayout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(commandBuffer, cullLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(CullParameters), &parameters);
        vk.CmdDispatch(commandBuffer, (candidateCount + 63) / 64, 1, 1);

        var access = AccessFlags.IndirectCommandReadBit;
        var stage = PipelineStageFlags.DrawIndirectBit;
        if (TerrainMode == TerrainRenderMode.Verify)
        {
            var data = (TerrainCandidate*)candidates.Address;
            for (uint i = 1; i <= candidateCount; i++)
                expectedVisibility[i] = frustum.Intersects(data[i].Min, data[i].Max);
        }
        if (profile || TerrainMode == TerrainRenderMode.Verify)
        {
            access |= AccessFlags.HostReadBit;
            stage |= PipelineStageFlags.HostBit;
        }
        var barrier = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier, Buffer = indirect.Buffer, Size = indirect.Bytes,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = access
        };
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.ComputeShaderBit, stage, 0, 0, null, 1, &barrier, 0, null);
    }

    private void VerifyCulling()
    {
        if (verificationCount == 0)
            return;
        var data = (TerrainCandidate*)candidates.Address;
        var draws = (DrawIndirectCommand*)indirect.Address;
        for (uint i = 1; i <= verificationCount; i++)
        {
            var draw = draws[i - 1];
            if (draw.InstanceCount != (expectedVisibility[i] ? 1u : 0u) ||
                draw.FirstInstance != i || draw.VertexCount != data[i].VertexCount || draw.FirstVertex != data[i].FirstVertex)
                throw new InvalidOperationException($"GPU indirect command disagrees with the CPU at candidate {i}, origin {data[i].Origin}.");
        }
        VerifiedCandidates += verificationCount;
        VerifiedFrames++;
        verificationCount = 0;
    }

    private void DestroyCullingPipeline()
    {
        if (cullPipeline.Handle != 0)
            vk.DestroyPipeline(device, cullPipeline, null);
        if (cullLayout.Handle != 0)
            vk.DestroyPipelineLayout(device, cullLayout, null);
        if (cullPool.Handle != 0)
            vk.DestroyDescriptorPool(device, cullPool, null);
        if (cullSetLayout.Handle != 0)
            vk.DestroyDescriptorSetLayout(device, cullSetLayout, null);
        DestroyMappedBuffer(indirect);
    }
}
