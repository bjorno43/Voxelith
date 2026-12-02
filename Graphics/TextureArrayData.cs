using System.Buffers.Binary;
using System.Numerics;
using Voxelith.World;

namespace Voxelith.Graphics;

internal static class TextureOptions
{
    public static bool? Enabled { get; private set; }
    public static int Anisotropy { get; private set; } = 4;
    public static string? Directory { get; private set; }

    public static void Configure(ref string[] args)
    {
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (key is not ("--textures" or "--anisotropy" or "--texture-dir")) { rest.Add(key); continue; }
            if (++i == args.Length || args[i].StartsWith("--")) throw new ArgumentException($"Missing value for {key}.");
            switch (key)
            {
                case "--textures":
                    Enabled = args[i] switch
                    {
                        "on" => true,
                        "off" => false,
                        _ => throw new ArgumentException("--textures requires on or off.")
                    }; break;
                case "--texture-dir": Directory = Path.GetFullPath(args[i]); break;
                default:
                    if (!int.TryParse(args[i], out int a) || a is < 1 or > 16)
                        throw new ArgumentException("--anisotropy requires an integer from 1 through 16.");
                    Anisotropy = a;
                    break;
            }
        }
        args = rest.ToArray();
    }
}

internal sealed class TextureArrayData
{
    internal const int Side = 32, Levels = 6, LayerBytes = (Side * Side * 4 - 1) / 3 * 4;
    internal const uint NoTexture = uint.MaxValue;
    internal readonly List<byte[]> Layers = [];
    internal readonly Dictionary<string, uint> ByKey = new(StringComparer.Ordinal);
    internal readonly List<string> Missing = [];

    internal TextureArrayData(MaterialRegistry registry, uint layerLimit, string? directory)
    {
        if (layerLimit < 1) throw new NotSupportedException("No texture array layers available.");
        Layers.Add(Mips(MissingTile()));
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ref readonly var e in registry.Entries)
            if (e.Definition.Textures is { } faces)
                for (int i = 0; i < 6; i++)
                    if (faces[i] is { } key) keys.Add(key);
        foreach (string key in keys)
        {
            using var stream = Open(key, directory);
            if (stream == null) { Missing.Add(key); ByKey.Add(key, 0); continue; }
            if (Layers.Count >= layerLimit) throw new NotSupportedException($"Texture array exceeds {layerLimit} device layers.");
            ByKey.Add(key, (uint)Layers.Count);
            Layers.Add(Mips(ReadTile(stream, key)));
        }
    }

    internal uint Layer(string? key) => key == null ? NoTexture : ByKey[key];

    private static Stream? Open(string key, string? directory)
    {
        if (directory != null)
        {
            // Registry validation excludes dots, empty segments and absolute paths.
            string path = Path.Combine(directory, key.Replace(':', '/') + ".tga");
            if (File.Exists(path)) return File.OpenRead(path);
        }
        return typeof(TextureArrayData).Assembly.GetManifestResourceStream(key);
    }

    private static byte[] ReadTile(Stream stream, string key)
    {
        Span<byte> h = stackalloc byte[18];
        stream.ReadExactly(h);
        if (h[1] != 0 || h[2] != 2 || h[16] != 24 || (h[17] & ~0x30) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(h[12..]) != Side || BinaryPrimitives.ReadUInt16LittleEndian(h[14..]) != Side)
            throw new InvalidDataException($"{key}: expected an uncompressed {Side}x{Side} opaque 24-bit TGA.");
        stream.ReadExactly(new byte[h[0]]);
        byte[] bgr = new byte[Side * Side * 3], rgb = new byte[bgr.Length];
        stream.ReadExactly(bgr);
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                int sx = (h[17] & 16) != 0 ? Side - 1 - x : x, sy = (h[17] & 32) == 0 ? Side - 1 - y : y;
                int i = 3 * (sy * Side + sx), j = 3 * (y * Side + x);
                (rgb[j], rgb[j + 1], rgb[j + 2]) = (bgr[i + 2], bgr[i + 1], bgr[i]);
            }
        return rgb;
    }

    private static byte[] MissingTile()
    {
        var rgb = new byte[Side * Side * 3];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
                if (((x + y) & 15) < 8) { int i = 3 * (y * Side + x); rgb[i] = 255; rgb[i + 1] = 196; }
        return rgb;
    }

    internal static byte[] Mips(byte[] rgb)
    {
        var linear = new Vector3[Side * Side];
        static float Decode(byte b) { float s = b / 255f; return s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f); }
        static byte Encode(float l) => (byte)Math.Clamp(MathF.Round(255 * (l <= .0031308f ? 12.92f * l : 1.055f * MathF.Pow(l, 1 / 2.4f) - .055f)), 0, 255);
        for (int i = 0; i < linear.Length; i++)
            linear[i] = new(Decode(rgb[3 * i]), Decode(rgb[3 * i + 1]), Decode(rgb[3 * i + 2]));
        var bytes = new byte[LayerBytes];
        int offset = 0;
        for (int size = Side; size > 0; size /= 2)
        {
            for (int i = 0; i < size * size; i++)
            {
                var c = linear[i];
                bytes[offset++] = Encode(c.X); bytes[offset++] = Encode(c.Y); bytes[offset++] = Encode(c.Z); bytes[offset++] = 255;
            }
            for (int y = 0; y < size / 2; y++)
                for (int x = 0; x < size / 2; x++)
                {
                    int a = 2 * (y * size + x);
                    linear[y * (size / 2) + x] = .25f * (linear[a] + linear[a + 1] + linear[a + size] + linear[a + size + 1]);
                }
        }
        return bytes;
    }
}
