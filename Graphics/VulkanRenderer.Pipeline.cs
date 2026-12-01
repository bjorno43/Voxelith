using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Voxelith.World;
using System.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Numerics;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private byte[]? vertexCode;
    private byte[]? fragmentCode;
    private const ShaderStageFlags DrawStages = ShaderStageFlags.VertexBit;

    private void CreatePipeline(Format colorFormat)
    {
        var push = new PushConstantRange(DrawStages, 0, (uint)(sizeof(Matrix4x4) + sizeof(Cell)));
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };
        Check(vk.CreatePipelineLayout(device, &layoutInfo, null, out layout), "Create pipeline layout");

        pipeline = CreateGraphicsPipeline(colorFormat, vertexCode ??= CompileShader(
            SharedTerrain ? "terrain-batched.vert.glsl" : "terrain.vert.glsl", ShaderKind.VertexShader),
            fragmentCode ??= CompileShader("terrain.frag.glsl", ShaderKind.FragmentShader,
                FormattableString.Invariant($"const float worldHeight = {terrainHeight}.0;\n") + BuildShaderPalette()), overlay: false);
    }

    private string BuildShaderPalette()
    {
        var source = new StringBuilder("vec4 materialColor(uint material, uint direction) {\nswitch (material) {\n");
        foreach (var (id, definition) in materials.Entries.OrderBy(entry => entry.Key))
        {
            source.Append(CultureInfo.InvariantCulture, $"case {id}u: return vec4(");
            if (definition.Top == definition.Side && definition.Bottom == definition.Side)
                source.Append(Color(definition.Side));
            else
                source.Append($"direction == 2u ? {Color(definition.Top)} : direction == 3u ? {Color(definition.Bottom)} : {Color(definition.Side)}");
            source.AppendLine(definition.LandscapeTint ? ", 1.0);" : ", 0.0);");
        }
        return source.AppendLine("default: return vec4(1.0, 0.0, 1.0, 0.0);\n}\n}").ToString();

        static string Color(Vector3 color) => FormattableString.Invariant($"vec3({color.X:0.0######}, {color.Y:0.0######}, {color.Z:0.0######})");
    }

    private Pipeline CreateGraphicsPipeline(Format colorFormat, byte[] vertexSpirv, byte[] fragmentSpirv, bool overlay)
    {
        ShaderModule vertex = default;
        ShaderModule fragment = default;
        try
        {
            vertex = CreateShaderModule(vertexSpirv);
            fragment = CreateShaderModule(fragmentSpirv);
            var entry = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vertex,
                PName = entry
            };
            stages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragment,
                PName = entry
            };
            return CreateGraphicsPipeline(colorFormat, stages, overlay);
        }
        finally
        {
            if (vertex.Handle != 0)
                vk.DestroyShaderModule(device, vertex, null);
            if (fragment.Handle != 0)
                vk.DestroyShaderModule(device, fragment, null);
        }
    }

    private Pipeline CreateGraphicsPipeline(Format colorFormat, PipelineShaderStageCreateInfo* stages, bool overlay)
    {
        var bindings = stackalloc VertexInputBindingDescription[2];
        bindings[0] = new VertexInputBindingDescription(0, (uint)sizeof(Vertex), VertexInputRate.Vertex);
        bindings[1] = new VertexInputBindingDescription(1, (uint)sizeof(TerrainCandidate), VertexInputRate.Instance);
        var attributes = stackalloc VertexInputAttributeDescription[3];
        attributes[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        attributes[1] = new VertexInputAttributeDescription(1, 0, Format.R32Uint, 12);
        attributes[2] = new VertexInputAttributeDescription(2, 1, Format.R32G32B32Sint, 0);
        if (overlay)
        {
            bindings[0] = new VertexInputBindingDescription(0, (uint)sizeof(OverlayRect), VertexInputRate.Instance);
            attributes[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32A32Sfloat, 0);
            attributes[1] = new VertexInputAttributeDescription(1, 0, Format.R8G8B8A8Unorm, 16);
        }
        var vertexInput = new PipelineVertexInputStateCreateInfo
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = !overlay && SharedTerrain ? 2u : 1u,
            PVertexBindingDescriptions = bindings,
            VertexAttributeDescriptionCount = !overlay && SharedTerrain ? 3u : 2u,
            PVertexAttributeDescriptions = attributes
        };
        var assembly = new PipelineInputAssemblyStateCreateInfo
        {
            SType = StructureType.PipelineInputAssemblyStateCreateInfo,
            Topology = PrimitiveTopology.TriangleList
        };
        var viewport = new PipelineViewportStateCreateInfo
        {
            SType = StructureType.PipelineViewportStateCreateInfo,
            ViewportCount = 1,
            ScissorCount = 1
        };
        var rasterization = new PipelineRasterizationStateCreateInfo
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            CullMode = CullModeFlags.None,
            LineWidth = 1
        };
        var samples = new PipelineMultisampleStateCreateInfo
        {
            SType = StructureType.PipelineMultisampleStateCreateInfo,
            RasterizationSamples = SampleCountFlags.Count1Bit
        };
        var depth = new PipelineDepthStencilStateCreateInfo
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = !overlay,
            DepthWriteEnable = !overlay,
            DepthCompareOp = CompareOp.Less
        };
        var attachment = new PipelineColorBlendAttachmentState
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = overlay,
            SrcColorBlendFactor = BlendFactor.SrcAlpha,
            DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
            SrcAlphaBlendFactor = BlendFactor.One,
            DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha
        };
        var blend = new PipelineColorBlendStateCreateInfo
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = 1,
            PAttachments = &attachment
        };
        var states = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
        var dynamicState = new PipelineDynamicStateCreateInfo
        {
            SType = StructureType.PipelineDynamicStateCreateInfo,
            DynamicStateCount = 2,
            PDynamicStates = states
        };
        var rendering = new PipelineRenderingCreateInfo
        {
            SType = StructureType.PipelineRenderingCreateInfo,
            ColorAttachmentCount = 1,
            PColorAttachmentFormats = &colorFormat,
            DepthAttachmentFormat = depthFormat
        };
        var info = new GraphicsPipelineCreateInfo
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            PNext = &rendering,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &assembly,
            PViewportState = &viewport,
            PRasterizationState = &rasterization,
            PMultisampleState = &samples,
            PDepthStencilState = &depth,
            PColorBlendState = &blend,
            PDynamicState = &dynamicState,
            Layout = overlay ? overlayLayout : layout,
            BasePipelineIndex = -1
        };
        Check(vk.CreateGraphicsPipelines(device, default, 1, &info, null, out var result),
            overlay ? "Create overlay pipeline" : "Create terrain pipeline");
        return result;
    }

    private ShaderModule CreateShaderModule(byte[] code)
    {
        fixed (byte* ptr = code)
        {
            var info = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)code.Length,
                PCode = (uint*)ptr
            };
            Check(vk.CreateShaderModule(device, &info, null, out var module), "Create shader module");
            return module;
        }
    }

    private static byte[] CompileShader(string filename, ShaderKind kind, string? palette = null)
    {
        using var stream = typeof(VulkanRenderer).Assembly.GetManifestResourceStream($"Voxelith.Shaders.{filename}")
            ?? throw new InvalidOperationException($"Missing shader {filename}.");
        using var reader = new StreamReader(stream);
        string shader = reader.ReadToEnd();
        if (palette != null)
            shader = shader.Replace("/* MATERIAL_PALETTE */", palette, StringComparison.Ordinal);
        return CompileSource(filename, kind, shader);
    }

    internal static byte[] CompileSource(string filename, ShaderKind kind, string shader)
    {
        byte[] source = Encoding.UTF8.GetBytes(shader);

        using var shaderc = Shaderc.GetApi();
        var compiler = shaderc.CompilerInitialize();
        if (compiler == null)
            throw new InvalidOperationException("Could not initialize shaderc.");

        try
        {
            fixed (byte* ptr = source)
            {
                var result = shaderc.CompileIntoSpv(compiler, ptr, (nuint)source.Length, kind, filename, "main", null);
                if (result == null)
                    throw new InvalidOperationException($"Could not compile {filename}.");
                try
                {
                    var status = shaderc.ResultGetCompilationStatus(result);
                    if (status != CompilationStatus.Success)
                    {
                        string? message = Marshal.PtrToStringUTF8((nint)shaderc.ResultGetErrorMessage(result));
                        throw new InvalidOperationException($"{filename}: {message ?? status.ToString()}");
                    }
                    return new ReadOnlySpan<byte>(shaderc.ResultGetBytes(result), checked((int)shaderc.ResultGetLength(result))).ToArray();
                }
                finally
                {
                    shaderc.ResultRelease(result);
                }
            }
        }
        finally
        {
            shaderc.CompilerRelease(compiler);
        }
    }
}
