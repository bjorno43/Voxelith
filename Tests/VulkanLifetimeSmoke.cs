using System.Diagnostics;
using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;
using Voxelith.Demo;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class VulkanLifetimeSmoke
{
    public static int Run()
    {
        for (int cycle = 0; cycle < 3; cycle++)
            RunCycle(closeWithPendingCopy: cycle % 2 == 1);
        return 0;
    }

    private static void RunCycle(bool closeWithPendingCopy)
    {
        var options = WindowOptions.DefaultVulkan;
        options.IsVisible = false;
        options.Size = new Vector2D<int>(480, 320);
        using var window = Window.Create(options);
        using var releaseWorkers = new ManualResetEventSlim();
        var terrain = new Terrain(new BlockingGenerator(releaseWorkers));
        var cut = new LodDrawList([], []);
        var overlay = new OverlayCanvas(480, 320);
        var largeMesh = new Vertex[180_000];
        Vertex[] triangle = [new(Vector3.Zero, 0), new(Vector3.UnitX, 0), new(Vector3.UnitY, 0)];
        VulkanRenderer? renderer = null;
        IInputContext? input = null;
        var near = new TerrainStreamer(terrain, (_, _) =>
            throw new InvalidOperationException("Unexpected mesh publication during test shutdown."));
        var lod = new LodStreamer(terrain, (_, _) =>
            throw new InvalidOperationException("Unexpected LOD publication during test shutdown."));
        var timeout = Stopwatch.StartNew();
        int submitted = 0, prepared = -1, copies = 0, resizes = 0;

        window.Load += () =>
        {
            renderer = new VulkanRenderer(window, DemoMaterials.Registry, terrain.WorldHeight, [],
                terrainMode: TerrainRenderMode.Verify, interactivePresentation: true, enableProfiler: true);
            input = window.CreateInput();
        };
        window.Render += elapsed =>
        {
            var graphics = renderer!;
            if (timeout.Elapsed > TimeSpan.FromSeconds(25))
                throw new TimeoutException("Renderer lifetime smoke stopped presenting.");

            if (prepared != submitted)
            {
                prepared = submitted;
                if (submitted is 0 or 1 or 3)
                {
                    var coord = new ChunkCoord(submitted, 0);
                    cut.Chunks.Add(coord);
                    graphics.SetMesh(coord, largeMesh);
                }
                if (submitted == 1)
                {
                    // Cross the candidate / indirect buffer capacity and the overlay capacity.
                    for (int x = 8; x < 148; x++)
                    {
                        var coord = new ChunkCoord(x, 0);
                        cut.Chunks.Add(coord);
                        graphics.SetMesh(coord, triangle);
                    }
                    for (int i = 0; i < 5_000; i++)
                        overlay.Rect(i % 480, i % 320, 1, 1, uint.MaxValue);
                }
                if (submitted is 1 or 2 or 3)
                {
                    window.Size = new Vector2D<int>(480 + submitted * 37, 320 + submitted * 19);
                    graphics.SetVSync(submitted == 2);
                }
            }

            FramePhases phases = new(true);
            bool presented = graphics.Draw(Matrix4x4.Identity, out _, cut, overlay, true, ref phases);
            if (phases.ArenaTransferBytes != 0)
                copies++;
            if (!presented)
                return;
            bool expectsFifo = submitted == 2 || !graphics.UncappedPresentAvailable;
            if ((graphics.PresentMode == PresentModeKHR.FifoKhr) != expectsFifo)
                throw new InvalidOperationException($"Unexpected presentation mode: {graphics.PresentMode}.");
            if (submitted is 1 or 2 or 3)
            {
                if (graphics.RenderWidth != 480 + submitted * 37 || graphics.RenderHeight != 320 + submitted * 19)
                    return;
                resizes++;
            }
            submitted++;
            if (submitted != (closeWithPendingCopy ? 4 : 5))
                return;

            if (copies != 2 || resizes != 3 || graphics.VerifiedArenaCopies != (closeWithPendingCopy ? 1 : 2) ||
                graphics.VerifiedCandidates == 0)
                throw new InvalidOperationException("Renderer lifetime smoke missed a required resize or arena verification.");

            near.Tick(Vector3.Zero);
            lod.Tick(Vector3.Zero, LodStreamer.UploadLimit, near.DetailRadius);
            if (near.InFlight == 0 || lod.InFlight == 0)
                throw new InvalidOperationException("No outstanding detail or LOD work at shutdown.");
            if (!closeWithPendingCopy)
                graphics.FinishGpuTiming();
            window.Close();
        };

        try
        {
            VulkanWindow.Run(window);
            if (submitted != (closeWithPendingCopy ? 4 : 5) || !window.IsInitialized)
                throw new InvalidOperationException("The renderer must finish before its native window is reset.");
            Console.WriteLine($"Renderer lifetime smoke: 3 resizes, {copies} arena copies, " +
                $"pending copy at close: {closeWithPendingCopy}, detail jobs: {near.InFlight}, LOD jobs: {lod.InFlight}.");
        }
        finally
        {
            releaseWorkers.Set();
            try
            {
                input?.Dispose();
            }
            finally
            {
                try
                {
                    try { near.Dispose(); }
                    finally { lod.Dispose(); }
                }
                finally
                {
                    renderer?.Dispose();
                }
            }
        }
    }

    private sealed class BlockingGenerator(ManualResetEventSlim ready) : ITerrainGenerator
    {
        public int Height => 16;

        public GeneratedColumn SampleColumn(int x, int z)
        {
            if (!ready.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("Worker shutdown gate did not open.");
            return GeneratedColumn.Layered(3, DemoMaterials.Grass, DemoMaterials.Soil, DemoMaterials.Stone);
        }
    }
}
