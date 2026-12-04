using System.Numerics;
using Silk.NET.Maths;

namespace Voxelith.World;

internal readonly record struct PointLight(Vector3D<double> Position, Vector3 Color, float Intensity, float Range)
{
    internal bool CastsShadow { get; init; }

    internal void Validate()
    {
        static bool Coordinate(double v) => v >= int.MinValue && v <= int.MaxValue;
        if (!Coordinate(Position.X) || !Coordinate(Position.Y) || !Coordinate(Position.Z) ||
            !(Color.X is >= 0 and <= 1 && Color.Y is >= 0 and <= 1 && Color.Z is >= 0 and <= 1) ||
            !(Intensity is >= 0 and <= 10000) || !(Range is > .001f and <= 65536))
            throw new ArgumentOutOfRangeException(nameof(PointLight), "Invalid world position, linear color, intensity or range.");
    }

    internal Vector3 RelativeTo(Cell origin) => new((float)(Position.X - origin.X),
        (float)(Position.Y - origin.Y), (float)(Position.Z - origin.Z));
}

// Owned by the scene thread. Handles are session-local and never recycled.
internal sealed class PointLights
{
    internal const int Capacity = 4096;
    private readonly Dictionary<int, PointLight> lights = [];
    private int lastId;
    internal Dictionary<int, PointLight>.Enumerator GetEnumerator() => lights.GetEnumerator();
    internal int Add(PointLight light)
    {
        light.Validate();
        if (lights.Count == Capacity) throw new InvalidOperationException("Point light registry is full.");
        int id = checked(++lastId);
        lights.Add(id, light);
        return id;
    }

    internal bool TryGet(int id, out PointLight light) => lights.TryGetValue(id, out light);

    internal void Update(int id, PointLight light)
    {
        light.Validate();
        if (!lights.ContainsKey(id)) throw new KeyNotFoundException($"Unknown light {id}.");
        lights[id] = light;
    }

    internal bool Remove(int id) => lights.Remove(id);
    internal void Clear() => lights.Clear();
}
