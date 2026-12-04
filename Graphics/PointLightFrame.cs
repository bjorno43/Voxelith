using System.Numerics;
using Voxelith.World;

namespace Voxelith.Graphics;

internal readonly record struct GpuPointLight(Vector4 PositionAndInverseRangeSquared, Vector4 Radiance);

internal sealed class PointLightFrame(PointLights lights)
{
    internal const int MaxSelected = 64;
    internal const int BufferBytes = 32 + MaxSelected * 32;
    private readonly (float Score, int Id, GpuPointLight Light)[] best = new (float, int, GpuPointLight)[MaxSelected];
    private readonly HashSet<int> retained = new(MaxSelected);
    internal PointShadowMaps? Shadows { get; init; }
    internal TileLightGrid? Tiles { get; init; }
    internal SunStudyFrame? SunStudy { get; init; }
    internal Vector3 EyeFraction => eyeOffset;
    internal bool UseTiles { get; set; }
    internal void BuildTiles() => Tiles!.Build(lights);
    internal bool Stabilize { get; init; }
    internal int SelectedId(int index) => best[index].Id;
    internal void ResetSelection() => retained.Clear();

    internal void SetCamera(Vector3 eye, Vector3 direction, Matrix4x4 projection)
    {
        var origin = new Cell((int)MathF.Floor(eye.X), (int)MathF.Floor(eye.Y), (int)MathF.Floor(eye.Z));
        var fraction = eye - origin.Position;
        var view = Matrix4x4.CreateLookAt(fraction, fraction + direction, Vector3.UnitY);
        SetView(origin, fraction, view * projection);
        Tiles?.SetView(origin, fraction, view, projection);
    }

    internal bool Enabled { get; set; } = true;
    internal float Ambient { get; set; } = .055f;
    internal int Limit { get; set; } = 32;
    internal Cell Origin { get; private set; }
    private Vector3 eyeOffset;
    private TerrainFrustum frustum;
    internal int Relevant { get; private set; }

    internal void SetView(Cell origin, Vector3 eyeFraction, Matrix4x4 relativeViewProjection)
    {
        Origin = origin;
        eyeOffset = eyeFraction;
        frustum = TerrainFrustum.From(relativeViewProjection);
    }

    internal int Select(Span<GpuPointLight> output)
    {
        if (Limit is < 1 or > MaxSelected || !(Ambient is >= 0 and <= 1) || output.Length < Limit)
            throw new ArgumentOutOfRangeException(nameof(Limit));
        int count = 0;
        Relevant = 0;
        var entries = lights.GetEnumerator();
        while (entries.MoveNext())
        {
            var (id, light) = entries.Current;
            var p = light.RelativeTo(Origin);
            var extent = new Vector3(light.Range);
            float peak = Math.Max(light.Color.X, Math.Max(light.Color.Y, light.Color.Z)) * light.Intensity;
            if (peak == 0 || !frustum.Intersects(new(p - extent, 1), new(p + extent, 1))) continue;
            Relevant++;
            float r2 = light.Range * light.Range;
            float score = peak / (1 + Vector3.DistanceSquared(p, eyeOffset) / r2);
            if (Stabilize && retained.Contains(id)) score *= 1.12f;
            int at = count;
            while (at > 0 && (best[at - 1].Score < score || best[at - 1].Score == score && best[at - 1].Id > id))
                at--;
            if (at == Limit) continue;
            if (count < Limit) count++;
            best.AsSpan(at, count - at - 1).CopyTo(best.AsSpan(at + 1));
            best[at] = (score, id, new(new(p, 1 / r2), new(light.Color * light.Intensity, 0)));
        }
        for (int i = 0; i < count; i++) output[i] = best[i].Light;
        if (Stabilize)
        {
            retained.Clear();
            for (int i = 0; i < count; i++) retained.Add(best[i].Id);
        }
        return count;
    }
}
