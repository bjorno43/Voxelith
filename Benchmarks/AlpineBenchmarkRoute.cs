using System.Diagnostics;
using System.Numerics;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class AlpineBenchmarkRoute
{
    public static readonly Vector3 Start = DemoWorlds.AlpineSpawn;
    public static readonly Vector3 End = new(67, 53, -348);
    public static readonly Vector3 Direction = Vector3.Normalize(new Vector3(-.18f, -.50f, -1));
    private static readonly Vector3 Ridge = new(142, 61, -132);
    private readonly List<double> editLatencyMs = [];
    private Cell target;
    private MaterialHandle original, expected;
    private int face;
    private bool meshReady;
    private long editStarted;

    public IReadOnlyList<double> EditLatencyMs => editLatencyMs;

    public static Vector3 Eye(float progress) => progress <= .5f ? Vector3.Lerp(Start, Ridge, progress * 2) :
        Vector3.Lerp(Ridge, End, progress * 2 - 1);

    public void TryEdit(Terrain terrain, TerrainStreamer streamer, double elapsed)
    {
        int sample = editLatencyMs.Count;
        if (editStarted != 0 || sample == 4 || elapsed < .25 + .35 * sample || elapsed >= 1.85)
            return;
        if (sample == 0)
        {
            var hit = terrain.Cast(Start, Direction, 150);
            if (hit?.Previous is not Cell previous)
                throw new InvalidOperationException("Alpine benchmark camera did not find an editable surface.");
            target = hit.Value.Hit;
            original = terrain.Get(target);
            face = Enumerable.Range(0, Mesher.DirectionCount).Single(i => target + Mesher.FaceNormal(i) == previous);
        }

        expected = sample % 2 == 0 ? DemoMaterials.Marker : original;
        editStarted = Stopwatch.GetTimestamp();
        meshReady = false;
        if (!streamer.Edit(target, expected))
            throw new InvalidOperationException("Could not apply an alpine benchmark edit.");
    }

    public void ObserveMesh(ChunkCoord coord, Vertex[] vertices)
    {
        if (editStarted == 0 || coord != ChunkCoord.FromCell(target))
            return;
        var center = (target.Position - coord.Origin.Position) + new Vector3(.5f) + Mesher.FaceNormal(face).Position * .5f;
        uint surface = Vertex.Pack(expected, face);
        for (int i = 0; i < vertices.Length; i += 6)
        {
            if (vertices[i].Surface != surface)
                continue;
            var lo = vertices[i].Position;
            var hi = lo;
            for (int j = 1; j < 6; j++)
            {
                lo = Vector3.Min(lo, vertices[i + j].Position);
                hi = Vector3.Max(hi, vertices[i + j].Position);
            }
            if (center.X >= lo.X && center.X <= hi.X && center.Y >= lo.Y && center.Y <= hi.Y &&
                center.Z >= lo.Z && center.Z <= hi.Z)
            {
                meshReady = true;
                return;
            }
        }
    }

    public void Presented(LodStreamer lod)
    {
        if (editStarted == 0 || !meshReady || !lod.VisibleChunks.Contains(ChunkCoord.FromCell(target)))
            return;
        editLatencyMs.Add(Stopwatch.GetElapsedTime(editStarted).TotalMilliseconds);
        editStarted = 0;
    }
}
