using System.Numerics;
using System.Runtime.Intrinsics;
using Voxelith.Benchmarks;

namespace Voxelith.World;

// Each lease is confined to one synchronous worker invocation. Only the center and six face slabs are read.
internal sealed partial class SectionMeshWork
{
    private const int Pitch = 18, Layer = Pitch * Pitch, Cells = Layer * Pitch;
    private const int MaxMaterials = SectionData.Volume + 6 * 256;
    private const int RetainedLimit = SectionStreamer.JobLimit + VolumeLodStreamer.JobLimit;
    private static readonly Stack<SectionMeshWork> pool = new(RetainedLimit);
    private static int leased, peakLeases;
    private static long liveBytes, peakBytes;
    private long managedBytes;
    private readonly byte[] small = new byte[Cells];
    private ushort[]? large;
    private uint[]? handles;
    private Dictionary<uint, ushort>? tokens;
    private bool identity, promoted;

    internal static (long LiveBytes, long PeakBytes, int PeakLeases) Memory
    {
        get { lock (pool) return (liveBytes, peakBytes, peakLeases); }
    }

    private static SectionMeshWork Rent()
    {
        lock (pool)
        {
            peakLeases = Math.Max(peakLeases, ++leased);
            if (pool.TryPop(out var work)) return work;
            long start = GC.GetAllocatedBytesForCurrentThread();
            work = new SectionMeshWork();
            work.Charge(start);
            return work;
        }
    }

    private void Charge(long start)
    {
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        managedBytes += bytes;
        lock (pool) { liveBytes += bytes; peakBytes = Math.Max(peakBytes, liveBytes); }
    }

    private void Return()
    {
        lock (pool)
        {
            leased--;
            if (pool.Count < RetainedLimit) pool.Push(this);
            else liveBytes -= managedBytes;
        }
    }

