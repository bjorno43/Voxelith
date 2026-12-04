using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class ClusterExperiment
{
    internal static readonly VolumeLodSettings Coverage = new(2048, 512, VolumeLodStreamer.JobLimit);

    internal static int Run(string[] args, VoxelAo? ao)
    {
        if (args.Length < 6 || args[1] is not ("settlement" or "alpine" or "vertical") ||
            args[2] is not ("1080" or "1420") || !int.TryParse(args[3], out int count) || count is not (128 or 512) ||
            args[4] is not ("mixed" or "overlap" or "sparse")) return 2;
        var (w, h, factor) = args[2] == "1080" ? (1920, 1080, 4) : (3440, 1420, 5);
        var world = args[1]; var fixture = args[4]; var dir = args[5];
        if (args[0] == "--cluster-capture" && args.Length == 6 && ao == null)
            return OpenLightRoute.Run(world, w / factor, h / factor, count, 32, "receivers", dir, null, extended: true, fixture: fixture);
        if (args[0] == "--cluster-replay" && args.Length == 7 && ao == null)
            return ClusterReplay.Run(world, w, h, count, fixture, dir, args[6]);
        if (args[0] != "--cluster-route" || args.Length != 12 || !int.TryParse(args[6], out int slices) ||
            slices is not (4 or 8 or 16 or 32) || args[7] is not ("linear" or "log") || args[8] is not ("camera" or "local") ||
            args[9] is not ("packed" or "bits") || !int.TryParse(args[10], out int cap) || cap is not (32 or 64) ||
            args[11] is not ("timing" or "quality" or "quality-cpu" or "verify" or "fragment")) return 2;
        bool probe = args[11].StartsWith("quality");
        if (probe && ao != null) return 2;
        var grid = new TileLightGrid(w, h, 32, cap, new(slices, args[7] == "log", args[8] == "local", args[9] == "packed", .1f, Coverage.FarClip));
        return OpenLightRoute.Run(world, probe ? w / factor : w, probe ? h / factor : h, count, cap,
            args[11] == "timing" ? "stable" : args[11], dir, ao, grid, true, fixture);
    }
}
