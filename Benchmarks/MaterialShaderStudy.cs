using System.Text;
using Silk.NET.Shaderc;
using Voxelith.Graphics;

namespace Voxelith.Benchmarks;

internal static class MaterialShaderStudy
{
    public static void Run()
    {
        const string filename = "terrain.frag.glsl";
        using var resource = typeof(MaterialShaderStudy).Assembly.GetManifestResourceStream("Voxelith.Shaders." + filename)
            ?? throw new InvalidDataException(filename);
        using var reader = new StreamReader(resource);
        string template = reader.ReadToEnd();
        template = Replace(template, "(faceSurface >> 3) & 255u", "(faceSurface >> 3) & 0xffffffu");
        template = Replace(template, "faceSurface >> 11", "(faceSurface >> 27) & 15u");
        const string records = """
            struct MaterialRecord { vec4 top; vec4 side; vec4 bottom; };
            layout(std430, set=0, binding=0) readonly buffer Materials { MaterialRecord rows[]; };
            vec4 materialColor(uint slot, uint face) {
                if (face == 2u) return rows[slot].top;
                if (face == 3u) return rows[slot].bottom;
                return rows[slot].side;
            }
            """;
        int Compile(string palette) => VulkanRenderer.CompileSource(filename, ShaderKind.FragmentShader,
            Replace(template, "/* MATERIAL_PALETTE */", "const float worldHeight = 64.0;\n" + palette)).Length;
        int tableBytes = Compile(records);
        foreach (int slots in new[] { 8, 256, 4096 })
        {
            // Distinct constant colors. One return per case is the simplest current palette shape.
            var cases = new StringBuilder("vec4 materialColor(uint slot, uint face) { switch(slot) {\n");
            for (int i = 0; i < slots; i++)
                cases.AppendLine(FormattableString.Invariant($"case {i}u: return vec4({i % 251}.0/251.0, {i / 251}.0/251.0, 0.25, 0.0);"));
            cases.Append("default: return vec4(1,0,1,0); } }");
            int switchBytes = Compile(cases.ToString());
            Console.WriteLine($"GLSL {slots} slots: SPIR-V switch/SSBO {switchBytes}/{tableBytes} B, std430 table {slots * 48} B");
        }
    }

    private static string Replace(string source, string anchor, string value)
    {
        if (!source.Contains(anchor, StringComparison.Ordinal)) throw new InvalidDataException("Shader fixture changed: " + anchor);
        return source.Replace(anchor, value, StringComparison.Ordinal);
    }
}
