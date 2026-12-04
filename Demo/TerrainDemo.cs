using Voxelith.Tests;
using System.Diagnostics;
using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Demo;

internal sealed partial class TerrainDemo : IDisposable
{
    private readonly IWindow window;
    private WorldDemoLights? worldLights;
    private readonly WorldDaylight? daylight;
    private readonly bool measureWorld;
    private readonly bool lightStart, shadowStart, enableColorProbe;
    private readonly int lightBudget, shadowSize;
    private readonly bool smoke;
    private readonly Task<InitialTerrain>? building;
    private readonly BenchmarkRun? benchmark;
    private readonly Stopwatch smokeTimer = Stopwatch.StartNew();
    private readonly HashSet<ChunkCoord> dirty = [];
    private readonly StreamingSmoke? streamSmoke;
    private readonly StreamingBenchmark? streamBenchmark;
    private readonly WorldSession? session;
    private readonly LodBenchmark? lodBenchmark;
    private readonly ProfilerBenchmark? profilerBenchmark;
    private readonly TerrainRenderMode terrainMode;
    private readonly int initialDetailRadius;
    private readonly int? initialVerticalRadius;
    private readonly VolumeLodSettings? volumeSettings;
    private readonly StreamingStage streamingStage;
    private readonly StreamingPump streamingPump = new();
    private TerrainStreamer? streamer;
    private SectionStreamer? sections;
    private VolumeLodStreamer? volumeLod;
    private LodStreamer? lod;
    private VulkanRenderer? renderer;
    private IInputContext? input;
    private IKeyboard? keyboard;
    private IMouse? mouse;
    private Terrain? terrain;
    private Vector3 position = new(48, 42, 88);
    private float yaw;
    private float pitch = -.48f;
    private bool captured;
    private uint placement;
    private Vector2? lastMousePosition;
    private int smokeFrames;
    private double titleElapsed;
    private int titleFrames;
    private EngineProfiler? profiler;
    private EngineProfiler? profilerStorage;
    private ProfilerCapture? profilerCapture;
    private ProfilerCapture? captureStorage;
    private Task? captureExport;
    private SettingsMenu? settingsMenu;
    private Vector2 settingsPointer;
    private AppSettings settings;
    private bool settingsSaveError;

    private readonly record struct InitialTerrain(Terrain Terrain, (ChunkCoord Coord, Vertex[] Vertices)[] Meshes,
        double GenerationMs, double MeshingMs);

    public bool AutomationFinished { get; private set; }

    public TerrainDemo(IWindow window, int seed, bool smoke, bool streamSmoke, BenchmarkRun? benchmark,
        StreamingBenchmark? streamBenchmark, WorldSession? session, LodBenchmark? lodBenchmark,
        TerrainRenderMode terrainMode, int initialDetailRadius, ProfilerBenchmark? profilerBenchmark, StreamingStage streamingStage,
        int? initialVerticalRadius = null, VolumeLodSettings? volumeSettings = null, uint placement = DemoMaterials.Stone,
        bool lightStart = false, int lightBudget = 32, bool shadowStart = false, int shadowSize = PointShadowMaps.DefaultResolution,
        bool enableColorProbe = false, WorldDaylight? daylight = null, bool measureWorld = false)
    {
        this.daylight = daylight;
        this.measureWorld = measureWorld;
        this.placement = placement;
        this.lightStart = lightStart;
        this.lightBudget = lightBudget;
        this.shadowStart = shadowStart;
        this.shadowSize = shadowSize;
        this.enableColorProbe = enableColorProbe;
        this.window = window;
        this.smoke = smoke;
        this.benchmark = benchmark;
        this.streamSmoke = streamSmoke ? new StreamingSmoke() : null;
        this.streamBenchmark = streamBenchmark;
        this.session = session;
        this.lodBenchmark = lodBenchmark;
        this.profilerBenchmark = profilerBenchmark;
        this.streamingStage = streamingStage;
        this.terrainMode = terrainMode;
        this.initialDetailRadius = initialDetailRadius;
        this.initialVerticalRadius = initialVerticalRadius;
        this.volumeSettings = volumeSettings;
        settings = session != null ? AppSettings.Load() : new AppSettings();

        if (smoke || benchmark != null)
            building = Task.Run(() => BuildFixedTerrain(new Hills(seed)));
        else
        {
            string generator = profilerBenchmark?.IsAlpine == true ? DemoWorlds.Alpine : DemoWorlds.Reference;
            terrain = session?.Terrain ?? new Terrain(DemoWorlds.Generators.Create(new WorldDefinition(seed, generator, 1)),
                retainUnloadedEdits: true);
        }
        if (session?.Definition.GeneratorId == DemoWorlds.Vertical)
        {
            position = VerticalTerrain.Spawn;
            pitch = -.2f;
        }
        else if (session?.Definition.GeneratorId == DemoWorlds.Alpine)
        {
            position = DemoWorlds.AlpineSpawn;
            yaw = -.18f;
            pitch = -.32f;
        }

        if (session?.Definition.GeneratorId == DemoWorlds.ShadowRoom)
        {
            position = new(4.5f, 4.5f, 3.5f);
            var towardDoor = Vector3.Normalize(ShadowRooms.Door.Position + new Vector3(.5f) - position);
            yaw = MathF.Atan2(towardDoor.X, -towardDoor.Z);
            pitch = MathF.Asin(towardDoor.Y);
        }
        window.Load += Load;
        window.Update += Update;
        window.Render += Render;
    }

