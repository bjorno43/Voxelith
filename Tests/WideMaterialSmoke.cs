using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

namespace Voxelith.Tests;

internal static class WideMaterialSmoke
{
    private const uint Base = 9;
    private static uint FaceId(int side) => Base + (uint)(side + 1) * 65536;
    private sealed class Pattern(Func<Cell, uint> sample, WorldBounds bounds) : ISectionGenerator
    {
        public WorldBounds Bounds => bounds;
        public byte Sample(Cell cell) => throw new InvalidOperationException("Wide generator narrowed a handle.");
        public uint SampleHandle(Cell cell) => sample(cell);
    }

    private sealed class EmptyColumns : ITerrainGenerator
    {
        public int Height => 48;
        public GeneratedColumn SampleColumn(int x, int z) => default;
    }

    public static int Run()
    {
        Check(Unsafe.SizeOf<Vertex>() == 16 && VulkanRenderer.CheckMaterialCapacity(65547, uint.MaxValue) == 65547UL * 48,
            "vertex/table ABI");
        Reject(() => VulkanRenderer.CheckMaterialCapacity(70000, 65536));
        Reject(() => VulkanRenderer.CheckMaterialCapacity((1 << 24) + 1, uint.MaxValue));
        bool rejected = false;
        try { Vertex.Pack(1U << 24, 0); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Check(rejected && (Vertex.Pack(Vertex.SlotMask, 5) & Vertex.CrosshairOutline) == 0, "slot range");

        Span<uint> keys = stackalloc uint[32];
        Span<int> counts = stackalloc int[32];
        var votes = new MaterialVotes(keys, counts);
        for (int i = 40; i >= 0; i--) votes.Add(FaceId(i));
        Check(votes.Winner() == FaceId(0), "overflow tie rank");
        votes.Add(FaceId(40));
        Check(votes.Winner() == FaceId(40), "overflow identity");
        votes.Reset();
        Check(votes.Winner() == 0, "stale vote");

        var brick = VolumeBrick.At(new(-3, -3, -3), 2);
        var o = brick.Origin;
        uint Sample(Cell cell)
        {
            int x = cell.X - o.X, y = cell.Y - o.Y, z = cell.Z - o.Z;
            if ((uint)x >= 4 || (uint)y >= 4 || (uint)z >= 4) return 0;
            int ax = x is 0 or 3 ? 1 : 0, ay = y is 0 or 3 ? 1 : 0, az = z is 0 or 3 ? 1 : 0;
            if (ax + ay + az == 1) return FaceId(ax != 0 ? (x == 3 ? 0 : 1) : ay != 0 ? (y == 3 ? 2 : 3) : (z == 3 ? 4 : 5));
            return (uint)(800000 + 16 * z + 4 * y + x);
        }
        WorldBounds bounds = new(-1024, 1024);
        var terrain = new Terrain(new Pattern(Sample, bounds));
        var empty = new Dictionary<Cell, uint>();
        var grid = VolumeGrid.Generate(terrain, brick, empty);
        var sides = Enumerable.Range(0, 6).Select(_ => Array.Empty<VolumeGrid>()).ToArray();
        var fineBrick = VolumeBrick.At(brick.First.Offset(new(-1, 0, 0)), 1);
        var fine = new Terrain(new Pattern(c => c.X >= o.X - 2 && c.X < o.X && (uint)(c.Y - o.Y) < 2 &&
            (uint)(c.Z - o.Z) < 2 ? FaceId(6) : 0, bounds));
        var neighbor = VolumeGrid.Generate(fine, fineBrick, empty);
        sides[1] = [neighbor];
        var mesh = VolumeSeams.Build(grid, sides);
        var area = new float[6];
        for (int i = 0; i < mesh.Length; i += 3)
        {
            var a = mesh[i]; int side = (int)(a.Surface & 7);
            Check(grid.MaterialAt(o, side) == FaceId(side) && a.Surface == (Vertex.Pack(FaceId(side), side) | 2U << Vertex.LodShift),
                "directional winner, cell scale or packed slot");
            area[side] += Vector3.Cross(mesh[i+1].Position - a.Position, mesh[i+2].Position - a.Position).Length() / 2;
        }
        for (int side = 0; side < 6; side++) Check(area[side] == (side == 1 ? 12 : 16), "mixed-resolution face area");
        var back = Enumerable.Range(0, 6).Select(_ => Array.Empty<VolumeGrid>()).ToArray();
        back[0] = [grid];
        var fineMesh = VolumeSeams.Build(neighbor, back);
        Check(fineMesh.Length == 30 && fineMesh.All(v => ((v.Surface >> 3) & Vertex.SlotMask) == FaceId(6) &&
            (v.Surface & 7) != 0), "fine palette or duplicate interface");

        var columnWorld = new Terrain(new EmptyColumns());
        var edits = (from x in Enumerable.Range(0, 2) from z in Enumerable.Range(0, 2) from y in Enumerable.Range(0, 2)
            select new VoxelEdit(Terrain.Offset(x,y,z), FaceId(6))).ToArray();
        var column = LodMesher.Build(columnWorld, LodTile.At(new(0,0), 1), [new(0,0,edits)]);
        Check(column.Length == 36 && column.All(v => (v.Surface >> 3 & Vertex.SlotMask) == FaceId(6)),
            "column LOD wide overrides");
        uint[] dense = Enumerable.Range(0, 2 * SectionData.Volume + 13).Select(i => (uint)(i + 70000)).ToArray();
        Span<uint> scratch = stackalloc uint[SectionData.Volume];
        var pages = new CoarseFaces.Builder(dense.Length, scratch);
        pages.Add(dense);
        var packed = pages.Finish();
        Check(dense.Select((handle, i) => packed.Get(i) == handle).All(ok => ok), "coarse pages lost distinct high slots");

        StressBuffers(false);
        StressBuffers(true);
        Console.WriteLine("Wide material checks passed.");
        return 0;
    }

    private static void StressBuffers(bool diverse)
    {
        const int workers = 8;
        var brick = VolumeBrick.At(new(0, 0, 0), 6);
        uint Sample(Cell cell) => diverse ? 70000u + (uint)((cell.X >> 2) + 256 * (cell.Z >> 2)) : FaceId(4);
        var terrain = new Terrain(new Pattern(Sample, new(0, 4)));
        var edits = new Dictionary<Cell, uint>();
        using var start = new Barrier(workers);
        LodScratchStudy.PeakBytes = LodScratchStudy.PeakJobs = 0;
        LodScratchStudy.Enabled = true;
        try
        {
            var tasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
            {
                start.SignalAndWait();
                long before = GC.GetAllocatedBytesForCurrentThread();
                var grid = VolumeGrid.Generate(terrain, brick, edits);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(grid.MaterialAt(new(1023, 3, 1023), 5) == Sample(new(1023, 3, 1023)), "wide world boundary");
                return (Allocated: allocated, GridPayload: grid.PayloadBytes);
            }, TaskCreationOptions.LongRunning)).ToArray();
            Task.WaitAll(tasks);
            Check(LodScratchStudy.PeakJobs > 1 && LodScratchStudy.PeakBytes <= 129L * 1024 * 1024, "concurrent scratch limit");
            Console.WriteLine(JsonSerializer.Serialize(new { Diverse = diverse, Workers = workers, LodScratchStudy.PeakJobs, LodScratchStudy.PeakBytes,
                MaxAllocatedPerJob = tasks.Max(t => t.Result.Allocated), GridPayloadPerJob = tasks[0].Result.GridPayload }));
        }
        finally { LodScratchStudy.Enabled = false; }
    }
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
    }
    private static void Reject(Action check)
    {
        try { check(); } catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected capacity rejection.");
    }
}
