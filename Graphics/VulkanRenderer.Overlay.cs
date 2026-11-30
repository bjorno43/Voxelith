using System.Numerics;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private Pipeline overlayPipeline;
    private PipelineLayout overlayLayout;
    private Format swapchainColorFormat;
    private Format overlayColorFormat, overlayDepthFormat;
    private MappedBuffer overlayBuffer;
    private byte[]? overlayVertexCode, overlayFragmentCode;
    private OverlayCanvas? uploadedOverlay;
    private int uploadedOverlayRevision;
    private uint overlayRectCount;
    private uint pendingProfileCandidates;
    public TerrainSubmission ProfileSubmission { get; private set; }

    private void PrepareOverlayResources()
    {
        if (overlayLayout.Handle == 0)
        {
            var range = new PushConstantRange(DrawStages, 0, (uint)sizeof(Vector4));
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &range
            };
            Check(vk.CreatePipelineLayout(device, &info, null, out overlayLayout), "Create overlay pipeline layout");
        }
        if (overlayPipeline.Handle != 0 && (overlayColorFormat != swapchainColorFormat || overlayDepthFormat != depthFormat))
        {
            vk.DestroyPipeline(device, overlayPipeline, null);
            overlayPipeline = default;
        }
        if (overlayPipeline.Handle == 0)
        {
            overlayPipeline = CreateGraphicsPipeline(swapchainColorFormat,
                overlayVertexCode ??= CompileShader("overlay.vert.glsl", ShaderKind.VertexShader),
                overlayFragmentCode ??= CompileShader("overlay.frag.glsl", ShaderKind.FragmentShader), overlay: true);
            overlayColorFormat = swapchainColorFormat;
            overlayDepthFormat = depthFormat;
        }

        if (overlayBuffer.Bytes == 0)
            overlayBuffer = CreateMappedBuffer(4096ul * (ulong)sizeof(OverlayRect), BufferUsageFlags.VertexBufferBit);
    }

    private void PrepareOverlay(OverlayCanvas overlay)
    {
        if (overlayPipeline.Handle == 0)
            PrepareOverlayResources();
        if (ReferenceEquals(uploadedOverlay, overlay) && uploadedOverlayRevision == overlay.Revision)
            return;

        var rectangles = overlay.Rectangles;
        ulong bytes = (ulong)rectangles.Length * (ulong)sizeof(OverlayRect);
        if (bytes > overlayBuffer.Bytes)
        {
            var replacement = CreateMappedBuffer(Math.Max(bytes, overlayBuffer.Bytes * 2), BufferUsageFlags.VertexBufferBit);
            DestroyMappedBuffer(overlayBuffer);
            overlayBuffer = replacement;
        }
        rectangles.CopyTo(new Span<OverlayRect>((void*)overlayBuffer.Address, rectangles.Length));
        overlayRectCount = (uint)rectangles.Length;
        uploadedOverlay = overlay;
        uploadedOverlayRevision = overlay.Revision;
    }

    private void DrawOverlay(OverlayCanvas overlay)
    {
        var (origin, scale) = overlay.Layout(extent.Width, extent.Height);
        var clip = new Vector2(2f / extent.Width, 2f / extent.Height);
        var transform = new Vector4(clip.X * scale, clip.Y * scale, origin.X * clip.X - 1, origin.Y * clip.Y - 1);
        vk.CmdPushConstants(commandBuffer, overlayLayout, DrawStages, 0, (uint)sizeof(Vector4), &transform);
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Graphics, overlayPipeline);
        var buffer = overlayBuffer.Buffer;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &buffer, &offset);
        vk.CmdDraw(commandBuffer, 6, overlayRectCount, 0, 0);
    }

    private void ReadProfileCulling()
    {
        var data = (TerrainCandidate*)candidates.Address;
        var draws = (DrawIndirectCommand*)indirect.Address;
        var totals = new TerrainSubmission();
        for (uint i = 1; i <= pendingProfileCandidates; i++)
            if (draws[i - 1].InstanceCount != 0)
                totals = totals.Add(data[i].Coarse != 0, draws[i - 1].VertexCount);
        pendingProfileCandidates = 0;
        ProfileSubmission = totals;
    }
}
