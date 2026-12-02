using System.Numerics;
using Silk.NET.Input;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

// Session-only demonstration controls. The engine registry holds no voxel or input references.
internal sealed class WorldDemoLights
{
    private readonly PointLights lights = new();
    private readonly List<(int Id, PointLight Light)> torches = [];
    private int cameraLamp;
    internal PointLightFrame Frame { get; }

    internal WorldDemoLights(Vector3 eye, Vector3 forward, bool enabled, int limit)
    {
        Frame = new(lights) { Enabled = enabled, Limit = limit, Ambient = .18f, Stabilize = true };
        Place(eye + 5 * forward);
    }

    private static PointLight Torch(Vector3 p) => new(new(p.X, p.Y, p.Z), new(1, .34f, .09f), 55, 24);

    private void Place(Vector3 p)
    {
        if (torches.Count >= PointLights.Capacity - 1) return;
        var light = Torch(p);
        torches.Add((lights.Add(light), light));
    }

    internal void FollowCamera(Vector3 eye)
    {
        if (Frame.Enabled && cameraLamp != 0)
            lights.Update(cameraLamp, Torch(eye) with { Color = new(.7f, .84f, 1) });
    }

    internal bool Handle(Key key, Vector3 eye, Vector3 forward)
    {
        if (key == Key.L)
        {
            Frame.Enabled = !Frame.Enabled;
            Frame.ResetSelection();
            return true;
        }
        if (!Frame.Enabled) return false;
        var target = eye + 5 * forward;
        switch (key)
        {
            case Key.T: Place(target); break;
            case Key.X when torches.Count > 0:
                lights.Remove(torches[^1].Id);
                torches.RemoveAt(torches.Count - 1);
                break;
            case Key.G or Key.R when torches.Count > 0:
                var (id, current) = torches[^1];
                var updated = key == Key.G ? current with { Position = new(target.X, target.Y, target.Z) } :
                    current with { Color = current.Color.X == 1 ? new(.12f, .55f, 1) : Torch(target).Color };
                lights.Update(id, updated);
                torches[^1] = (id, updated);
                break;
            case Key.F:
                if (cameraLamp == 0) cameraLamp = lights.Add(Torch(eye));
                else { lights.Remove(cameraLamp); cameraLamp = 0; }
                break;
            default: return false;
        }
        return true;
    }
}
