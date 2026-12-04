using System.Numerics;

namespace Voxelith.World;

// Time of day in hours. The owner supplies elapsed real seconds (or a deterministic simulation step).
internal sealed class WorldTime
{
    private double hours, daySeconds = 120, rate = 1;
    public double Hours
    {
        get => hours;
        set => hours = double.IsFinite(value) ? ((value % 24) + 24) % 24 : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public double DaySeconds
    {
        get => daySeconds;
        set => daySeconds = double.IsFinite(value) && value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public double Rate
    {
        get => rate;
        set => rate = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public bool Paused { get; set; }
    public void Advance(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!Paused && Rate > 0) Hours += ((seconds * Rate) % DaySeconds) / DaySeconds * 24;
    }
}

internal readonly record struct DirectionalLight
{
    public Vector3 TowardSource { get; }
    public Vector3 Color { get; }
    public float Intensity { get; }
    public DirectionalLight(Vector3 towardSource, Vector3 color, float intensity)
    {
        float length = towardSource.Length();
        if (!float.IsFinite(length) || length < 1e-6f || !float.IsFinite(intensity) || intensity < 0 ||
            !(color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 && color.Z is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(towardSource));
        TowardSource = towardSource / length;
        Color = color;
        Intensity = intensity;
    }
}
