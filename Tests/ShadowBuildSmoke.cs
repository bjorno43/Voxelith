using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

internal sealed partial class TerrainDemo
{
    // Exercise the playable session's ray edit, lamp controls, renderer and save path in a hidden window.
    internal static int ShadowBuildSmoke(string output, VoxelAo? ao)
    {
        Directory.CreateDirectory(output);
        var temporary = Directory.CreateDirectory(Path.Combine(output, $"room-{Guid.NewGuid():N}"));
        try
        {
            using var session = DemoWorlds.Open(Path.Combine(temporary.FullName, "room.json"), 1337, DemoWorlds.ShadowRoom);
            var options = WindowOptions.DefaultVulkan;
            options.WindowBorder = WindowBorder.Hidden;
            options.IsVisible = options.VSync = false;
            options.Size = new Vector2D<int>(640, 360);
            options.UpdatesPerSecond = options.FramesPerSecond = 0;
            using var window = Window.Create(options);
            using var game = new TerrainDemo(window, 1337, false, false, null, null, session, null,
                TerrainRenderMode.Verify, 3, null, StreamingStage.Batched, 3, new VolumeLodSettings(2048, 512, 8) { Ao = ao },
                lightStart: true, enableColorProbe: true);
            int step = 0, closedPixels = 0, openPixels = 0, outsidePixels = 0;
            double firstEnableMs = 0;
            byte[]? closed = null;
            var spawn = game.position;
            var originalForward = game.Forward;
            var viewEye = new Vector3(1.7f, 7.2f, 1.5f);
            var floor = new Vector3(5.4f, 1, 1.5f);
            var clock = Stopwatch.StartNew();
            void Aim(Vector3 eye, Vector3 direction)
            {
                game.position = eye;
                direction = Vector3.Normalize(direction);
                game.yaw = MathF.Atan2(direction.X, -direction.Z);
                game.pitch = MathF.Asin(direction.Y);
            }
            void LookAtFloor() => Aim(viewEye, floor - viewEye);
            void Press(Key key) => game.OnKeyDown(game.keyboard!, key, 0);
            byte[] Capture(string? file = null)
            {
                var g = game.renderer!;
                g.ProbeColor = true;
                var view = game.ViewProjection(game.position, game.position + game.Forward);
                game.worldLights!.FollowCamera(game.position);
                if (!g.Draw(view, out _, game.volumeLod!.DrawList)) throw new InvalidDataException("Room draw failed.");
                var rgba = g.ReadFrameColor();
                if (file != null) TextureDrawStudy.WritePreview(Path.Combine(output, file + ".ppm"), rgba, 640, 360);
                return rgba;
            }
            static int Brighter(byte[] a, byte[] b)
            {
                int count = 0;
                for (int i = 0; i < a.Length; i += 4) if (a[i] - b[i] >= 8) count++;
                return count;
            }
            window.Render += elapsed =>
            {
                if (clock.Elapsed.TotalSeconds > 120) throw new TimeoutException("Shadow construction test stalled.");
                var near = game.sections!;
                var lod = game.volumeLod!;
                var g = game.renderer!;
                var maps = game.worldLights!.Frame.Shadows!;
                if (!near.IsSettled || !lod.IsSettled(near.Focus, near.RefinementBox) || g.PendingMeshCount != 0) return;
                if (step == 0)
                {
                    if (g.ShadowBytes != 0) throw new InvalidDataException("The unshadowed profile allocated an atlas.");
                    LookAtFloor();
                    var unshadowed = Capture("reference");
                    long firstEnable = Stopwatch.GetTimestamp();
                    Press(Key.H);
                    closed = Capture();
                    firstEnableMs = Stopwatch.GetElapsedTime(firstEnable).TotalMilliseconds;
                    TextureDrawStudy.WritePreview(Path.Combine(output, "sealed.ppm"), closed, 640, 360);
                    closedPixels = Brighter(unshadowed, closed);
                    if (closedPixels < 100 || maps.Updates != 1) throw new InvalidDataException("Sealed room leaked light.");
                    Aim(spawn, originalForward);
                    Capture("plug");
                    game.EditAtCrosshair(MouseButton.Middle);
                    if (game.placement != DemoMaterials.Marker) throw new InvalidDataException("Spawn did not aim at the plug.");
                    game.EditAtCrosshair(MouseButton.Left);
                    if (session.Terrain.Get(ShadowRooms.Door) != 0) throw new InvalidDataException("Door did not open.");
                    LookAtFloor();
                }
                else if (step == 1)
                {
                    var open = Capture("open");
                    openPixels = Brighter(open, closed!);
                    if (openPixels < 100) throw new InvalidDataException("Opening admitted no visible light.");
                    Aim(new(2.5f, 3.5f, .25f), new(-1, 0, .8f));
                    game.EditAtCrosshair(MouseButton.Right);
                    if (session.Terrain.Get(ShadowRooms.Door) != DemoMaterials.Marker) throw new InvalidDataException("Door did not close.");
                    LookAtFloor();
                }
                else
                {
                    if (!Capture().AsSpan().SequenceEqual(closed)) throw new InvalidDataException("Closing the room failed to restore the sealed image.");
                    // Stage geometry outside the published cut to force a real GPU-to-GPU arena copy.
                    int previousCopies = g.VerifiedArenaCopies;
                    var staged = new VolumeMesh(VolumeBrick.At(new(4096, 0, 4096), 0), -1);
                    int triangles = checked((int)(g.TerrainArenaBytes / (VoxelGpuVertex.Stride * 3))) + 1;
                    g.SetVolumeMesh(staged, new Vertex[triangles * 3]);
                    Capture();
                    if (!Capture().AsSpan().SequenceEqual(closed) || g.VerifiedArenaCopies <= previousCopies ||
                        maps.Hits != 1 || maps.SectionChecks != 0)
                        throw new InvalidDataException("A verified arena relocation disturbed the cached shadow.");
                    g.SetVolumeMesh(staged, []);
                    long jobs = lod.MeshJobs, revision = session.Terrain.EditRevision;
                    int first = maps.ActiveId;
                    Aim(new(19.5f, 6, 1), Vector3.UnitX);
                    Press(Key.G); // East of the outside wall.
                    LookAtFloor();
                    var outside = Capture();
                    Press(Key.H);
                    outsidePixels = Brighter(Capture(), outside);
                    if (outsidePixels < 100) throw new InvalidDataException("Exterior wall did not block the outside lamp.");
                    Press(Key.H);
                    Aim(new(-4.5f, 6.5f, 6.5f), -Vector3.UnitZ);
                    Press(Key.G);
                    LookAtFloor();
                    if (!Capture().AsSpan().SequenceEqual(closed) || maps.Updates != 1)
                        throw new InvalidDataException("Rebuilding the map after arena relocation changed the sealed image.");
                    Press(Key.K);
                    Capture();
                    if (maps.ActiveId == first || maps.ActiveId == 0) throw new InvalidDataException("Camera lamp did not take ownership.");
                    Press(Key.T);
                    Press(Key.J);
                    Capture();
                    if (maps.ActiveId == first || maps.ActiveId == 0 || maps.Updates != 1) throw new InvalidDataException("New torch did not take ownership.");
                    Press(Key.R);
                    Capture();
                    if (maps.Hits != 1 || maps.SectionChecks != 0) throw new InvalidDataException("Colour change rebuilt the atlas.");
                    Press(Key.X);
                    Capture();
                    if (maps.ActiveId != 0) throw new InvalidDataException("Removed caster still sampled.");
                    Press(Key.J);
                    Capture();
                    if (maps.ActiveId != first || jobs != lod.MeshJobs || revision != session.Terrain.EditRevision || !session.Flush())
                        throw new InvalidDataException("Light controls affected terrain or save failed.");
                    File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { closedPixels, openPixels,
                        outsidePixels, firstEnableMs, g.VerifiedArenaCopies, g.ShadowBytes, ao = ao != null, revision, lightOnlyMeshJobs = lod.MeshJobs - jobs }));
                    window.Close();
                }
                step++;
            };
            VulkanWindow.Run(window);
            return step == 3 ? 0 : 1;
        }
        finally { temporary.Delete(recursive: true); }
    }
}
