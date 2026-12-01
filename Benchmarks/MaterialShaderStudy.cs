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
        int start = template.IndexOf("struct MaterialRecord", StringComparison.Ordinal);
        int end = template.IndexOf("/* END_MATERIAL_TABLE */", StringComparison.Ordinal);
        string records = template[start..end];
        template = template.Remove(start, end - start);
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
