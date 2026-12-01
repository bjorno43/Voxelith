using System.Numerics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class VolumeGainViews(Terrain terrain, bool enabled)
{
    private const int Width = 320, Height = 180;
    private readonly Dictionary<(VolumeBrick, int), bool[]> references = [];

    public int[][]? Compare(VolumeBrick b, Func<Cell, bool> solid)
    {
        if (!enabled) return null;
        var result = new int[2][];
        var low = b.Origin with { Y = Math.Max(b.Origin.Y, terrain.Bounds.MinY) };
        var high = new Cell(b.Origin.X + b.Size, Math.Min(b.Origin.Y + b.Size, terrain.Bounds.MaxYExclusive), b.Origin.Z + b.Size);
        var middle = (low.Position + high.Position) * .5f;
        for (int view = 0; view < 2; view++)
        {
            var eye = middle + b.Size * (view == 0 ? new Vector3(.35f, .43f, -1.32f) : new Vector3(-1.25f, .22f, .6f));
            var forward = Vector3.Normalize(middle - eye);
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            var up = Vector3.Cross(right, forward);
            float scale = MathF.Tan(VolumeQualityStudy.FovY / 2) / Height;
            bool[] Mask(Func<Cell, bool> occupied)
            {
                var mask = new bool[Width * Height];
                for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    mask[y * Width + x] = VolumeQualityReference.Trace(eye, forward + right * ((2 * x + 1 - Width) * scale) +
                        up * ((Height - 2 * y - 1) * scale), low, high, occupied);
                return mask;
            }
            if (!references.TryGetValue((b, view), out var truth))
            {
                var sections = new Dictionary<SectionCoord, SectionData>();
                truth = Mask(p =>
                {
                    var c = SectionCoord.FromCell(p);
                    if (!sections.TryGetValue(c, out var data)) sections.Add(c, data = terrain.GenerateSection(c));
                    return data.Get(SectionCoord.Index(p)) != 0;
                });
                references.Add((b, view), truth);
            }
            var selected = Mask(solid);
            int missed = 0, extra = 0;
            for (int i = 0; i < truth.Length; i++)
                if (truth[i] != selected[i])
                {
                    if (truth[i]) missed++; else extra++;
                }
            result[view] = [missed, extra];
        }
        return result;
    }
}