    internal static Vertex[] CreateCrosshair()
    {
        var vertices = new List<Vertex>(24);
        Rectangle(-9, -2, 9, 2, .0002f, Vertex.CrosshairOutline);
        Rectangle(-2, -9, 2, 9, .0002f, Vertex.CrosshairOutline);
        Rectangle(-8, -1, 8, 1, .0001f, Vertex.CrosshairFill);
        Rectangle(-1, -8, 1, 8, .0001f, Vertex.CrosshairFill);
        return vertices.ToArray();

        void Rectangle(float left, float top, float right, float bottom, float depth, uint surface)
        {
            var a = new Vertex(new Vector3(left, top, depth), surface);
            var b = new Vertex(new Vector3(right, top, depth), surface);
            var c = new Vertex(new Vector3(right, bottom, depth), surface);
            var d = new Vertex(new Vector3(left, bottom, depth), surface);
            vertices.AddRange([a, b, c, a, c, d]);
        }
    }

    private static InitialTerrain BuildFixedTerrain(ITerrainGenerator generator)
    {
        // Keep the original footprint and draw order for comparisons with the archived route.
        const int side = 6;
        long start = Stopwatch.GetTimestamp();
        var world = new Terrain(generator);
        var coords = new ChunkCoord[side * side];
        var data = new SectionData[coords.Length][];
        Parallel.For(0, coords.Length, index =>
        {
            var coord = new ChunkCoord(index % side, index / side);
            coords[index] = coord;
            data[index] = world.GenerateChunk(coord);
        });
        for (int i = 0; i < coords.Length; i++)
            world.Load(coords[i], data[i]);
        long generated = Stopwatch.GetTimestamp();

        var meshes = new (ChunkCoord Coord, Vertex[] Vertices)[coords.Length];
        Parallel.For(0, meshes.Length, index =>
        {
            var coord = coords[index];
            meshes[index] = (coord, world.BuildMesh(coord));
        });
        return new InitialTerrain(world, meshes, Stopwatch.GetElapsedTime(start, generated).TotalMilliseconds,
            Stopwatch.GetElapsedTime(generated).TotalMilliseconds);
    }