    private void Begin(bool direct)
    {
        identity = direct;
        promoted = false;
        if (direct) return;
        if (tokens == null)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            tokens = new(MaxMaterials);
            handles = new uint[MaxMaterials + 1];
            Charge(start);
        }
        tokens.Clear();
    }

    private static int At(int x, int y, int z) => (y + 1) * Layer + (z + 1) * Pitch + x + 1;
    private void Store(int index, uint handle)
    {
        if (identity) { small[index] = checked((byte)handle); return; }
        ushort token = 0;
        if (handle != 0 && !tokens!.TryGetValue(handle, out token))
        {
            token = checked((ushort)(tokens.Count + 1));
            tokens.Add(handle, token);
            handles![token] = handle;
            if (token == 256)
            {
                if (large == null)
                {
                    long start = GC.GetAllocatedBytesForCurrentThread();
                    large = new ushort[Cells];
                    Charge(start);
                }
                for (int i = 0; i < Cells; i++) large[i] = small[i];
                promoted = true;
            }
        }
        if (promoted) large![index] = token;
        else small[index] = (byte)token;
    }

    private void Center(SectionData data)
    {
        if (data.Diversity == 1)
        {
            Store(At(0, 0, 0), data.Get(0));
            byte token = small[At(0, 0, 0)];
            for (int y = 0; y < 16; y++)
            for (int z = 0; z < 16; z++)
                small.AsSpan(At(0, y, z), 16).Fill(token);
            return;
        }
        for (int y = 0; y < 16; y++)
        for (int z = 0; z < 16; z++)
        {
            int voxel = Terrain.Offset(0, y, z), offset = At(0, y, z);
            if (identity)
                for (int x = 0; x < 16; x++) small[offset + x] = (byte)data.Get(voxel + x);
            else
                for (int x = 0; x < 16; x++) Store(offset + x, data.Get(voxel + x));
        }
    }

    internal static int Visit<TSink>(SectionNeighborhood section, TSink sink, int originY = 0)
        where TSink : struct, IQuadSink
    {
        if (section.Center.State is SectionState.Empty or SectionState.Unknown) return 0;
        var work = Rent();
        try
        {
            using (SectionWorkStudy.Measure(SectionWorkStudy.Phase.Unpack))
            {
                bool direct = section.Center.FitsByte;
                for (int side = 0; side < 6; side++) direct &= section.Neighbor(side).FitsByte;
                work.Begin(direct);
                work.Center(section.Center);
                for (int side = 0; side < 6; side++)
                {
                    var data = section.Neighbor(side);
                    for (int v = 0; v < 16; v++)
                    for (int u = 0; u < 16; u++)
                    {
                        var p = VolumeSeams.Outside(side, 16, u, v);
                        int index = At(p.X, p.Y, p.Z);
                        if (section.HideUnknownFaces && data.State == SectionState.Unknown)
                        {
                            // Halo-only occluder. Its token is never emitted as a material.
                            if (work.promoted) work.large![index] = 1; else work.small[index] = 1;
                        }
                        else work.Store(index, data.Get(SectionCoord.Index(p)));
                    }
                }
            }
            work.Emit(sink, originY, false);
            return work.promoted ? 16 : 8;
        }
        finally { work.Return(); }
    }

    internal static void AppendDetail(VolumeGrid grid, VolumeGrid[][] neighbors, VertexQuads sink)
    {
        var work = Rent();
        try
        {
            work.FillDetailHalo(grid, neighbors);
            work.Emit(sink, 0, true);
        }
        finally { work.Return(); }
    }

    private void FillDetailHalo(VolumeGrid grid, VolumeGrid[][] neighbors)
    {
        using (SectionWorkStudy.Measure(SectionWorkStudy.Phase.Unpack))
        {
            // Halo values are only queried for occupancy. The emitted identity always comes from the center.
            Begin(grid.Detail.FitsByte);
            Center(grid.Detail);
            var origin = grid.Brick.Origin;
            for (int side = 0; side < 6; side++)
            {
                var touching = neighbors[side];
                var one = touching.Length == 1 ? touching[0] : null;
                bool covers = one != null && one.Contains(origin + VolumeSeams.Outside(side, 16, 0, 0)) &&
                    one.Contains(origin + VolumeSeams.Outside(side, 16, 15, 15));
                for (int v = 0; v < 16; v++)
                for (int u = 0; u < 16; u++)
                {
                    var p = VolumeSeams.Outside(side, 16, u, v);
                    var cell = origin + p;
                    uint material = 0;
                    if (covers)
                        material = one!.Brick.Level == 0 ? one.Detail.Get(SectionCoord.Index(cell)) : one.MaterialAt(cell, 0);
                    else
                        foreach (var other in touching)
                            if (other.Contains(cell)) { material = other.MaterialAt(cell, 0); break; }
                    Store(At(p.X, p.Y, p.Z), material == 0 ? 0u : 1u);
                }
            }
        }
    }

    private readonly record struct Resolved<TSink>(SectionMeshWork Work, TSink Sink) : IQuadSink where TSink : struct, IQuadSink
    {
        public void Quad(uint token, int side, Vector3 a, Vector3 b, Vector3 c, Vector3 d) =>
            Sink.Quad(Work.handles![token], side, a, b, c, d);
    }

    private void Emit<TSink>(TSink sink, int originY, bool boundariesLast, AoScratch? ao = null, MaterialRegistry? registry = null) where TSink : struct, IQuadSink
    {
        if (identity) Mesh<byte, TSink>(small, sink, originY, boundariesLast, ao, registry);
        else if (promoted) Mesh<ushort, Resolved<TSink>>(large!, new(this, sink), originY, boundariesLast, ao, registry);
        else Mesh<byte, Resolved<TSink>>(small, new(this, sink), originY, boundariesLast, ao, registry);
    }

    private void Mesh<T, TSink>(T[] data, TSink sink, int originY, bool boundariesLast, AoScratch? ao, MaterialRegistry? registry)
        where T : unmanaged, IBinaryInteger<T> where TSink : struct, IQuadSink
    {
        // A row carries the 16 center occupancy bits and the two axial halo bits.
        // Extract all exposed cells in a row before touching a material or a greedy plane.
        Span<uint> rows = stackalloc uint[Pitch * Pitch];
        for (int y = -1; y <= 16; y++)
        for (int z = -1; z <= 16; z++)
        {
            int start = At(0, y, z);
            uint mask;
            if (typeof(T) == typeof(byte))
            {
                ref byte row = ref System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref data[start]);
                mask = ~Vector128.Equals(Vector128.LoadUnsafe(ref row), Vector128<byte>.Zero).ExtractMostSignificantBits() & 65535;
            }
            else
            {
                ref ushort row = ref System.Runtime.CompilerServices.Unsafe.As<T, ushort>(ref data[start]);
                uint lo = Vector128.Equals(Vector128.LoadUnsafe(ref row), Vector128<ushort>.Zero).ExtractMostSignificantBits();
                uint hi = Vector128.Equals(Vector128.LoadUnsafe(ref row, 8), Vector128<ushort>.Zero).ExtractMostSignificantBits();
                mask = ~(lo | hi << 8) & 65535;
            }
            rows[(y + 1) * Pitch + z + 1] = mask << 1 |
                (data[start - 1] != T.Zero ? 1u : 0u) | (data[start + 16] != T.Zero ? 1u << 17 : 0u);
        }

        Span<T> planes = stackalloc T[SectionData.Volume];
        Span<T> deferred = stackalloc T[6 * 256];
        int deferredSides = 0;
        for (int side = 0; side < 6; side++)
        {
            planes.Clear();
            int occupiedPlanes = 0, boundary = (side & 1) == 0 ? 15 : 0;
            for (int y = 0; y < 16; y++)
            for (int z = 0; z < 16; z++)
            {
                int row = (y + 1) * Pitch + z + 1;
                uint own = rows[row];
                uint adjacent = side switch
                {
                    0 => own >> 2, 1 => own, 2 => rows[row + Pitch] >> 1, 3 => rows[row - Pitch] >> 1,
                    4 => rows[row + 1] >> 1, _ => rows[row - 1] >> 1
                };
                uint exposed = (own >> 1) & ~adjacent & 65535;
                while (exposed != 0)
                {
                    int x = BitOperations.TrailingZeroCount(exposed);
                    exposed &= exposed - 1;
                    int slice = side < 2 ? x : side < 4 ? y : z;
                    int offset = side < 2 ? z * 16 + y : side < 4 ? x * 16 + z : y * 16 + x;
                    planes[slice * 256 + offset] = data[At(x, y, z)];
                    occupiedPlanes |= 1 << slice;
                }
            }
            while (occupiedPlanes != 0)
            {
                int slice = BitOperations.TrailingZeroCount((uint)occupiedPlanes);
                occupiedPlanes &= occupiedPlanes - 1;
                var plane = planes.Slice(slice * 256, 256);
                if (ao != null)
                {
                    AppendDetailAoPlane(ao, registry, plane, side, slice);
                    if (ao.Overflow) return;
                }
                else if (boundariesLast && slice == boundary)
                {
                    plane.CopyTo(deferred.Slice(side * 256, 256));
                    deferredSides |= 1 << side;
                }
                else Mesher.SectionPlane(plane, side, slice, originY, sink);
            }
        }
        for (int side = 0; side < 6; side++)
            if ((deferredSides & (1 << side)) != 0)
                Mesher.SectionPlane(deferred.Slice(side * 256, 256), side, (side & 1) == 0 ? 15 : 0, originY, sink);
    }
}
