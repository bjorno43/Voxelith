using Voxelith.Graphics;
using System.Numerics;

namespace Voxelith.Demo;

internal enum SettingsAction { None, ToggleVSync, Close }

internal sealed class SettingsMenu
{
    public OverlayCanvas Canvas { get; } = new(400, 206, centered: true);
    private readonly record struct HitBox(int X, int Y, int Width, int Height)
    {
        public bool Contains(Vector2 point) => point.X >= X && point.X < X + Width &&
            point.Y >= Y && point.Y < Y + Height;
    }

    private static readonly HitBox VSyncRow = new(20, 66, 360, 64);
    private static readonly HitBox CloseButton = new(262, 149, 118, 37);
    private bool? shownVSync;
    private bool shownSaveError, shownUncappedAvailable;

    public SettingsAction Hit(Vector2 pixels, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return SettingsAction.None;
        var (origin, scale) = Canvas.Layout(width, height);
        var point = (pixels - origin) / scale;
        if (VSyncRow.Contains(point))
            return SettingsAction.ToggleVSync;
        return CloseButton.Contains(point) ? SettingsAction.Close : SettingsAction.None;
    }

    public void Update(bool vsync, bool saveError, bool uncappedAvailable)
    {
        if (shownVSync == vsync && shownSaveError == saveError && shownUncappedAvailable == uncappedAvailable)
            return;
        shownVSync = vsync;
        shownSaveError = saveError;
        shownUncappedAvailable = uncappedAvailable;

        const uint light = 0xFFF4EEE7, accent = 0xFFB3E582, muted = 0xFFCCBEB0;
        Canvas.Clear();
        Canvas.Rect(4, 5, 400, 206, 0x750A0603);
        Canvas.Rect(0, 0, 400, 206, 0xFC201913);
        Canvas.Rect(0, 0, 400, 2, accent);
        Canvas.Text("SETTINGS", 20, 22, 3, light);
        Canvas.Rect(20, 54, 360, 1, 0xFF473629);

        Canvas.Rect(VSyncRow.X, VSyncRow.Y, VSyncRow.Width, VSyncRow.Height, 0xFF3F3024);
        Canvas.Text("VSYNC", 33, 80, 2, light);
        string detail = vsync ? "SYNC TO DISPLAY REFRESH" : uncappedAvailable ? "UNCAPPED RENDERING" : "FIFO REQUIRED BY DISPLAY";
        Canvas.Text(detail, 33, 105, 1, muted);
        Canvas.Rect(288, 83, 78, 29, vsync ? 0xFF4B5934 : 0xFF231A15);
        Canvas.Text(vsync ? "ON" : "OFF", vsync ? 316 : 310, 90, 2, vsync ? accent : light);

        Canvas.Rect(CloseButton.X, CloseButton.Y, CloseButton.Width, CloseButton.Height, 0xFF49392D);
        Canvas.Text("CLOSE", 291, 160, 2, light);
        Canvas.Text(saveError ? "SETTING COULD NOT BE SAVED" : "ENTER TO TOGGLE / ESC TO CLOSE",
            20, 164, 1, saveError ? 0xFF929BFF : muted);
    }
}
