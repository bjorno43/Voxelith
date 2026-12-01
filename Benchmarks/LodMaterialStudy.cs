using System.Diagnostics;
using System.Text.Json;
using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal static class LodMaterialStudy
{
    private static readonly Dictionary<Cell, MaterialHandle> NoEdits = [];
    internal static int Run(int seed)
    {
        foreach (var name in new[] { "flat", "hills", "alpine", "vertical" })
        {
            var terrain = new Terrain(DemoWorlds.Generators.CreateSections(new(seed, name, 1)));
            // Both signed X/Z quadrants and the signed vertical route use identical selections across builds.
            var bricks = Enumerable.Range(1, 6).SelectMany(level => new[]
            {
                VolumeBrick.At(new(-3, name == "vertical" ? -3 : 1, 5), level),
                VolumeBrick.At(new(2, 1, -3), level)
            }).ToArray();
            RunSet(terrain, bricks);
            for (int repeat = 1; repeat <= 3; repeat++)
            {
                var result = RunSet(terrain, bricks);
                Console.WriteLine(JsonSerializer.Serialize(new { World = name, Repeat = repeat, result.Ms,
                    result.Allocated, result.Payload, result.Hash, result.MeshHash, result.Vertices, Bricks = bricks.Length }));
            }
        }
        return 0;
    }

    private static (double Ms, long Allocated, long Payload, ulong Hash, ulong MeshHash, long Vertices) RunSet(Terrain terrain, VolumeBrick[] bricks)
    {
        long ticks = 0, bytes = 0, payload = 0;
        ulong hash = 14695981039346656037, meshHash = 14695981039346656037;
        long vertices = 0;
        var neighbors = Enumerable.Range(0, 6).Select(_ => Array.Empty<VolumeGrid>()).ToArray();
        foreach (var brick in bricks)
        {
            long start = Stopwatch.GetTimestamp(), before = GC.GetAllocatedBytesForCurrentThread();
            var grid = VolumeGrid.Generate(terrain, brick, NoEdits);
            ticks += Stopwatch.GetTimestamp() - start;
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            payload += grid.PayloadBytes;
            for (int y = grid.BottomY; y < grid.TopY; y += grid.StepAt(y))
            for (int z = 0; z < brick.Size; z += grid.StepAt(y))
            for (int x = 0; x < brick.Size; x += grid.StepAt(y))
            for (int side = 0; side < 6; side++)
                hash = unchecked((hash ^ grid.MaterialAt(new(brick.Origin.X + x, y, brick.Origin.Z + z), side)) * 1099511628211);
            var mesh = VolumeSeams.Build(grid, neighbors);
            vertices += mesh.Length;
            foreach (var vertex in mesh)
            {
                Append(BitConverter.SingleToUInt32Bits(vertex.Position.X));
                Append(BitConverter.SingleToUInt32Bits(vertex.Position.Y));
                Append(BitConverter.SingleToUInt32Bits(vertex.Position.Z));
                Append(vertex.Surface & 7);
                Append(vertex.Surface >> 3 & Vertex.SlotMask);
                Append(vertex.Surface >> Vertex.LodShift);
            }
        }
        void Append(uint word) => meshHash = unchecked((meshHash ^ word) * 1099511628211);
        return (ticks * 1000d / Stopwatch.Frequency, bytes, payload, hash, meshHash, vertices);
    }
}
