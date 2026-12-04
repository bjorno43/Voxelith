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
#if VOXEL_AO_PILOT
    internal static bool StudyAoFade { get; set; }
    internal static float? StudyAoStrength { get; set; }
#endif
    private readonly VoxelAo? ao;
    public Vector3 AoEye { get; set; }
    public float AoStrength { get; set; }
    public int AoRadius { get; set; }
    private byte[]? vertexCode;
    private byte[]? fragmentCode;
    private const ShaderStageFlags DrawStages = ShaderStageFlags.VertexBit;

    private void CreatePipeline(Format colorFormat)
    {
        var push = new PushConstantRange(DrawStages, 0, ao == null ? (uint)(sizeof(Matrix4x4) + sizeof(Cell)) : 112u);
        var materialsLayout = materialSetLayout;
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1, PSetLayouts = &materialsLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push
        };
        Check(vk.CreatePipelineLayout(device, &layoutInfo, null, out layout), "Create pipeline layout");

        string palette = (textured ? "#define TEXTURED_TERRAIN 1\n" : "") +
            FormattableString.Invariant($"const float worldHeight = {terrainHeight}.0;\n");
        pipeline = CreateGraphicsPipeline(colorFormat, vertexCode ??= CompileShader(
            SharedTerrain ? "terrain-batched.vert.glsl" : "terrain.vert.glsl", ShaderKind.VertexShader),
            fragmentCode ??= CompileShader("terrain.frag.glsl", ShaderKind.FragmentShader, palette), overlay: false);
        if (lighting != null)
            lightPipeline = CreateGraphicsPipeline(colorFormat, vertexCode,
                lightFragment ??= CompileShader("terrain.frag.glsl", ShaderKind.FragmentShader, palette + "#define POINT_LIGHTS 1\n"),
                overlay: false);
        if (sunImage.Handle != 0)
            sunDepth = CreateGraphicsPipeline(colorFormat, sunDepthCode ??= CompileShader("sun-depth.vert.glsl",
                ShaderKind.VertexShader, ao == null ? "" : "#define PACKED_AO 1\n"), null, false);
        if (lighting?.Tiles is { } tiles)
            tilePipeline = CreateGraphicsPipeline(colorFormat, vertexCode,
                tileFragment ??= CompileShader("terrain.frag.glsl", ShaderKind.FragmentShader,
                    palette + $"#define POINT_LIGHTS 1\n#define TILE_SIZE {tiles.Size}\n" +
                    (tiles.Clusters is { } clusters ? $"#define CLUSTER_SLICES {clusters.Config.Slices}\n" +
                        (clusters.Config.Packed ? "#define PACKED_INDICES 1\n" : "") : "")), overlay: false);
    }

    private Pipeline CreateGraphicsPipeline(Format colorFormat, byte[] vertexSpirv, byte[]? fragmentSpirv, bool overlay)
    {
        ShaderModule vertex = default;
        ShaderModule fragment = default;
        try
        {
            vertex = CreateShaderModule(vertexSpirv);
            if (fragmentSpirv != null) fragment = CreateShaderModule(fragmentSpirv);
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
            return CreateGraphicsPipeline(colorFormat, stages, overlay, depthOnly: fragmentSpirv == null);
        }
        finally
        {
            if (vertex.Handle != 0)
                vk.DestroyShaderModule(device, vertex, null);
            if (fragment.Handle != 0)
                vk.DestroyShaderModule(device, fragment, null);
        }
    }

    private Pipeline CreateGraphicsPipeline(Format colorFormat, PipelineShaderStageCreateInfo* stages, bool overlay, bool depthOnly = false)
    {
        var bindings = stackalloc VertexInputBindingDescription[2];
        bindings[0] = new VertexInputBindingDescription(0, (uint)sizeof(Vertex), VertexInputRate.Vertex);
        bindings[1] = new VertexInputBindingDescription(1, (uint)sizeof(TerrainCandidate), VertexInputRate.Instance);
        var attributes = stackalloc VertexInputAttributeDescription[3];
        attributes[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
#if VOXEL_AO_PILOT
        if (!overlay && StudyAoStrength.HasValue)
            attributes[0].Format = Format.R32G32B32Sint;
#endif
        if (!overlay && ao != null) attributes[0].Format = Format.R32G32B32Sint;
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
            VertexBindingDescriptionCount = !depthOnly && !overlay && SharedTerrain ? 2u : 1u,
            PVertexBindingDescriptions = bindings,
            VertexAttributeDescriptionCount = depthOnly ? 1u : !overlay && SharedTerrain ? 3u : 2u,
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
            AttachmentCount = depthOnly ? 0u : 1u,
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
            ColorAttachmentCount = depthOnly ? 0u : 1u,
            PColorAttachmentFormats = &colorFormat,
            DepthAttachmentFormat = depthOnly ? Format.D32Sfloat : depthFormat
        };
        var info = new GraphicsPipelineCreateInfo
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            PNext = &rendering,
            StageCount = depthOnly ? 1u : 2u,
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

    private byte[] CompileShader(string filename, ShaderKind kind, string? palette = null)
    {
        using var stream = typeof(VulkanRenderer).Assembly.GetManifestResourceStream($"Voxelith.Shaders.{filename}")
            ?? throw new InvalidOperationException($"Missing shader {filename}.");
        using var reader = new StreamReader(stream);
        string shader = reader.ReadToEnd();
#if VOXEL_AO_PILOT
        if (StudyAoStrength is float strength && filename is ("terrain.vert.glsl" or "terrain-batched.vert.glsl" or "terrain.frag.glsl"))
            shader = shader.Insert(shader.IndexOf('\n') + 1,
                "#define VOXEL_AO_STRENGTH " + strength.ToString("R", CultureInfo.InvariantCulture) + "\n" +
                (StudyAoFade ? "#define VOXEL_AO_FADE 1\n" : ""));
#endif
        if (ao != null && filename is ("terrain.vert.glsl" or "terrain-batched.vert.glsl" or "terrain.frag.glsl"))
            shader = shader.Insert(shader.IndexOf('\n') + 1,
                "#define VOXEL_AO_STRENGTH 1\n#define VOXEL_AO_FADE 1\n#define VOXEL_AO_RANGE 1\n");
        if (filename == "terrain.frag.glsl" && lighting?.Sun is { } sun && palette?.Contains("#define POINT_LIGHTS") == true)
        {
            using var streamSun = typeof(VulkanRenderer).Assembly.GetManifestResourceStream("Voxelith.Shaders.sun-light.glsl")!;
            using var sunSource = new StreamReader(streamSun);
            palette += $"#define DIRECTIONAL_SUN 1\n#define SUN_COUNT {sun.Cascades.Length}\n#define SUN_FILTER {(int)sun.Filter}\n";
            if (sun.ProbeVisibility) palette += "#define SUN_VISIBILITY_PROBE 1\n";
            shader = shader.Replace("/* SUN_LIGHT */", sunSource.ReadToEnd(), StringComparison.Ordinal);
        }
        if (palette != null)
            shader = shader.Replace("/* MATERIAL_PALETTE */", palette, StringComparison.Ordinal);
        if (lighting?.Shadows != null && filename is "terrain.frag.glsl" or "shadow-depth.vert.glsl")
        {
            using var axes = typeof(VulkanRenderer).Assembly.GetManifestResourceStream("Voxelith.Shaders.shadow-axes.glsl")!;
            using var source = new StreamReader(axes);
            shader = shader.Replace("/* SHADOW_AXES */", source.ReadToEnd(), StringComparison.Ordinal);
        }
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
