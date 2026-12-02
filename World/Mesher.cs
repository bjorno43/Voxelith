using System.Numerics;

namespace Voxelith.World;

internal readonly record struct Vertex(Vector3 Position, uint Surface)
{
    public const uint CrosshairOutline = 0x80000000;
    public const uint CrosshairFill = 0x80000001;
    public const int LodShift = 27;
    public const uint SlotMask = 0x00ff_ffff;
    public static uint Pack(uint slot, int direction) => slot <= SlotMask && (uint)direction < 6
        ? (slot << 3) | (uint)direction : throw new ArgumentOutOfRangeException(nameof(slot));
}

internal interface IMeshingVolume
{
    int Layers { get; }
    bool IsSolid(int x, int y, int z);
    MaterialHandle MaterialOnFace(int x, int y, int z, int direction);
}

internal interface IQuadSink
{
    void Quad(uint handle, int direction, Vector3 a, Vector3 b, Vector3 c, Vector3 d);
}

internal readonly struct VertexQuads(List<Vertex> vertices, MaterialRegistry? materials = null) : IQuadSink
{
    public void Quad(uint handle, int direction, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        uint surface = Vertex.Pack(materials?[handle].GpuSlot ?? handle, direction);
        vertices.Add(new(a, surface));
        vertices.Add(new(b, surface));
        vertices.Add(new(c, surface));
        vertices.Add(new(a, surface));
        vertices.Add(new(c, surface));
        vertices.Add(new(d, surface));
    }
}

internal static class Mesher
{
    private const int Size = Terrain.ChunkSize;
    public const int DirectionCount = 6;

    private readonly record struct Face(Cell Neighbor, Vector3 Axis, Vector3 U, Vector3 V,
        int Slices, int Width, int Rows)
    {
        public int PlaneArea => Width * Rows;

        public int Index(int x, int y, int z) => Neighbor.X != 0 ? (x * Rows + z) * Width + y :
            Neighbor.Y != 0 ? (y * Rows + x) * Width + z :
            (z * Rows + y) * Width + x;
    }

