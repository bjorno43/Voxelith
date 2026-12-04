using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

internal sealed class SunFlyCamera(Vector3 eye, Vector3 direction)
{
    internal Vector3 Eye = eye, Forward = direction;
    private readonly Vector3 home = eye, initialDirection = direction;
    internal float Azimuth;
    internal bool Follow;
    private float yaw = MathF.Atan2(direction.X, -direction.Z), pitch = MathF.Asin(direction.Y);
    private int lastTitle = -1;

    internal void Bind(IWindow window, IInputContext input, WorldTime clock, SunStudyFrame sun, PointLightFrame frame,
        Terrain terrain, Action<Cell, uint> edit, bool hut)
    {
        input.Keyboards[0].KeyDown += (_, key, _) =>
        {
            switch (key)
            {
                case Key.P: clock.Paused = !clock.Paused; break;
                case Key.LeftBracket: clock.Hours--; break;
                case Key.RightBracket: clock.Hours++; break;
                case Key.Z: Azimuth -= MathF.PI / 12; break;
                case Key.X: Azimuth += MathF.PI / 12; break;
                case Key.Minus: clock.Rate = Math.Max(.125, clock.Rate / 2); break;
                case Key.Equal: clock.Rate = Math.Min(64, clock.Rate * 2); break;
                case Key.H: sun.Cast = !sun.Cast; break;
                case Key.L: frame.Enabled = !frame.Enabled; break;
                case Key.F: Follow = !Follow; break;
                case Key.B when hut && terrain.TryGet(SolarHut.Shutter, out var shutter):
                    edit(SolarHut.Shutter, shutter == 0 ? DemoMaterials.Bark : 0u);
                    break;
                case Key.V when hut:
                    bool enter = Eye.X > 7 || Eye.Z > 7 || Eye.Y > 9 || Eye.X < -7 || Eye.Z < -7;
                    Eye = enter ? new(3.5f, 6.6f, 3.8f) : home;
                    var aim = enter ? Vector3.Normalize(new Vector3(.35f, 2, -1.6f) - Eye) : initialDirection;
                    yaw = MathF.Atan2(aim.X, -aim.Z);
                    pitch = MathF.Asin(aim.Y);
                    break;
                case Key.Escape: window.Close(); break;
            }
        };
        input.Mice[0].MouseDown += (_, button) =>
        {
            if (terrain.Cast(Eye, Forward, 24, stopAtUnknown: true) is not { } hit) return;
            if (button == MouseButton.Left) edit(hit.Hit, 0);
            if (button == MouseButton.Right && hit.Previous is Cell p) edit(p, DemoMaterials.Bark);
        };
    }

    internal void Move(IWindow window, IInputContext input, WorldTime clock, double elapsed, double seconds)
    {
        var k = input.Keyboards[0];
        int Axis(Key plus, Key minus) => (k.IsKeyPressed(plus) ? 1 : 0) - (k.IsKeyPressed(minus) ? 1 : 0);
        float dt = (float)Math.Min(.1, elapsed);
        yaw += Axis(Key.Right, Key.Left) * dt * 1.6f;
        pitch = Math.Clamp(pitch + Axis(Key.Up, Key.Down) * dt * 1.6f, -1.55f, 1.55f);
        Forward = new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        Eye += dt * (k.IsKeyPressed(Key.ShiftLeft) ? 40 : 10) * (Forward * Axis(Key.W, Key.S) +
            new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw)) * Axis(Key.D, Key.A) + Vector3.UnitY * Axis(Key.E, Key.Q));
        clock.Advance(elapsed);
        if (lastTitle != (int)(seconds * 3))
        {
            lastTitle = (int)(seconds * 3);
            window.Title = $"Voxelith | {clock.Hours:F2} h {(clock.Paused ? "pauze" : "")} {clock.Rate}× | P pauze, [ ] uur, Z/X zon, H schaduw, L referentie, F lamp, WASD + pijlen";
        }
    }
}
