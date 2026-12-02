using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

internal static class PointLightDemo
{
    internal static int Run(VoxelAo? ao, string? output = null, string mode = "gpu", string variant = "")
    {
        bool interactive = output == null;
        int offset = variant switch { "extreme" => 33554432, "large" => 1048576, _ => 0 };
        bool large = offset != 0;
        Cell anchor = new(offset, 0, -offset);
        var materials = LightGallery.Materials();
        var terrain = new Terrain(new LightGallery(anchor, checked((byte)materials.HandleOf("demo:ember"))), sessionMaterials: materials);
        var settings = new VolumeLodSettings(128, 128, 4) { Ao = ao };
        var lights = new PointLights();
        var frame = new PointLightFrame(lights);
        var rig = new GalleryLights(lights, anchor);
        var study = interactive ? null : new PointLightStudy(output!, mode, large, variant == "reverse");
        var transition = mode == "verify" && !large && output != null ? new PointLightTransition(output) : null;
        var options = WindowOptions.DefaultVulkan;
        options.Size = interactive ? new Vector2D<int>(1280, 720) : new Vector2D<int>(1920, 1080);
        options.IsVisible = interactive;
        options.VSync = false;
        options.FramesPerSecond = options.UpdatesPerSecond = 0;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        IInputContext? input = null;
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(0, 2);
        var lod = new VolumeLodStreamer(terrain, (mesh, v) => renderer!.SetVolumeMesh(mesh, v), settings,
            (mesh, v) => renderer!.SetAoMesh(mesh, v))
        { MeasureMeshWork = !interactive };
        var pump = new StreamingPump();
        var eye = new Vector3(.5f, 9, 14);
        float yaw = 0, pitch = -.15f;
        Vector3 Forward() => new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        void Title() => window.Title = $"Voxelith | Puntlichten {(frame.Enabled ? "aan" : "uit")} | Ambient {frame.Ambient:F2} | WASD + pijlen | L licht | F cameralamp {(rig.Follow ? "aan" : "uit")} | T fakkel | C kleur | [ ] ambient | Esc";
        window.Load += () =>
        {
            renderer = new(window, materials, 32, TerrainDemo.CreateCrosshair(), measure: !interactive,
                terrainMode: mode == "reference" ? TerrainRenderMode.Gpu : Enum.Parse<TerrainRenderMode>(mode, true),
                enableColorProbe: !interactive, enableDepthProbe: !interactive, defaultTextures: true, voxelAo: ao,
                lighting: mode == "reference" ? null : frame, interactivePresentation: interactive);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            if (!interactive) return;
            rig.Start();
            input = window.CreateInput();
            var keyboard = input.Keyboards[0];
            keyboard.KeyDown += (_, key, _) =>
            {
                switch (key)
                {
                    case Key.L: frame.Enabled = !frame.Enabled; break;
                    case Key.F8 when ao != null: renderer.AoStrength = renderer.AoStrength > 0 ? 0 : ao.Strength; break;
                    case Key.F: rig.Follow = !rig.Follow; break;
                    case Key.C: rig.ToggleColors(); break;
                    case Key.T: rig.MoveTorch(eye + 5 * Forward()); break;
                    case Key.LeftBracket: frame.Ambient = Math.Max(0, frame.Ambient - .025f); break;
                    case Key.RightBracket: frame.Ambient = Math.Min(1, frame.Ambient + .025f); break;
                    case Key.Escape: window.Close(); break;
                }
                Title();
            };
            Title();
        };
        window.Render += elapsed =>
        {
            var g = renderer!;
            if (input != null)
            {
                var k = input.Keyboards[0];
                int Axis(Key plus, Key minus) => (k.IsKeyPressed(plus) ? 1 : 0) - (k.IsKeyPressed(minus) ? 1 : 0);
                float dt = (float)Math.Min(elapsed, .05);
                yaw += Axis(Key.Right, Key.Left) * dt * 1.5f;
                pitch = Math.Clamp(pitch + Axis(Key.Up, Key.Down) * dt * 1.5f, -1.5f, 1.5f);
                eye += dt * 10 * (Forward() * Axis(Key.W, Key.S) + new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw)) *
                    Axis(Key.D, Key.A) + Vector3.UnitY * Axis(Key.E, Key.Q));
                rig.Update(eye);
            }
            var worldEye = anchor.Position + eye;
            pump.Update(worldEye, sections, g, false, false, lod);
            pump.Take(false);
            g.AoEye = worldEye;
            g.AoRadius = lod.ActiveAoRadius;
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, 400);
            projection.M22 = -projection.M22;
            var integer = new Cell((int)MathF.Floor(eye.X), (int)MathF.Floor(eye.Y), (int)MathF.Floor(eye.Z));
            var fraction = eye - integer.Position;
            var relative = Matrix4x4.CreateLookAt(fraction, fraction + Forward(), Vector3.UnitY) * projection;
            frame.SetView(anchor + integer, fraction, relative);
            var view = Matrix4x4.CreateTranslation(-(anchor + integer).Position) * relative;
            bool settled = sections.IsSettled && lod.IsSettled(sections.Focus, sections.RefinementBox) && g.PendingMeshCount == 0;
            if (transition != null && study!.Complete)
            {
                if (transition.Tick(settled, sections, lod, g, view, lights, frame, rig)) window.Close();
            }
            else if (study == null || !settled && !study.Started)
                g.Draw(view, out _, lod.DrawList);
            else if (study.Draw(g, view, lights, frame, rig, lod, terrain, settled) && transition == null)
                window.Close();
            if (study?.Expired == true) throw new TimeoutException("Point light study did not complete.");
        };
        try
        {
            VulkanWindow.Run(window);
            return study == null || study.Complete ? 0 : 1;
        }
        finally
        {
            input?.Dispose();
            lod.Dispose();
            sections.Dispose();
            renderer?.Dispose();
        }
    }
}