    // Paired signs use the same U/V basis, with U × V pointing along the positive axis.
    // Direction indices are part of the vertex format shared with terrain.frag.glsl.
    private static readonly Face[] Faces =
    [
        new(new( 1, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Size, Size, Size),
        new(new(-1, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Size, Size, Size),
        new(new(0,  1, 0), Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, Size, Size, Size),
        new(new(0, -1, 0), Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, Size, Size, Size),
        new(new(0, 0,  1), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Size, Size, Size),
        new(new(0, 0, -1), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Size, Size, Size)
    ];

    public static Cell FaceNormal(int direction) => Faces[direction].Neighbor;

    public static Vertex[] Build(SectionNeighborhood section)
    {
        var vertices = new List<Vertex>();
        Append(section, vertices);
        return vertices.ToArray();
    }

    public static void Append(SectionNeighborhood section, List<Vertex> vertices, int originY = 0) =>
        SectionMeshWork.Visit(section, new VertexQuads(vertices, section.Materials), originY);

    public static Vertex[] Build<T>(T chunk, MaterialRegistry? materials = null) where T : struct, IMeshingVolume
    {
        var vertices = new List<Vertex>();
        AppendVolume(chunk, vertices, materials: materials);
        return vertices.ToArray();
    }

    public static void AppendVolume<T>(T chunk, List<Vertex> vertices, int originY = 0, MaterialRegistry? materials = null) where T : struct, IMeshingVolume
    {
        int layers = chunk.Layers;
        int cells = Size * Size * layers;
        Span<Face> faces = stackalloc Face[DirectionCount];
        for (int direction = 0; direction < DirectionCount; direction++)
        {
            var face = Faces[direction];
            faces[direction] = face.Neighbor.X != 0 ? face with { Width = layers } :
                face.Neighbor.Y != 0 ? face with { Slices = layers } : face with { Rows = layers };
        }
        var scratch = System.Buffers.ArrayPool<uint>.Shared.Rent(DirectionCount * cells);
        try
        {
            var masks = scratch.AsSpan(0, DirectionCount * cells);
            masks.Clear();

            for (int y = 0; y < chunk.Layers; y++)
            for (int z = 0; z < Size; z++)
            for (int x = 0; x < Size; x++)
            {
                if (!chunk.IsSolid(x, y, z))
                    continue;

                for (int direction = 0; direction < Faces.Length; direction++)
                {
                    var face = faces[direction];
                    if (!chunk.IsSolid(x + face.Neighbor.X, y + face.Neighbor.Y, z + face.Neighbor.Z))
                        masks[direction * cells + face.Index(x, y, z)] = chunk.MaterialOnFace(x, y, z, direction);
                }
            }

            var origin = new Vector3(0, originY, 0);
            for (int direction = 0; direction < Faces.Length; direction++)
            {
                var face = faces[direction];
                var directionalMask = masks.Slice(direction * cells, cells);
                for (int slice = 0; slice < face.Slices; slice++)
                {
                    MergePlane(directionalMask.Slice(slice * face.PlaneArea, face.PlaneArea), face,
                        direction, slice + ((direction & 1) == 0 ? 1 : 0), 1, origin, new VertexQuads(vertices, materials));
                }
            }
        }
        finally { System.Buffers.ArrayPool<uint>.Shared.Return(scratch); }
    }

    public static void AppendBoundary(Span<MaterialHandle> mask, int direction, int width, int step, int size,
        VertexQuads sink) => MergePlane(mask, Faces[direction] with { Width = width, Rows = width },
        direction, (direction & 1) == 0 ? size : 0, step, Vector3.Zero, sink);

    public static void AppendFace(Span<MaterialHandle> mask, int direction, int width, int rows, int step, int plane,
        Vector3 offset, VertexQuads sink) =>
        MergePlane(mask, Faces[direction] with { Width = width, Rows = rows }, direction, plane, step, offset, sink);

    internal static void SectionPlane<T, TSink>(Span<T> mask, int direction, int slice, int originY, TSink sink)
        where T : unmanaged, IBinaryInteger<T> where TSink : struct, IQuadSink =>
        MergePlane(mask, Faces[direction], direction, slice + ((direction & 1) == 0 ? 1 : 0), 1, new(0, originY, 0), sink);

    private static void MergePlane<T, TSink>(Span<T> mask, Face face, int direction, int plane, int step,
        Vector3 origin, TSink sink) where T : unmanaged, IBinaryInteger<T> where TSink : struct, IQuadSink
    {
        for (int v = 0; v < face.Rows; v++)
        for (int u = 0; u < face.Width;)
        {
            int rowStart = v * face.Width + u;
            var material = mask[rowStart];
            if (material == T.Zero)
            {
                u++;
                continue;
            }

            var (width, height) = ConsumeRectangle(mask, face.Width, face.Rows, u, v, material);

            bool positive = (direction & 1) == 0;
            var a = origin + face.Axis * plane + face.U * (u * step) + face.V * (v * step);
            var b = a + face.U * (width * step);
            var vEdge = face.V * (height * step);
            var d = a + vEdge;
            var c = b + vEdge;
            if (!positive)
                (b, d) = (d, b);

            sink.Quad(uint.CreateChecked(material), direction, a, b, c, d);
            u += width;
        }
    }

    internal static (int Width, int Height) ConsumeRectangle<T>(Span<T> mask, int stride, int rows,
        int u, int v, T value) where T : unmanaged, IBinaryInteger<T>
    {
        int start = v * stride + u;
        int width = 1, height = 1;
        while (u + width < stride && mask[start + width] == value) width++;
        while (v + height < rows && IsSolidRow(mask.Slice(start + height * stride, width), value)) height++;
        for (int row = 0; row < height; row++) mask.Slice(start + row * stride, width).Clear();
        return (width, height);
    }

    private static bool IsSolidRow<T>(ReadOnlySpan<T> row, T material) where T : unmanaged, IBinaryInteger<T>
    {
        foreach (var cell in row)
            if (cell != material)
                return false;
        return true;
    }
}
