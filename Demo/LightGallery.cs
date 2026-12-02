using System.Numerics;
using Silk.NET.Maths;
using Voxelith.World;

namespace Voxelith.Demo;

// Deterministic room; voxel generation has no dependency on the light registry.
internal sealed class LightGallery(Cell anchor, byte ember) : ISectionGenerator
{
    internal static MaterialRegistry Materials() => new(DemoMaterials.Registry.InteractiveEntries
        .Select(e => KeyValuePair.Create(e.Key, e.Definition))
        .Append(KeyValuePair.Create("demo:ember", new MaterialDefinition("Gloeisteen", new Vector3(.35f, .08f, .015f))
        { Emission = new(.8f, .18f, .025f) })));

    public WorldBounds Bounds => new(0, 32);
    public byte Sample(Cell cell)
    {
        int x = cell.X - anchor.X, y = cell.Y, z = cell.Z - anchor.Z;
        if (x is < -24 or >= 24 || z is < -26 or >= 25 || y is < 0 or >= 24) return 0;
        if (y < 3 || y >= 21 || x is < -22 or >= 22 || z is < -24 or >= 23) return DemoMaterials.Slate;
        if (z is >= -14 and < -10 && Math.Abs(x) is >= 6 and < 9 && y < 9)
            return y < 7 ? DemoMaterials.Bark : x < 0 ? ember : DemoMaterials.Stone;
        if (z < -16 && y < 4 + (-16 - z) / 2) return DemoMaterials.Stone;
        if (x is >= 11 and < 18 && z is >= -18 and < -2 && y is >= 9 and < 12) return DemoMaterials.Stone;
        if (y == 3) return DemoMaterials.Stone;
        return 0;
    }
}

internal sealed class GalleryLights(PointLights lights, Cell anchor)
{
    internal Vector3D<double> Position(double x, double y, double z) => new(anchor.X + x, anchor.Y + y, anchor.Z + z);
    private PointLight torchLight = new(default, new(1, .34f, .065f), 55, 22);
    private int torch, headlamp, blue, green;
    internal bool Follow { get; set; }
    internal void Start()
    {
        torchLight = torchLight with { Position = Position(-7, 9.5, -12) };
        torch = lights.Add(torchLight);
        headlamp = lights.Add(new(Position(0, 8, 10), new(.72f, .82f, 1), 0, 16));
        ToggleColors();
    }
    internal void MoveTorch(Vector3 local)
    {
        torchLight = torchLight with { Position = Position(local.X, local.Y, local.Z) };
        lights.Update(torch, torchLight);
    }
    internal void Update(Vector3 eye)
    {
        lights.Update(headlamp, new(Position(eye.X, eye.Y, eye.Z), new(.72f, .82f, 1), Follow ? 38 : 0, 16));
    }
    internal void ToggleColors()
    {
        if (blue != 0)
        {
            lights.Remove(blue); lights.Remove(green);
            blue = green = 0;
            return;
        }
        blue = lights.Add(new(Position(7, 8.5, -10), new(.085f, .21f, 1), 57, 24));
        green = lights.Add(new(Position(1, 6, -16), new(.08f, 1, .48f), 22, 16));
    }
}
