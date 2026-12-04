using System.Globalization;
using Silk.NET.Input;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

// Configuration and clock belong to the open demo session. Only the derived light enters the renderer.
internal sealed class WorldDaylight
{
    internal WorldTime Clock { get; } = new() { Hours = 8 };
    internal int Cascades { get; private set; } = 2;
    internal int Size { get; private set; } = 1024;
    internal int Distance { get; private set; } = 128;
    internal SunShadowFilter Filter { get; private set; } = SunShadowFilter.Voxel;
    private float azimuth;

    internal static WorldDaylight? Parse(ref string[] args)
    {
        if (!args.Contains("--sun")) return null;
        var day = new WorldDaylight();
        var remaining = new List<string>();
        var seen = new HashSet<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (key is not ("--sun" or "--time-paused" or "--hour" or "--day-seconds" or "--time-rate" or "--cascades" or "--sun-size" or "--sun-distance" or "--sun-filter"))
            { remaining.Add(key); continue; }
            if (!seen.Add(key)) throw new ArgumentException($"Duplicate option {key}.");
            if (key == "--sun") continue;
            if (key == "--time-paused") { day.Clock.Paused = true; continue; }
            if (key == "--sun-filter")
            {
                if (++i == args.Length) throw new ArgumentException("Missing sun filter.");
                day.Filter = SunShadowMaps.ParseFilter(args[i]);
                continue;
            }
            if (++i == args.Length || !double.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
                throw new ArgumentException($"{key} requires a finite number.");
            switch (key)
            {
                case "--hour": day.Clock.Hours = v; break;
                case "--day-seconds" when v is >= 1 and <= 86400: day.Clock.DaySeconds = v; break;
                case "--time-rate" when v is >= 0 and <= 64: day.Clock.Rate = v; break;
                case "--cascades" when v is >= 0 and <= 4 && v == (int)v: day.Cascades = (int)v; break;
                case "--sun-size" when v is 256 or 512 or 1024: day.Size = (int)v; break;
                case "--sun-distance" when v is >= 32 and <= 256 && v == (int)v: day.Distance = (int)v; break;
                default: throw new ArgumentException($"Unsupported value for {key}: {args[i]}.");
            }
        }
        args = remaining.ToArray();
        return day;
    }

    internal void Update(PointLightFrame frame, double seconds)
    {
        Clock.Advance(seconds);
        var day = SolarDay.At(Clock.Hours, azimuth);
        frame.Sun!.Light = day.Sun;
        frame.Sun.Sky = day.Sky;
        frame.Ambient = day.Ambient;
    }

    internal bool Handle(Key key, PointLightFrame frame)
    {
        switch (key)
        {
            case Key.P: Clock.Paused = !Clock.Paused; break;
            case Key.Comma: Clock.Hours--; break;
            case Key.Period: Clock.Hours++; break;
            case Key.Minus: Clock.Rate /= 2; break;
            case Key.Equal: Clock.Rate = Clock.Rate == 0 ? .125 : Math.Min(Clock.Rate * 2, 64); break;
            case Key.U: azimuth -= MathF.PI / 12; break;
            case Key.I: azimuth += MathF.PI / 12; break;
            case Key.Y: frame.Sun!.Cast = !frame.Sun.Cast; break;
            default: return false;
        }
        Update(frame, 0);
        return true;
    }

    internal string Status(PointLightFrame frame)
    {
        var sun = frame.Sun!;
        string shadows = sun switch
        {
            _ when !frame.Enabled => "reference",
            { DeviceError: not null } => "unavailable",
            { Cast: false } or { Cascades.Length: 0 } => "off",
            { Overflows: > 0 } => "caster limit",
            { Light.Intensity: 0 } => "night",
            _ => $"{Cascades}x{Size}/{Distance} {Filter}"
        };
        return $"{TimeSpan.FromHours(Clock.Hours):hh\\:mm} {(Clock.Paused ? "paused" : $"{Clock.Rate:g}x")} | Y sun shadows {shadows}";
    }
}
