using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class PointShadowStudy
{
    internal static int Run(string[] args, VoxelAo? ao)
    {
        if (args is not ["room" or "alpine", "1080" or "1420" or "probe", var count, var resolution,
            "timing" or "quality" or "mixed" or "verify" or "quality-cpu" or "world-quality" or "world-mixed", var output] ||
            !int.TryParse(count, out int n) || n is not (0 or 1 or 2 or 4 or 8) ||
            !int.TryParse(resolution, out int size) || size is not (128 or 256 or 512))
            return 2;
        bool room = args[0] == "room", quality = args[4] != "timing", mixed = args[4] is "mixed" or "world-mixed";
        bool integrated = args[4] is "world-quality" or "world-mixed";
        if (integrated && n != 1) return 2;
        if (quality != (args[1] == "probe") || quality && n is not (1 or 2)) return 2;
        var (w, h) = args[1] switch { "1080" => (1920, 1080), "1420" => (3440, 1420), _ => (640, 360) };
        Directory.CreateDirectory(output);
        var materials = LightGallery.Materials();
        ISectionGenerator generator = room ? new ShadowRooms(checked((byte)materials.HandleOf("demo:ember"))) :
            DemoWorlds.Generators.CreateSections(new(1337, "alpine", 1));
        var terrain = new Terrain(generator, retainUnloadedEdits: true, sessionMaterials: materials);
        var settings = new VolumeLodSettings(2048, 512, VolumeLodStreamer.JobLimit) { Ao = ao };
        var (eye, target, edit) = ShadowScene.Camera(generator, room);
        var lamps = ShadowScene.Lamps(generator, room);
        if (integrated) lamps[0] = lamps[0] with { CastsShadow = true };
        var registry = new PointLights();
        int[] ids = lamps.Take(quality ? n : 8).Select(registry.Add).ToArray();
        if (quality && n == 2) registry.Update(ids[1], lamps[1] with { Intensity = 0 });
        var options = WindowOptions.DefaultVulkan;
        options.WindowBorder = WindowBorder.Hidden; options.IsVisible = options.VSync = false;
        options.Size = new Vector2D<int>(w, h); options.UpdatesPerSecond = options.FramesPerSecond = 0;
        using var window = Window.Create(options);
        VulkanRenderer? renderer = null;
        var sections = new SectionStreamer(terrain, null);
        sections.SetRadii(mixed ? 0 : 3, 3);
        var lod = new VolumeLodStreamer(terrain, (key, v) => renderer!.SetVolumeMesh(key, v), settings, (key, v) => renderer!.SetAoMesh(key, v));
        var shadow = n == 0 ? null : integrated ? new PointShadowMaps(lod, generator.Bounds, registry, size)
            : new PointShadowMaps(lod, generator.Bounds, registry, ids.Take(n).ToArray(), size);
        var frame = new PointLightFrame(registry) { Shadows = shadow, Ambient = .055f };
        var mode = args[4] switch { "verify" => TerrainRenderMode.Verify, "quality-cpu" => TerrainRenderMode.Cpu, _ => TerrainRenderMode.Gpu };
        var pump = new StreamingPump();
        var clock = Stopwatch.StartNew();
        var pendingChecks = new List<Func<object>>();
        var samples = new List<object>();
        var edits = new List<object>();
        int warm = 0, step = 0, stage = 0, recoveryFrames = 0, editUpdates = 0, editDraws = 0;
        double editBuild = 0;
        long baselineJobs = 0, baselineRevision = 0, baselineOccupancy = 0, previous = 0, editStart = 0;
        const int Frames = 128;
        byte[]? open = null;
        object? previousCpu = null;
        bool finished = false, sawMissing = false;
        int independentLitPixels = 0;
        var lamp = lamps[0];
        void SetPrimary(PointLight value) { lamp = value; registry.Update(ids[0], value); }
        void SetEdit(bool solid)
        {
            if (!sections.Edit(edit, solid ? DemoMaterials.Stone : (uint)generator.Sample(edit)))
                throw new InvalidDataException("Shadow fixture edit rejected.");
            lod.Invalidate(edit);
            editStart = Stopwatch.GetTimestamp(); editUpdates = editDraws = 0; editBuild = 0;
        }
        void Finish()
        {
            finished = true; window.Close();
        }
        window.Load += () =>
        {
            renderer = new(window, materials, terrain.WorldHeight, [], measure: true, terrainMode: mode, lighting: frame,
                defaultTextures: true, voxelAo: ao, enableDepthProbe: quality, enableColorProbe: quality);
            renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
        };
        window.Render += _ =>
        {
            long start = Stopwatch.GetTimestamp();
            if (clock.Elapsed.TotalSeconds > 180) throw new TimeoutException($"Shadow fixture stalled at {warm}/{step}/{stage}.");
            var g = renderer!;
            pump.Update(eye, sections, g, false, false, lod); pump.Take(false);
            g.AoEye = eye; g.AoRadius = lod.ActiveAoRadius;
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, g.AspectRatio, .1f, settings.FarClip);
            projection.M22 = -projection.M22;
            var direction = Vector3.Normalize(target - eye);
            frame.SetCamera(eye, direction, projection);
            var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * projection;
            bool settled = sections.IsSettled && lod.IsSettled(sections.Focus, sections.RefinementBox) && g.PendingMeshCount == 0;
            if (warm < 24 || editStart != 0)
            {
                if (!g.Draw(view, out var t, lod.DrawList)) return;
                sawMissing |= shadow?.Missing > 0;
                if (editStart != 0)
                {
                    editUpdates += shadow?.Updates ?? 0; editDraws += g.ShadowDrawCalls; editBuild += g.LastShadowGpuMs;
                }
                if (!settled || (shadow?.Pending ?? 0) != 0 || (shadow?.Missing ?? 0) != 0 || (shadow?.Updates ?? 0) != 0) return;
                if (!lod.ActiveSeamsMatch()) throw new InvalidDataException("Invalid published seams.");
                if (editStart != 0)
                {
                    if (n != 0 && editUpdates == 0) throw new InvalidDataException("Edit changed no cached shadow.");
                    edits.Add(new { ms = Stopwatch.GetElapsedTime(editStart).TotalMilliseconds, editUpdates, editDraws, editBuild });
                    editStart = 0;
                }
                if (warm < 24 && ++warm == 24)
                {
                    baselineJobs = lod.MeshJobs; baselineRevision = terrain.EditRevision; baselineOccupancy = terrain.OccupancyRevision;
                }
                return;
            }
            if (g.RenderWidth != w || g.RenderHeight != h) throw new InvalidDataException("Unexpected render extent.");
            if (quality)
            {
                byte[] Capture(bool depth = false)
                {
                    g.ProbeColor = true;
                    if (depth) g.ProbeNextFrameDepth();
                    if (!g.Draw(view, out var timing, lod.DrawList) || timing.UploadedMeshes != 0) throw new InvalidDataException("Unsettled capture.");
                    return g.ReadFrameColor();
                }
                string label = stage switch { 0 => "open", 1 => "closed", 2 => "restored", _ => "moved" };
                var source = lamp;
                registry.Update(ids[0], source with { Intensity = 0 });
                shadow!.Enabled = false;
                var ambient = Capture();
                registry.Update(ids[0], source);
                var lit = Capture();
                shadow.Enabled = true;
                var actual = Capture(true);
                if (shadow.Missing + shadow.Pending != 0) throw new InvalidDataException("Missing shadow coverage.");
                if (stage == 0) open = actual;
                if (stage == 2 && !actual.AsSpan().SequenceEqual(open)) throw new InvalidDataException("Undo did not restore image.");
                pendingChecks.Add(ShadowOracle.Snapshot(label, terrain, lod, view, eye, source, w, h, ambient, lit, actual, g.ReadFrameDepth(), room));
                if (stage == 0 || stage == 1)
                    TextureDrawStudy.WritePreview(Path.Combine(output, label + ".ppm"), actual, w, h);
                if (stage == 0) TextureDrawStudy.WritePreview(Path.Combine(output, "reference.ppm"), lit, w, h);
                if (stage == 0) SetEdit(true);
                if (stage == 1) SetEdit(false);
                if (stage == 2)
                {
                    baselineJobs = lod.MeshJobs; baselineRevision = terrain.EditRevision; baselineOccupancy = terrain.OccupancyRevision;
                    var p = source.Position; p.Z -= 8;
                    SetPrimary(source with { Position = p });
                }
                if (stage++ == 3)
                {
                    if (lod.MeshJobs != baselineJobs || terrain.EditRevision != baselineRevision || terrain.OccupancyRevision != baselineOccupancy)
                        throw new InvalidDataException("Moving light changed terrain.");
                    // Keep the second (blue) source lit while the nominated lamp is outside the experiment's range budget.
                    var other = registry.Add(source with { Color = Vector3.UnitZ, Intensity = 50, CastsShadow = false });
                    registry.Update(ids[0], source with { Intensity = 0 });
                    var otherOnly = Capture();
                    registry.Update(ids[0], source with { Color = Vector3.UnitX });
                    shadow.Enabled = false;
                    var bothUnshadowed = Capture();
                    shadow.Enabled = true;
                    var bothShadowed = Capture();
                    if (shadow.Updates != 0 || shadow.SectionChecks != 0)
                        throw new InvalidDataException("A colour change invalidated a static shadow.");
                    for (int i = 0; i < bothShadowed.Length; i += 4)
                    {
                        if (bothShadowed[i + 2] != bothUnshadowed[i + 2]) throw new InvalidDataException("Shadow attenuated the independent blue source.");
                        if (bothUnshadowed[i] - bothShadowed[i] >= 8 && otherOnly[i + 2] - ambient[i + 2] >= 4)
                            independentLitPixels++;
                    }
                    if (independentLitPixels < 10) throw new InvalidDataException("Independent overlapping light fixture not exercised.");
                    registry.Update(ids[0], source with { Range = 40 });
                    var fallback = Capture();
                    if (integrated)
                    {
                        if (!shadow.UnsupportedRange || shadow.ActiveId != 0 || fallback.AsSpan().SequenceEqual(otherOnly))
                            throw new InvalidDataException("Unsupported range suppressed the registered light.");
                        shadow.Enabled = false;
                        if (!fallback.AsSpan().SequenceEqual(Capture()))
                            throw new InvalidDataException("Unsupported range differs from unshadowed light.");
                        shadow.Enabled = true;
                        // Two eligible sources still use one row. A new light ranking cannot steal
                        // a valid owner's map, and returning to a supported range must restore occlusion.
                        registry.Update(ids[0], source with { Range = PointShadowMaps.MaxRange });
                        Capture();
                        if (shadow.ActiveId != ids[0] || shadow.Updates != 1)
                            throw new InvalidDataException("A supported range did not restore the shadow.");
                        registry.Update(other, source with { Color = Vector3.UnitZ, Intensity = 500, CastsShadow = true });
                        Capture();
                        if (shadow.ActiveId != ids[0] || shadow.Hits != 1 || shadow.SectionChecks != 0)
                            throw new InvalidDataException("A second candidate displaced a valid cached caster.");
                        registry.Update(ids[0], source with { CastsShadow = false });
                        Capture();
                        if (shadow.ActiveId != other || shadow.Updates != 1)
                            throw new InvalidDataException("A new caster sampled the previous owner's row.");
                    }
                    else if (!otherOnly.AsSpan().SequenceEqual(fallback) || shadow.Missing != 1)
                        throw new InvalidDataException("Unavailable shadow changed independent light, ambient or emission.");
                    registry.Remove(other);
                    if (n == 2) CheckAtlasRows(registry, ids, source, shadow, () => Capture());
                    Finish();
                }
                return;
            }
            if (step <= 3 * Frames)
            {
                if (step >= Frames && step < 2 * Frames)
                {
                    var p = lamps[0].Position; p.Z += 1.75 * Math.Sin((step - Frames + 1) * .075);
                    SetPrimary(lamps[0] with { Position = p });
                }
                if (step >= 2 * Frames)
                {
                    for (int i = 0; i < ids.Length; i++)
                    {
                        var p = lamps[i].Position;
                        if (step < 3 * Frames) p.Z += 1.75 * Math.Sin((step - 2 * Frames + 1) * .075 + i);
                        registry.Update(ids[i], lamps[i] with { Position = p });
                    }
                }
                if (!g.Draw(view, out var t, lod.DrawList)) return;
                if (!settled || t.UploadedMeshes != 0 || lod.MeshJobs != baselineJobs || terrain.EditRevision != baselineRevision ||
                    terrain.OccupancyRevision != baselineOccupancy || g.SelectedLights != 8)
                    throw new InvalidDataException("Shadow movement modified geometry or light selection.");
                if (previousCpu != null) samples.Add(new
                {
                    cpu = previousCpu,
                    intervalMs = Stopwatch.GetElapsedTime(previous, start).TotalMilliseconds,
                    gpuMs = t.PreviousGpuMs ?? throw new InvalidDataException("Missing timestamps."),
                    shadowGpuMs = g.LastShadowGpuMs
                });
                previous = start;
                previousCpu = new
                {
                    motion = step < Frames ? 0 : step < 2 * Frames ? 1 : 8,
                    cpuMs = t.UploadMs + t.RecordAndSubmitMs,
                    selectMs = g.LightSelectionMs,
                    g.ShadowRecordMs,
                    g.ShadowVertices,
                    g.ShadowDrawCalls,
                    Updates = shadow?.Updates ?? 0,
                    Missing = shadow?.Missing ?? 0,
                    Hits = shadow?.Hits ?? 0,
                    Pending = shadow?.Pending ?? 0
                };
                step++;
                return;
            }
            if (stage == 0)
            {
                if (!g.Draw(view, out var drain, lod.DrawList)) return;
                if (++recoveryFrames > 5) throw new InvalidDataException("Stationary shadow cache failed to recover.");
                if ((shadow?.Updates ?? 0) != 0) return;
                SetEdit(true);
            }
            else if (stage == 1) SetEdit(false);
            else Finish();
            stage++;
        };
        try
        {
            VulkanWindow.Run(window);
            if (!finished) return 1;
            var checks = pendingChecks.Select(check => JsonSerializer.SerializeToElement(check())).ToArray();
            foreach (var check in checks)
            {
                int V(string key) => check.GetProperty(key).GetInt32();
                string label = check.GetProperty("label").GetString()!;
                if ((V("acne") + V("leaks")) > .05 * V("Samples") || room && !mixed &&
                    (V("door") != (label is "open" or "restored" ? 1 : 0) || V("wall") != 0 || V("offscreen") <= 0 || V("offscreenLeaks") > .025 * V("offscreen")))
                    throw new InvalidDataException("Shadow correctness fixture: " + check.GetRawText());
            }
            if (quality && mixed && checks.Sum(c => c.GetProperty("mixed").GetInt32()) == 0)
                throw new InvalidDataException("Missing mixed LOD rays.");
            if (n != 0 && !sawMissing) throw new InvalidDataException("Missing streaming startup fixture.");
            var g = renderer!;
            File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
            {
                world = args[0],
                w,
                h,
                n,
                size,
                mode = args[4],
                ao = ao != null,
                g.DeviceName,
                g.DriverInfo,
                g.ShadowBytes,
                g.LightBufferBytes,
                g.VerifiedCandidates,
                lod.ActiveMeshBytes,
                g.TerrainArenaBytes,
                levels = lod.DrawList.Volumes!.GroupBy(v => v.Brick.Level).ToDictionary(v => v.Key, v => v.Count()),
                sawMissing,
                independentLitPixels,
                recoveryFrames,
                movingTerrainJobs = 0,
                movingTerrainUploads = 0,
                edits,
                checks,
                samples
            }));
            return 0;
        }
        finally { lod.Dispose(); sections.Dispose(); renderer?.Dispose(); }
    }
    // Isolate colour channels to verify atlas addressing after selection reordering and a partial atlas clear.
    private static void CheckAtlasRows(PointLights lights, int[] ids, PointLight lamp, PointShadowMaps shadow, Func<byte[]> capture)
    {
        var red = lamp with { Color = Vector3.UnitX };
        var blue = lamp with { Color = Vector3.UnitZ, Intensity = 42 };
        lights.Update(ids[0], red with { Intensity = 0 });
        lights.Update(ids[1], blue);
        var blueOnly = capture();
        shadow.Enabled = false;
        var blueLit = capture();
        shadow.Enabled = true;
        lights.Update(ids[1], blue with { Intensity = 0 });
        lights.Update(ids[0], red);
        var redOnly = capture();
        lights.Update(ids[1], blue);
        var both = capture();
        int dark = 0;
        for (int i = 0; i < both.Length; i += 4)
        {
            if (both[i] != redOnly[i] || both[i + 2] != blueOnly[i + 2])
                throw new InvalidDataException("A shadow row used the other source's map.");
            if (blueLit[i + 2] - blueOnly[i + 2] >= 8) dark++;
        }
        var p = red.Position;
        p.Z += 8;
        lights.Update(ids[0], red with { Position = p, Intensity = 10 });
        var moved = capture();
        if (dark < 10 || shadow.Updates != 1 || shadow.Hits != 1)
            throw new InvalidDataException("Partial shadow atlas update did not exercise both rows.");
        for (int i = 2; i < moved.Length; i += 4)
            if (moved[i] != blueOnly[i]) throw new InvalidDataException("Updating one row damaged its neighbour.");
    }

}
