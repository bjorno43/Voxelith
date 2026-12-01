using System.Numerics;

namespace Voxelith.World;

internal static class VolumeBandMesher
{
    public static void Append(VolumeGrid grid, VolumeGrid[][] neighbors, List<Vertex> vertices, VertexQuads sink)
    {
        int size = grid.Brick.Size;
        for (int y = grid.BottomY; y < grid.TopY;)
        {
            int step = grid.StepAt(y);
            for (int side = 0; side < Mesher.DirectionCount; side++)
            {
                bool positive = (side & 1) == 0;
                bool vertical = (side >> 1) == 1;
                if (vertical)
                {
                    int face = positive ? y + step : y;
                    bool within = positive ? face < grid.TopY : face > grid.BottomY;
                    AppendPlane(grid, within ? null : neighbors[side], side, face, y, step, vertices, sink);
                    continue;
                }

                int edge = positive ? size : 0;
                AppendPlane(grid, neighbors[side], side, edge, y, step, vertices, sink);
                for (int plane = step; plane < size; plane += step)
                    AppendPlane(grid, null, side, plane, y, step, vertices, sink);
            }
            y += step;
        }
    }

    public static void AppendBoundary(VolumeGrid grid, VolumeGrid[] neighbors, int side, List<Vertex> vertices, VertexQuads sink)
    {
        bool positive = (side & 1) == 0;
        if ((side >> 1) == 1)
        {
            int face = positive ? grid.TopY : grid.BottomY;
            AppendPlane(grid, neighbors, side, face, positive ? face - grid.Brick.Step : face, grid.Brick.Step, vertices, sink);
            return;
        }
        for (int y = grid.BottomY; y < grid.TopY; y += grid.Brick.Step)
            AppendPlane(grid, neighbors, side, positive ? grid.Brick.Size : 0, y, grid.Brick.Step, vertices, sink);
    }

    // A null neighbor list is an interior interface of the same brick.
    private static void AppendPlane(VolumeGrid grid, VolumeGrid[]? neighbors, int side, int plane,
        int y, int ownStep, List<Vertex> vertices, VertexQuads sink)
    {
        int axis = side >> 1;
        bool vertical = axis == 1, positive = (side & 1) == 0;
        int neighborY = vertical ? plane - (positive ? 0 : 1) : y;
        int step = ownStep;
        if (neighbors == null)
            step = Math.Min(step, grid.StepAt(neighborY));
        else
            foreach (var other in neighbors)
                if (vertical)
                {
                    if (neighborY >= other.BottomY && neighborY < other.TopY)
                        step = Math.Min(step, other.StepAt(neighborY));
                }
                else if (other.BottomY < y + ownStep && other.TopY > y)
                    step = Math.Min(step, other.StepAt(Math.Max(y, other.BottomY)));

        var origin = grid.Brick.Origin;
        int size = grid.Brick.Size;
        int width = (axis == 0 ? ownStep : size) / step;
        int rows = (axis == 2 ? ownStep : size) / step;
        int localPlane = vertical ? plane - origin.Y : plane;
        int normal = localPlane - (positive ? 1 : 0);
        int uOffset = axis == 0 ? y - origin.Y : 0;
        int vOffset = axis == 2 ? y - origin.Y : 0;
        var direction = Mesher.FaceNormal(side);
        int length = width * rows;
        uint[]? rented = null;
        Span<uint> mask = length <= 1024 ? stackalloc uint[length] :
            (rented = System.Buffers.ArrayPool<uint>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            mask.Clear();
            for (int v = 0; v < rows; v++)
            for (int u = 0; u < width; u++)
            {
                var cell = origin + VolumeSeams.Point(side, normal, uOffset + u * step, vOffset + v * step);
                var material = grid.MaterialAt(cell, side);
                if (material == VoxelMaterial.Air)
                    continue;
                var other = cell + direction;
                if (!(neighbors == null ? grid.IsSolidAt(other) : Occupied(neighbors, other)))
                    mask[v * width + u] = material;
            }

            var offset = new Vector3(0, vertical ? 0 : y - origin.Y, 0);
            int first = vertices.Count;
            Mesher.AppendFace(mask, side, width, rows, step, localPlane, offset, sink);
            uint lod = (uint)BitOperations.TrailingZeroCount((uint)ownStep) << Vertex.LodShift;
            for (int i = first; i < vertices.Count; i++)
                vertices[i] = vertices[i] with { Surface = vertices[i].Surface | lod };
        }
        finally { if (rented != null) System.Buffers.ArrayPool<uint>.Shared.Return(rented); }
    }

    private static bool Occupied(VolumeGrid[] neighbors, Cell cell)
    {
        foreach (var neighbor in neighbors)
            if (neighbor.Contains(cell))
                return neighbor.IsSolidAt(cell);
        return false;
    }
}
