using System.Numerics;
using System.Runtime.InteropServices;

namespace Voxelith.Graphics;

internal readonly record struct OverlayRect(float X, float Y, float Width, float Height, uint Color);

internal sealed class OverlayCanvas(int width, int height, bool centered = false, int capacity = 1024)
{
    private readonly List<OverlayRect> rectangles = new(capacity);
    public int Revision { get; private set; }
    public ReadOnlySpan<OverlayRect> Rectangles => CollectionsMarshal.AsSpan(rectangles);

    public (Vector2 Origin, float Scale) Layout(float framebufferWidth, float framebufferHeight)
    {
        float scale = MathF.Min(1, MathF.Min(framebufferWidth / (width + 12f), framebufferHeight / (height + 12f)));
        var origin = centered
            ? new Vector2((framebufferWidth - width * scale) / 2, (framebufferHeight - height * scale) / 2)
            : Vector2.Zero;
        return (origin, scale);
    }

    public void Clear()
    {
        rectangles.Clear();
        Revision++;
    }

    public void Rect(float x, float y, float width, float height, uint color) =>
        rectangles.Add(new(x, y, width, height, color));

    public void Text(string text, int x, int y, int scale, uint color)
    {
        foreach (char character in text)
        {
            ulong glyph = ProfilerFont.Glyph(character);
            for (int row = 0; row < 7; row++)
            {
                uint pixels = (uint)(glyph >> (row * 5)) & 31;
                for (int column = 0; column < 5;)
                {
                    if ((pixels & (16u >> column)) == 0) { column++; continue; }
                    int start = column++;
                    while (column < 5 && (pixels & (16u >> column)) != 0)
                        column++;
                    Rect(x + start * scale, y + row * scale, (column - start) * scale, scale, color);
                }
            }
            x += 6 * scale;
        }
    }
}