    private Vector3 Forward => new(
        MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));

    private void Load()
    {
        if (initialVerticalRadius.HasValue && (terrain!.RequiresSectionStreaming || volumeSettings.HasValue))
        {
            volumeLod = new VolumeLodStreamer(terrain, (mesh, v) => renderer!.SetVolumeMesh(mesh, v), volumeSettings,
                (mesh, v) => renderer!.SetAoMesh(mesh, v));
            if (session != null)
            {
                bool room = session.Definition.GeneratorId == DemoWorlds.ShadowRoom;
                worldLights = new(room ? new(-4.5f, 6.5f, 1.5f) : position + 5 * Forward, lightStart, lightBudget,
                    volumeLod, terrain.Bounds, shadowSize, shadowStart, room ? .055f : .18f, daylight);
            }
        }
        renderer = new VulkanRenderer(window, session?.Materials ?? DemoMaterials.Registry, terrain?.WorldHeight ?? LayeredTerrain.ReferenceHeight, CreateCrosshair(), measureWorld || benchmark != null || streamBenchmark != null || lodBenchmark != null,
            terrainMode, interactivePresentation: session != null || profilerBenchmark != null,
            enableProfiler: session != null || smoke || profilerBenchmark != null, defaultTextures: session != null, voxelAo: volumeSettings?.Ao, lighting: worldLights?.Frame,
            enableColorProbe: enableColorProbe);
        renderer.SetVSync(settings.VSync);
        if (session != null)
        {
            profilerStorage = new EngineProfiler();
            captureStorage = new ProfilerCapture();
        }
        if (initialVerticalRadius is int verticalRadius)
        {
            if (volumeLod != null) renderer.TerrainArenaLimit = VolumeLodStreamer.ArenaBytesLimit;
            sections = new SectionStreamer(terrain!, volumeLod == null ? renderer.SetSectionMesh : null);
            sections.SetRadii(initialDetailRadius, verticalRadius);
        }
        else if (building == null)
        {
            if (session != null || lodBenchmark != null || profilerBenchmark != null)
                lod = new LodStreamer(terrain!, PublishLodMesh, lodBenchmark == null ? null : lodBenchmark.Built,
                    profilerBenchmark?.Study?.LodBuild, streamingStage >= StreamingStage.Lod, streamingStage == StreamingStage.Batched);
            Action<ChunkCoord>? invalidate = lod == null ? null : lod.Invalidate;
            streamer = new TerrainStreamer(terrain!, PublishStreamingMesh, invalidate,
                profilerBenchmark?.Study?.Generation, profilerBenchmark?.Study?.Meshing,
                streamingStage >= StreamingStage.Detail, streamingStage == StreamingStage.Batched);
            streamer.SetDetailRadius(initialDetailRadius);
            if (streamSmoke != null || streamBenchmark != null || lodBenchmark != null || profilerBenchmark != null)
                return;
        }
        if (benchmark != null)
            return;

        input = window.CreateInput();
        keyboard = input.Keyboards.FirstOrDefault();
        mouse = input.Mice.FirstOrDefault();
        if (keyboard != null)
            keyboard.KeyDown += OnKeyDown;
        if (mouse != null)
        {
            mouse.MouseMove += OnMouseMove;
            mouse.MouseDown += OnMouseDown;
        }
        window.FocusChanged += OnFocusChanged;
        window.Title = "Voxelith | Click to fly | F2 settings";
    }

    private void PublishStreamingMesh(ChunkCoord coord, Vertex[] vertices)
    {
        renderer!.SetMesh(coord, vertices);
        profilerBenchmark?.ObserveMesh(coord, vertices);
        lod?.FineChanged(coord, terrain!.IsLoaded(coord));
        streamSmoke?.Published(coord, vertices);
    }

    private void PublishLodMesh(LodTile tile, Vertex[] vertices)
    {
        renderer!.SetLodMesh(tile, vertices);
        lodBenchmark?.Published(tile, vertices);
    }

    private void Update(double delta)
    {
        if (profilerBenchmark != null)
        {
            profilerBenchmark.Update(terrain!, streamer!, lod!, renderer!);
            return;
        }
        if (terrain == null && building is { IsCompleted: true })
        {
            var result = building.GetAwaiter().GetResult();
            terrain = result.Terrain;
            benchmark?.TerrainReady(result.Terrain, result.GenerationMs, result.MeshingMs);
            foreach (var (coord, vertices) in result.Meshes)
                renderer!.SetMesh(coord, vertices);
        }

        if (benchmark != null || smoke || streamSmoke != null || streamBenchmark != null || lodBenchmark != null)
        {
            if (smokeTimer.Elapsed > TimeSpan.FromSeconds(benchmark != null || streamBenchmark != null || lodBenchmark != null ? 180 : smoke ? 60 : 20))
                throw new TimeoutException("Vulkan run did not finish within its time limit.");
            return;
        }

        session?.Update();
        if (daylight != null) daylight.Update(worldLights!.Frame, delta);
        if (profilerCapture?.Complete == true)
            FinishProfilerCapture();
        if (window.FramebufferSize.X > 0 && window.FramebufferSize.Y > 0)
        {
            if (sections != null)
                streamingPump.Update(position, sections, renderer!, profilerCapture != null,
                    profiler != null || profilerCapture != null, volumeLod);
            else if (streamingStage == StreamingStage.Batched && streamer != null && lod != null)
                streamingPump.Update(position, streamer, lod, renderer!, profilerCapture != null, profiler != null || profilerCapture != null);
        }
        if (!captured || keyboard == null)
            return;

        Vector3 horizontal = new(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        Vector3 right = new(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        Vector3 movement = Vector3.Zero;
        if (keyboard.IsKeyPressed(Key.W)) movement += horizontal;
        if (keyboard.IsKeyPressed(Key.S)) movement -= horizontal;
        if (keyboard.IsKeyPressed(Key.D)) movement += right;
        if (keyboard.IsKeyPressed(Key.A)) movement -= right;
        if (keyboard.IsKeyPressed(Key.Space)) movement += Vector3.UnitY;
        if (keyboard.IsKeyPressed(Key.ControlLeft)) movement -= Vector3.UnitY;

        float speed = keyboard.IsKeyPressed(Key.ShiftLeft) ? 30 : 10;
        if (movement != Vector3.Zero)
            position += Vector3.Normalize(movement) * speed * (float)Math.Min(delta, .05);
    }

    private void Render(double delta) => Render(delta, out _);

    private void Render(double delta, out DrawTiming timing)
    {
        timing = default;
        if (profilerBenchmark != null)
        {
            if (profilerBenchmark.Draw(terrain!, streamer!, lod!, renderer!))
            {
                AutomationFinished = true;
                window.Close();
            }
            return;
        }
        if (benchmark != null)
        {
            if (terrain != null)
                RenderBenchmark(benchmark, terrain, renderer!);
            return;
        }

        if (streamBenchmark != null)
        {
            if (streamBenchmark.Draw(terrain!, streamer!, renderer!))
            {
                AutomationFinished = true;
                window.Close();
            }
            return;
        }

        if (lodBenchmark != null)
        {
            if (lodBenchmark.Draw(terrain!, streamer!, lod!, renderer!))
            {
                AutomationFinished = true;
                window.Close();
            }
            return;
        }

        var activeProfiler = settingsMenu == null ? profiler : null;
        bool profile = activeProfiler != null || profilerCapture != null;
        var batch = streamingPump.Take(profilerCapture != null);
        var phases = batch.Phases;
        long frameAllocationStart = phases.Enabled ? GC.GetAllocatedBytesForCurrentThread() : 0;
        long cpuStart = profile ? Stopwatch.GetTimestamp() : 0;
        int streamingUploads = 0;
        if (streamer != null)
        {
            var size = window.FramebufferSize;
            if (size.X <= 0 || size.Y <= 0)
                return;
            if (streamingStage != StreamingStage.Batched || lod == null)
            {
                streamingUploads = streamer.Tick(position, ref phases);
                lod?.Tick(position, TerrainStreamer.UploadLimit - streamingUploads, streamer.DetailRadius, ref phases);
            }
            else
                lod.RefreshCut(ref phases);
        }
        else if (sections == null)
        {
            RebuildDirtyMeshes();
        }
        if (volumeSettings?.Ao != null && volumeLod != null)
        {
            renderer!.AoEye = position;
            renderer.AoRadius = volumeLod.ActiveAoRadius;
        }
        var viewProjection = ViewProjection(position, position + Forward);
        worldLights?.FollowCamera(position);
        double sceneCpu = profile ? Stopwatch.GetElapsedTime(cpuStart).TotalMilliseconds + batch.Workload.Ms : 0;
        settingsMenu?.Update(settings.VSync, settingsSaveError, renderer!.UncappedPresentAvailable);
        if (!renderer!.Draw(viewProjection, out timing, volumeLod?.DrawList ?? sections?.DrawList ?? lod?.DrawList,
                settingsMenu?.Canvas ?? activeProfiler?.Canvas, profile, ref phases) || terrain == null)
            return;

        if (profile)
        {
            var phase = phases.Start();
            var state = ProfilerState.Read(terrain, streamer, lod, renderer, timing, sections, volumeLod);
            phases.StateSample.End(phase);
            double mainCpu = sceneCpu + timing.UploadMs + timing.RecordAndSubmitMs;
            if (activeProfiler != null)
            {
                phase = phases.Start();
                activeProfiler.Sample(delta, mainCpu, timing, state);
                phases.OverlaySample.End(phase);
            }
            profilerCapture?.Sample(delta, position, mainCpu, timing, state, renderer.PresentMode, in phases,
                GC.GetAllocatedBytesForCurrentThread() - frameAllocationStart + batch.Workload.Bytes);
        }

        if (streamSmoke != null)
        {
            if (streamSmoke.Advance(terrain, streamer!, renderer.MeshCount, streamingUploads, ref position))
            {
                AutomationFinished = true;
                window.Close();
            }
            return;
        }

        if (smoke)
        {
            RunSmokeStep();
            return;
        }

        titleFrames++;
        titleElapsed += delta;
        if (titleElapsed >= .5)
        {
            string controls = captured ? "Esc releases mouse" : "Click to fly";
            if (session != null)
            {
                int width = (sections?.HorizontalRadius ?? streamer!.DetailRadius) * 2 + 1;
                controls += $" | Detail {width}x{width} (F6/F7)";
                if (sections != null)
                    controls += $" | Y {sections.VerticalRadius * 2 + 1} (F9/F10)";
                if (daylight != null) controls = daylight.Status(worldLights!.Frame) + " | " + controls;
                if (worldLights != null) controls += worldLights.Frame.Enabled ? $" | L lights {renderer!.SelectedLights}/{worldLights.Frame.Limit} | H {worldLights.ShadowStatus}" : " | L lights off";
                controls += " | F2 settings | F3 profiler";
                if (volumeSettings?.Ao != null)
                    controls += renderer!.AoStrength > 0 ? " | F8 AO on" : " | F8 AO off";
                controls += profilerCapture != null ? $" | REC {profilerCapture.SecondsRemaining}s (F4 stop)" :
                    captureExport?.IsCompleted == false ? " | Saving capture" : " | F4 capture";
            }
            if (session?.SaveError != null)
                controls += " | Save failed (F5 retries)";
            window.Title = $"Voxelith | {titleFrames / titleElapsed:F0} FPS | {controls}" + (session == null ? "" : $" | {session.Materials[placement].Key}");
            titleElapsed = 0;
            titleFrames = 0;
        }
    }

    private Matrix4x4 ViewProjection(Vector3 eye, Vector3 target)
    {
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, renderer!.AspectRatio, .1f,
            volumeSettings?.FarClip ?? (lod == null ? 512f : LodStreamer.FarClip));
        projection.M22 = -projection.M22;
        if (worldLights?.Frame.Enabled == true) worldLights.Frame.SetCamera(eye, Forward, projection);
        return view * projection;
    }

    private void RebuildDirtyMeshes()
    {
        foreach (var coord in dirty)
            renderer!.SetMesh(coord, terrain!.BuildMesh(coord));
        dirty.Clear();
    }

    private void RenderBenchmark(BenchmarkRun run, Terrain world, VulkanRenderer graphics)
    {
        if (run.Complete)
        {
            run.Finish(graphics);
            AutomationFinished = true;
            window.Close();
            return;
        }

        var start = run.BeginFrame();
        var frame = run.GetFrame();
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        double applyMs = 0;
        if (frame.Edit is { } edit)
        {
            long applyStart = Stopwatch.GetTimestamp();
            Edit(edit.Cell, edit.Material);
            applyMs = Stopwatch.GetElapsedTime(applyStart).TotalMilliseconds;
            if (dirty.Count != edit.ExpectedMeshes || world.Get(edit.Cell) != edit.Material)
                throw new InvalidOperationException($"Benchmark edit did not apply as expected at {edit.Cell}.");
        }

        int rebuilt = dirty.Count;
        long meshStart = rebuilt > 0 ? Stopwatch.GetTimestamp() : 0;
        RebuildDirtyMeshes();
        double meshMs = rebuilt > 0 ? Stopwatch.GetElapsedTime(meshStart).TotalMilliseconds : 0;
        var viewProjection = ViewProjection(frame.Eye, frame.Target);
        double beforeDrawMs = Stopwatch.GetElapsedTime(start.Timestamp).TotalMilliseconds;
        if (!graphics.Draw(viewProjection, out var timing))
            throw new InvalidOperationException("Benchmark lost the swapchain. Restart the run.");

        if (run.IsMeasuring && timing.UploadedMeshes != rebuilt)
            throw new InvalidOperationException("Benchmark frame did not upload the expected meshes.");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        run.Record(start, frame, applyMs, meshMs, beforeDrawMs, rebuilt, allocated, timing);
    }

    private void RunSmokeStep()
    {
        smokeFrames++;
        if (smokeFrames == 1)
        {
            profiler = new EngineProfiler();
            MeshingSmoke.Run();
            var cell = new Cell(Terrain.ChunkSize, 0, Terrain.ChunkSize);
            var hit = terrain!.Cast(new Vector3(cell.X + .5f, -.5f, cell.Z + .5f), Vector3.UnitY, 2);
            if (hit?.Hit != cell || hit.Value.Previous != cell with { Y = -1 })
                throw new InvalidOperationException("Ray did not identify the chunk corner voxel.");

            ChunkCoord[] neighbors = [new(1, 0), new(0, 1)];
            Edit(cell, VoxelMaterial.Air);
            if (!dirty.SetEquals([.. neighbors, new(1, 1)]) || terrain.Get(cell) != VoxelMaterial.Air)
                throw new InvalidOperationException("Chunk corner edit did not invalidate its two neighbors.");
            foreach (var coord in dirty)
                MeshingSmoke.CheckCoverage(DenseChunkReference.Read(terrain, coord), terrain.BuildMesh(coord));
        }
        if (smokeFrames == 2)
        {
            var cell = new Cell(Terrain.ChunkSize, 0, Terrain.ChunkSize);
            Edit(cell, DemoMaterials.Stone);
            if (terrain!.Get(cell) != DemoMaterials.Stone)
                throw new InvalidOperationException("The removed voxel could not be placed again.");
            window.Size = new Vector2D<int>(840, 540);
        }
        if (smokeFrames == 19)
            profiler = null;
        if (smokeFrames == 20)
        {
            if (window.FramebufferSize != new Vector2D<int>(840, 540))
                throw new InvalidOperationException("Smoke test framebuffer did not resize.");
            Console.WriteLine("Smoke test passed: terrain and profiler presented, boundary voxel removed and placed, framebuffer resized.");
            AutomationFinished = true;
            window.Close();
        }
    }

    private void OnKeyDown(IKeyboard _, Key key, int scanCode)
    {
        if (key == Key.F4 && captureStorage != null)
        {
            if (profilerCapture != null)
                FinishProfilerCapture();
            else if (captureExport?.IsCompleted != false)
            {
                captureExport?.GetAwaiter().GetResult();
                captureStorage.Start();
                profilerCapture = captureStorage;
            }
            return;
        }
        if (settingsMenu != null)
        {
            if (key is Key.Escape or Key.F2)
                CloseSettings();
            else if (key is Key.Enter or Key.Space)
                ToggleVSync();
            return;
        }
        if (daylight?.Handle(key, worldLights!.Frame) == true) return;
        if (worldLights?.Handle(key, position, Forward) == true) return;
        if (key == Key.F2 && session != null)
        {
            Capture(false);
            settingsPointer = mouse?.Position ?? Vector2.Zero;
            settingsMenu = new SettingsMenu();
            return;
        }
        if (key == Key.Escape)
            Capture(false);
        if (key == Key.F3 && profilerStorage != null)
        {
            profiler = profiler == null ? profilerStorage : null;
            profiler?.Restart();
        }
        if (session != null && key is Key.LeftBracket or Key.RightBracket)
        {
            int limit = session.WideEdits ? session.Materials.Count : 9;
            int delta = key == Key.RightBracket ? 1 : -1;
            placement = (uint)(1 + ((int)placement - 1 + delta + limit - 1) % (limit - 1));
        }
        if (key == Key.F8 && volumeSettings?.Ao is { } config)
            renderer!.AoStrength = renderer.AoStrength > 0 ? 0 : config.Strength;
        if (key == Key.F5)
            session?.RequestSave();
        if (session != null && streamer != null && key is Key.F6 or Key.F7)
        {
            int change = key == Key.F6 ? -1 : 1;
            streamer.SetDetailRadius(Math.Clamp(streamer.DetailRadius + change, 0, TerrainStreamer.MaxRadius));
        }
        if (sections != null)
        {
            if (key is Key.F6 or Key.F7)
                sections.SetRadii(Math.Clamp(sections.HorizontalRadius + (key == Key.F6 ? -1 : 1), 0,
                    SectionStreamer.MaxHorizontalRadius), sections.VerticalRadius);
            if (key is Key.F9 or Key.F10)
                sections.SetRadii(sections.HorizontalRadius, Math.Clamp(sections.VerticalRadius + (key == Key.F9 ? -1 : 1),
                    1, SectionStreamer.MaxVerticalRadius));
        }
    }

    private void CloseSettings()
    {
        settingsMenu = null;
        profiler?.Restart();
    }

    private void ToggleVSync()
    {
        settings = settings with { VSync = !settings.VSync };
        renderer!.SetVSync(settings.VSync);
        settingsSaveError = !settings.Save();
    }

    private void FinishProfilerCapture()
    {
        var capture = profilerCapture;
        profilerCapture = null;
        if (capture?.HasFrames == true)
            captureExport = Task.Run(() => capture.Save());
    }

    private void OnFocusChanged(bool focused)
    {
        if (!focused)
            Capture(false);
    }

    private void OnMouseMove(IMouse _, Vector2 cursor)
    {
        if (settingsMenu != null)
        {
            settingsPointer = cursor;
            return;
        }
        if (!captured)
            return;

        if (lastMousePosition is Vector2 previous)
        {
            var movement = (cursor - previous) * .0025f;
            yaw = MathF.IEEERemainder(yaw + movement.X, MathF.Tau);
            pitch = Math.Clamp(pitch - movement.Y, -1.55f, 1.55f);
        }

        lastMousePosition = cursor;
    }

    private void OnMouseDown(IMouse _, MouseButton button)
    {
        if (settingsMenu != null)
        {
            var size = window.Size;
            var framebuffer = window.FramebufferSize;
            if (button == MouseButton.Left && size.X > 0 && size.Y > 0)
            {
                var pixels = settingsPointer * new Vector2((float)framebuffer.X / size.X, (float)framebuffer.Y / size.Y);
                switch (settingsMenu.Hit(pixels, framebuffer.X, framebuffer.Y))
                {
                    case SettingsAction.ToggleVSync: ToggleVSync(); break;
                    case SettingsAction.Close: CloseSettings(); break;
                }
            }
            return;
        }
        if (!captured)
        {
            if (button == MouseButton.Left)
                Capture(true);
            return;
        }

        EditAtCrosshair(button);
    }

    private void EditAtCrosshair(MouseButton button)
    {
        var target = terrain?.Cast(position, Forward, 18, stopAtUnknown: sections != null);
        if (target is not { } hit)
            return;
        if (button == MouseButton.Middle && terrain!.TryGetHandle(hit.Hit, out var picked) && picked != 0)
            placement = picked;
        if (button == MouseButton.Left)
            Edit(hit.Hit, VoxelMaterial.Air);
        if (button == MouseButton.Right && hit.Previous is Cell previous && !IsCameraCell(previous))
            Edit(previous, placement);
    }

    private bool IsCameraCell(Cell cell) =>
        cell.X == MathF.Floor(position.X) && cell.Y == MathF.Floor(position.Y) && cell.Z == MathF.Floor(position.Z);

    private void Edit(Cell cell, MaterialHandle material)
    {
        if (sections != null)
        {
            if (sections.Edit(cell, material))
                volumeLod?.Invalidate(cell);
            return;
        }
        if (streamer != null)
        {
            streamer.Edit(cell, material);
            return;
        }

        Span<ChunkCoord> affected = stackalloc ChunkCoord[3];
        int count = terrain!.Set(cell, material, affected);
        foreach (var coord in affected[..count])
            dirty.Add(coord);
    }

    private void Capture(bool enabled)
    {
        if (mouse == null || enabled == captured)
            return;
        captured = enabled;
        lastMousePosition = null;
        mouse.Cursor.CursorMode = enabled ? CursorMode.Raw : CursorMode.Normal;
    }

    public void Dispose()
    {
        FinishProfilerCapture();
        captureExport?.GetAwaiter().GetResult();
        input?.Dispose();
        lod?.Dispose();
        streamer?.Dispose();
        sections?.Dispose();
        volumeLod?.Dispose();
        renderer?.Dispose();
    }
}
