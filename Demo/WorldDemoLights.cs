using System.Numerics;
using Silk.NET.Input;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

// Session-only demonstration controls. The engine registry holds no voxel or input references.
internal sealed class WorldDemoLights
{
    private readonly PointLights lights = new();
    private readonly List<int> torches = [];
    private int caster;
    private int cameraLamp;
    internal PointLightFrame Frame { get; }

    internal WorldDemoLights(Vector3 firstTorch, bool enabled, int limit, VolumeLodStreamer? lod = null,
        WorldBounds bounds = default, int size = PointShadowMaps.DefaultResolution, bool shadows = false, float ambient = .18f, WorldDaylight? daylight = null)
    {
        Frame = new(lights) { Enabled = enabled || daylight != null,
            Sun = daylight == null ? null : new SunShadowMaps(lod!, daylight.Cascades, daylight.Size, daylight.Distance, daylight.Filter), Limit = limit, Ambient = ambient, Stabilize = true,
            Shadows = lod == null ? null : new PointShadowMaps(lod, bounds, lights, size) { Enabled = shadows } };
        daylight?.Update(Frame, 0);
        if (enabled || daylight == null)
        {
            Place(firstTorch);
            SelectCaster(torches[0]);
        }
    }

    internal string ShadowStatus => Frame.Shadows switch
    {
        { DeviceError: not null } => "shadows unavailable",
        { Enabled: true } maps => $"{(caster == 0 ? "no caster" : caster == cameraLamp ? "camera" : "torch")} {maps.Resolution} " +
            (maps.UnsupportedRange ? "range unsupported" : maps.ActiveId == 0 ? "unselected" :
                maps.Partial ? "partial coverage" : maps.Missing > 0 ? "unshadowed (streaming)" : "shadows"),
        _ => "shadows off"
    };

    private void SelectCaster(int id)
    {
        if (lights.TryGet(caster, out var old)) lights.Update(caster, old with { CastsShadow = false });
        caster = id;
        if (lights.TryGet(id, out var lamp)) lights.Update(id, lamp with { CastsShadow = true });
    }

    private static PointLight Torch(Vector3 p) => new(new(p.X, p.Y, p.Z), new(1, .34f, .09f), 55, 24);

    private void Place(Vector3 p)
    {
        if (torches.Count >= PointLights.Capacity - 1) return;
        var light = Torch(p);
        torches.Add(lights.Add(light));
    }

    internal void FollowCamera(Vector3 eye)
    {
        if (Frame.Enabled && cameraLamp != 0)
            lights.Update(cameraLamp, Torch(eye) with { Color = new(.7f, .84f, 1), CastsShadow = caster == cameraLamp });
    }

    internal bool Handle(Key key, Vector3 eye, Vector3 forward)
    {
        if (key == Key.L)
        {
            Frame.Enabled = !Frame.Enabled;
            Frame.ResetSelection();
            return true;
        }
        if (key == Key.H && Frame.Shadows is { } maps)
        {
            if (maps.DeviceError != null) return true;
            maps.Enabled = !Frame.Enabled || !maps.Enabled;
            Frame.Enabled = true;
            return true;
        }
        if (!Frame.Enabled) return false;
        var target = eye + 5 * forward;
        switch (key)
        {
            case Key.T: Place(target); break;
            case Key.J when torches.Count > 0: SelectCaster(torches[^1]); break;
            case Key.K:
                if (cameraLamp == 0) cameraLamp = lights.Add(Torch(eye));
                SelectCaster(cameraLamp);
                break;
            case Key.X when torches.Count > 0:
                if (caster == torches[^1]) SelectCaster(0);
                lights.Remove(torches[^1]);
                torches.RemoveAt(torches.Count - 1);
                break;
            case Key.G or Key.R when torches.Count > 0:
                int id = torches[^1];
                if (!lights.TryGet(id, out var current)) throw new InvalidOperationException("Missing demo torch.");
                var updated = key == Key.G ? current with { Position = new(target.X, target.Y, target.Z) } :
                    current with { Color = current.Color.X == 1 ? new(.12f, .55f, 1) : Torch(target).Color };
                lights.Update(id, updated);
                break;
            case Key.F:
                if (cameraLamp == 0) cameraLamp = lights.Add(Torch(eye));
                else
                {
                    if (caster == cameraLamp) SelectCaster(0);
                    lights.Remove(cameraLamp);
                    cameraLamp = 0;
                }
                break;
            default: return false;
        }
        return true;
    }
}
