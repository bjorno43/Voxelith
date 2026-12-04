namespace Voxelith.Benchmarks;

// Measure signed brightness changes shared by nearby receivers in the final image.
// A track participates only if the independent geometry ray has the same result
// for the entire clip. This also keeps patch membership constant over time.
internal sealed class SunWavePatches(int[] pixels, int frames, int width)
{
    internal static readonly (int X, int Y, int Width, int Height, int Stride) Cliff = (1190, 350, 384, 216, 4);
    internal static readonly (int X, int Y, int Width, int Height, int Stride) Grass = (850, 850, 384, 216, 4);

    private readonly double[,] signals = new double[pixels.Length, frames];
    private readonly bool[] initial = new bool[pixels.Length];
    private readonly bool[] exclude = new bool[pixels.Length];

    internal void Exclude(int i) => exclude[i] = true;

    internal void Record(int i, int frame, bool visible, double signal)
    {
        if (frame == 0) initial[i] = visible;
        else if (visible != initial[i]) Exclude(i);
        signals[i, frame] = signal;
    }

    internal IEnumerable<object> Results()
    {
        if (pixels.Length == 0) yield break;
        foreach (int side in new[] { 16, 32 })
        {
            foreach (bool cliff in new[] { true, false })
            {
                var stable = Enumerable.Range(0, pixels.Length)
                    .Where(i => !exclude[i] && (pixels[i] / width < Cliff.Y + Cliff.Height) == cliff);
                var groups = stable.GroupBy(i => (X: pixels[i] % width / side, Y: pixels[i] / width / side));
                int patches = 0, receivers = 0;
                double travel = 0, backtrack = 0;
                var steps = new List<double>();
                foreach (var group in groups)
                {
                    var indices = group.ToArray();
                    // Samples are spaced four pixels apart. Reject less than 25% coverage.
                    if (indices.Length < side * side / 64) continue;
                    patches++;
                    receivers += indices.Length;
                    var curve = new double[frames];
                    foreach (int i in indices)
                        for (int j = 0; j < frames; j++) curve[j] += signals[i, j];
                    double variation = 0;
                    for (int j = 1; j < frames; j++)
                    {
                        double step = Math.Abs(curve[j] - curve[j - 1]) / indices.Length;
                        steps.Add(step);
                        variation += step;
                    }
                    travel += variation;
                    backtrack += Math.Max(0, variation - Math.Abs(curve[^1] - curve[0]) / indices.Length);
                }
                if (steps.Count == 0) continue;
                steps.Sort();
                yield return new { area = cliff ? "cliff" : "grass", side, patches, receivers,
                    steps = steps.Count, meanStep = travel / steps.Count, meanBacktrack = backtrack / steps.Count,
                    p99 = steps[(int)Math.Ceiling(.99 * steps.Count) - 1], maximum = steps[^1],
                    stepsAboveOnePercent = steps.Count(delta => delta > .01) };
            }
        }
    }
}
