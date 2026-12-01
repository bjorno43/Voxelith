using System.Numerics;

namespace Voxelith.World;

// Immutable, generator- and world-specific input to the pilot. Only scalar residuals cross into planning.
internal sealed class VolumeErrorSamples
{
    internal readonly record struct Sample(VolumeBrick Brick, float Error);
    private readonly Sample[] samples;
    private readonly WorldBounds bounds;
    private readonly float focalPixels;
    public int Threshold { get; }
    public const int SplitLimit = 32;
    // Sample table plus candidate list, stable ordering scratch and both small split sets.
    public long PlanningBytesEstimate => 1024L + samples.Length * 160L + SplitLimit * 128L;

    public VolumeErrorSamples(IEnumerable<Sample> samples, WorldBounds bounds, int threshold, int height, float fovY)
    {
        this.samples = samples.OrderBy(s => s.Brick.Level).ThenBy(s => s.Brick.Tile.X)
            .ThenBy(s => s.Brick.BrickY).ThenBy(s => s.Brick.Tile.Z).ToArray();
        this.bounds = bounds;
        Threshold = threshold;
        focalPixels = height / (2 * MathF.Tan(fovY / 2));
    }

    public bool Intersects(Cell edit) => samples.Any(s => VolumeBrick.At(SectionCoord.FromCell(edit), s.Brick.Level) == s.Brick);

    public HashSet<VolumeBrick> Select(SectionCoord focus, VolumeRootWindow window, IReadOnlySet<VolumeBrick>? previous)
    {
        Vector3 eye = focus.Origin.Position + new Vector3(Terrain.ChunkSize * .5f);
        var candidates = new List<(VolumeBrick Brick, float Pixels)>();
        foreach (var sample in samples)
        {
            var brick = sample.Brick;
            if (sample.Error <= 0 || !window.Contains(VolumeBrick.At(brick.First, VolumeLodSettings.ExtendedRootLevel))) continue;
            Vector3 low = brick.Origin.Position, high = low + new Vector3(brick.Size);
            low.Y = Math.Max(low.Y, bounds.MinY);
            high.Y = Math.Min(high.Y, bounds.MaxYExclusive);
            float distance = Vector3.Distance(eye, Vector3.Clamp(eye, low, high));
            float pixels = sample.Error * focalPixels / Math.Max(brick.Step, distance);
            if (pixels > Threshold * (previous?.Contains(brick) == true ? .75f : 1f))
                candidates.Add((brick, pixels));
        }

        var result = new HashSet<VolumeBrick>();
        // Stable ordering retains the canonical key order above for equal projected errors.
        foreach (var (brick, _) in candidates.OrderByDescending(c => c.Pixels))
        {
            int missing = 0;
            for (int l = brick.Level; l <= VolumeLodSettings.ExtendedRootLevel; l++)
                if (!result.Contains(VolumeBrick.At(brick.First, l))) missing++;
            if (result.Count + missing > SplitLimit) continue;
            for (int l = brick.Level; l <= VolumeLodSettings.ExtendedRootLevel; l++)
                result.Add(VolumeBrick.At(brick.First, l));
        }
        return result;
    }
}
