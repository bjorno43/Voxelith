namespace Voxelith.World;

internal static class VolumeSeams
{
    private readonly record struct Interior(VolumeGrid Grid) : IMeshingVolume
    {
        public int Layers => Terrain.ChunkSize;
        public bool IsSolid(int x, int y, int z) => (uint)x >= Layers || (uint)y >= Layers || (uint)z >= Layers ||
            Grid.Face(x, y, z, 0) != VoxelMaterial.Air;
        public MaterialHandle MaterialOnFace(int x, int y, int z, int direction) => Grid.Face(x, y, z, direction);
    }

    public static Cell Point(int side, int normal, int u, int v) => (side >> 1) switch
    {
        0 => new(normal, u, v),
        1 => new(v, normal, u),
        _ => new(u, v, normal)
    };

    public static Cell Outside(int side, int size, int u, int v) =>
        Point(side, (side & 1) == 0 ? size : -1, u, v);

    public static Vertex[] Build(VolumeGrid grid, VolumeGrid[][] neighbors, MaterialRegistry? materials = null)
    {
        if (grid.State == SectionState.Empty)
            return [];
        using var sample = grid.Brick.Level == 0 ? Voxelith.Benchmarks.SectionWorkStudy.Measure(Voxelith.Benchmarks.SectionWorkStudy.Phase.Mesh) : default;
        var vertices = new List<Vertex>();
        var sink = new VertexQuads(vertices, materials);
        if (grid.Brick.Level == 0)
        {
            SectionMeshWork.AppendDetail(grid, neighbors, sink);
            return vertices.ToArray();
        }
        int scale = grid.Brick.Step;
        if (grid.State == SectionState.Mixed && !grid.HasVariableLayers)
            Mesher.AppendVolume(new Interior(grid), vertices, materials: materials);
        uint lod = (uint)grid.Brick.Level << Vertex.LodShift;
        for (int i = 0; i < vertices.Count; i++)
            vertices[i] = vertices[i] with { Position = vertices[i].Position * scale, Surface = vertices[i].Surface | lod };

        if (grid.HasVariableLayers)
        {
            VolumeBandMesher.Append(grid, neighbors, vertices, sink);
            return vertices.ToArray();
        }
        for (int side = 0; side < neighbors.Length; side++)
        {
            int first = vertices.Count;
            if (neighbors[side].Any(neighbor => neighbor.HasVariableLayers))
            {
                VolumeBandMesher.AppendBoundary(grid, neighbors[side], side, vertices, sink);
                continue;
            }
            AppendSide(grid, neighbors[side], side, sink);
            for (int i = first; i < vertices.Count; i++)
                vertices[i] = vertices[i] with { Surface = vertices[i].Surface | lod };
        }
        return vertices.ToArray();
    }

    private static void AppendSide(VolumeGrid grid, VolumeGrid[] neighbors, int side, VertexQuads sink)
    {
        int size = grid.Brick.Size, step = grid.Brick.Step;
        foreach (var neighbor in neighbors)
            step = Math.Min(step, neighbor.Brick.Step);
        int width = size / step;
        int length = width * width;
        uint[]? rented = null;
        Span<uint> mask = length <= 1024 ? stackalloc uint[length] :
            (rented = System.Buffers.ArrayPool<uint>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            mask.Clear();
            var origin = grid.Brick.Origin;
            int plane = (side & 1) == 0 ? size - 1 : 0;
            for (int v = 0; v < width; v++)
            for (int u = 0; u < width; u++)
            {
                var own = Point(side, plane, u * step, v * step);
                var material = grid.Face(own.X >> grid.Brick.Level, own.Y >> grid.Brick.Level, own.Z >> grid.Brick.Level, side);
                if (material == VoxelMaterial.Air)
                    continue;
                var adjacent = origin + Outside(side, size, u * step, v * step);
                if (!Occupied(neighbors, adjacent))
                    mask[v * width + u] = material;
            }
            Mesher.AppendBoundary(mask, side, width, step, size, sink);
        }
        finally { if (rented != null) System.Buffers.ArrayPool<uint>.Shared.Return(rented); }
    }

    internal static bool Occupied(VolumeGrid[] neighbors, Cell cell)
    {
        foreach (var neighbor in neighbors)
            if (neighbor.Contains(cell))
                return neighbor.IsSolidAt(cell);
        return false;
    }
}
