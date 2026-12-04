using System.Globalization;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed record SunStudyOptions(bool Play, bool Hut, int Count, int Side, int Distance, int Width, int Height,
    bool Quality, bool Verify, bool Combo, bool Reference, string? Output, WorldTime Clock)
{
    internal static SunStudyOptions? Parse(string[] args)
    {
        bool play = args[0] == "--sun-demo";
        if (args.Length < 2) return null;
        bool flatControl = !play && args[1] == "flat" && args[^1] == "temporal";
        if (!flatControl && args[1] is not ("alpine" or "hut")) return null;
        int count = 2, side = 512, distance = 128, width = 1280, height = 720;
        bool quality = false, verify = false, combo = play, reference = false;
        string? output = null;
        var clock = new WorldTime { Hours = 8, DaySeconds = 120 };
        if (play)
        {
            if ((args.Length & 1) != 0) return null;
            for (int i = 2; i < args.Length; i += 2)
            {
                if (!double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v)) return null;
                switch (args[i])
                {
                    case "--hour": clock.Hours = v; break;
                    case "--day-seconds" when v is >= 1 and <= 86400: clock.DaySeconds = v; break;
                    case "--cascades" when v == (int)v: count = (int)v; break;
                    case "--sun-size" when v == (int)v: side = (int)v; break;
                    case "--sun-distance" when v == (int)v: distance = (int)v; break;
                    default: return null;
                }
            }
        }
        else
        {
            if (args is not [_, _, "1080" or "1420" or "probe", var profile, var pixels, var radius, var folder, var route] ||
                route is not ("timing" or "combo" or "quality" or "verify" or "temporal" or "temporal-lit" or "wave" or "wave-late") || !int.TryParse(pixels, out side) || !int.TryParse(radius, out distance)) return null;
            reference = profile == "reference";
            if (profile is "direct" or "reference") count = 0;
            else if (!int.TryParse(profile, out count)) return null;
            (width, height) = args[2] switch { "1080" => (1920, 1080), "1420" => (3440, 1420), _ => (640, 360) };
            bool wave = route is "wave" or "wave-late";
            if (wave && (args[1] != "alpine" || args[2] != "1420" || count != 2 || distance != 128)) return null;
            quality = wave || route is "quality" or "temporal" or "temporal-lit";
            if (quality && (count == 0 || !wave && route != "temporal-lit" && args[2] != "probe")) return null;
            if (route is "temporal" or "temporal-lit" && (count != 2 || distance != 128 || args[1] == "hut")) return null;
            verify = quality || route == "verify";
            combo = wave || route is "combo" or "verify" or "temporal-lit";
            output = folder;
        }
        if (count is < 0 or > 4 || side is not (256 or 512 or 1024) || distance is < 32 or > 256) return null;
        if (output != null) Directory.CreateDirectory(output);
        return new(play, args[1] == "hut", count, side, distance, width, height, quality, verify, combo, reference, output, clock);
    }
}
