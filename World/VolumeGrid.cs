namespace Voxelith.World;

internal sealed class VolumeGrid
{
    private readonly SectionData detail;
    private readonly Material[]? faces;
    private readonly Material uniform;
    public VolumeBrick Brick { get; }
    public SectionState State { get; }
    public int PayloadBytes => faces?.Length ?? (detail.State == SectionState.Mixed ? SectionData.Volume : 0);

    public VolumeGrid(VolumeBrick brick, SectionData detail)
    {
        Brick = brick;
        this.detail = detail;
        State = detail.State;
    }

    private VolumeGrid(VolumeBrick brick, Material material, Material[]? faces = null)
    {
        Brick = brick;
        uniform = material;
        this.faces = faces;
        State = faces != null ? SectionState.Mixed : material == VoxelMaterial.Air ? SectionState.Empty : SectionState.Uniform;
    }

    public Material Face(int x, int y, int z, int direction)
    {
        int index = Terrain.Offset(x, y, z);
        if (Brick.Level == 0)
            return detail.Get(index);
        return faces == null ? uniform : faces[index * Mesher.DirectionCount + direction];
    }

    public bool Contains(Cell cell)
    {
        var origin = Brick.Origin;
        int size = Brick.Size;
        return (uint)(cell.X - origin.X) < size && (uint)(cell.Y - origin.Y) < size && (uint)(cell.Z - origin.Z) < size;
    }

    public bool IsSolidAt(Cell cell)
    {
        var origin = Brick.Origin;
        int level = Brick.Level;
        return Face((cell.X - origin.X) >> level, (cell.Y - origin.Y) >> level, (cell.Z - origin.Z) >> level, 0)
            != VoxelMaterial.Air;
    }

    public static VolumeGrid Generate(Terrain terrain, VolumeBrick brick, IReadOnlyDictionary<Cell, Material> edits)
    {
        if (brick.Level == 0)
        {
            var detail = terrain.GenerateSection(brick.First);
            var local = edits.Count == 0 ? null : edits.ToDictionary(edit => SectionCoord.Index(edit.Key), edit => edit.Value);
            return new(brick, Terrain.ApplySectionEdits(detail, local));
        }

        var generator = terrain.SectionGenerator;
        var origin = brick.Origin;
        if (edits.Count == 0 && generator.TryUniformSlab(origin.Y, origin.Y + brick.Size, out var uniform))
            return new(brick, uniform);

        int step = brick.Step, stride = Math.Max(1, step / 4);
        int samples = step / stride, width = Terrain.ChunkSize * samples;
        var source = new Material[width * width * width];
        for (int z = 0; z < width; z++)
        for (int x = 0; x < width; x++)
            generator.SampleVerticalLine(origin.X + x * stride + stride / 2, origin.Z + z * stride + stride / 2,
                origin.Y + stride / 2, stride, source.AsSpan((z * width + x) * width, width));

        bool sparseEdits = brick.Level > VolumeBrick.RootLevel;
        int sampleWeight = stride * stride * stride;
        var editedCells = new HashSet<int>();
        var corrections = new Dictionary<int, EditCorrection>();
        foreach (var (cell, material) in edits)
        {
            int x = cell.X - origin.X, y = cell.Y - origin.Y, z = cell.Z - origin.Z;
            int index = Terrain.Offset(x / step, y / step, z / step);
            bool sampled = x % stride == stride / 2 && y % stride == stride / 2 && z % stride == stride / 2;
            int sampleIndex = ((z / stride * width + x / stride) * width) + y / stride;
            if (sparseEdits)
            {
                var previous = sampled ? source[sampleIndex] : generator.Sample(cell);
                int delta = (material != VoxelMaterial.Air ? 1 : 0) - (previous != VoxelMaterial.Air ? 1 : 0);
                var correction = corrections.GetValueOrDefault(index);
                // A changed anchor still supplies material votes. Undo its weighted occupancy change before adding the single edit.
                Material representative = material == VoxelMaterial.Air ? previous : material;
                if (correction.Material != VoxelMaterial.Air &&
                    (representative == VoxelMaterial.Air || correction.Material < representative))
                    representative = correction.Material;
                corrections[index] = new(correction.Occupancy + delta * (sampled ? 1 - sampleWeight : 1),
                    representative);
            }
            else
                editedCells.Add(index);
            if (sampled)
                source[sampleIndex] = material;
        }

        var materials = new Material[SectionData.Volume * Mesher.DirectionCount];
        Span<int> counts = stackalloc int[512];
        Span<byte> ids = stackalloc byte[512];
        counts.Clear();
        var exposed = new LodMesher.MaterialVotes(counts[..256], ids[..256]);
        var fallback = new LodMesher.MaterialVotes(counts[256..], ids[256..]);
        var exact = stride > 1 && editedCells.Count != 0 ? new Material[step * step * step] : [];
        for (int y = 0; y < Terrain.ChunkSize; y++)
        for (int z = 0; z < Terrain.ChunkSize; z++)
        for (int x = 0; x < Terrain.ChunkSize; x++)
        {
            int index = Terrain.Offset(x, y, z);
            var target = materials.AsSpan(index * Mesher.DirectionCount, Mesher.DirectionCount);
            if (stride > 1 && editedCells.Contains(index))
            {
                var cellOrigin = origin + new Cell(x * step, y * step, z * step);
                for (int dz = 0; dz < step; dz++)
                for (int dx = 0; dx < step; dx++)
                    generator.SampleVerticalLine(cellOrigin.X + dx, cellOrigin.Z + dz, cellOrigin.Y, 1,
                        exact.AsSpan((dz * step + dx) * step, step));
                for (int dz = 0; dz < step; dz++)
                for (int dx = 0; dx < step; dx++)
                for (int dy = 0; dy < step; dy++)
                    if (edits.TryGetValue(cellOrigin + new Cell(dx, dy, dz), out var value))
                        exact[(dz * step + dx) * step + dy] = value;
                Aggregate(new(exact, step, default, step), target, ref exposed, ref fallback);
            }
            else
                Aggregate(new(source, width, new(x * samples, y * samples, z * samples), samples),
                    target, ref exposed, ref fallback, sparseEdits ? sampleWeight : 1, corrections.GetValueOrDefault(index));
        }
        return materials.AsSpan().ContainsAnyExcept(materials[0]) ? new(brick, VoxelMaterial.Air, materials) :
            new(brick, materials[0]);
    }

    private readonly record struct Samples(Material[] Source, int Width, Cell First, int Side)
    {
        public Material At(Cell local)
        {
            var p = local + First;
            return (uint)p.X < Width && (uint)p.Y < Width && (uint)p.Z < Width ?
                Source[(p.Z * Width + p.X) * Width + p.Y] : VoxelMaterial.Air;
        }
    }

    private readonly record struct EditCorrection(int Occupancy, Material Material);

    private static void Aggregate(Samples source, Span<Material> faces, ref LodMesher.MaterialVotes exposed,
        ref LodMesher.MaterialVotes fallback, int sampleWeight = 1, EditCorrection correction = default)
    {
        int size = source.Side, count = 0;
        Material first = source.At(default);
        bool uniform = true;
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        for (int y = 0; y < size; y++)
        {
            var material = source.At(new(x, y, z));
            if (material != VoxelMaterial.Air) count++;
            uniform &= material == first;
        }
        if ((count * sampleWeight + correction.Occupancy) * 4 < size * size * size * sampleWeight)
            return;
        if (uniform)
        {
            faces.Fill(first == VoxelMaterial.Air ? correction.Material : first);
            return;
        }

        for (int side = 0; side < faces.Length; side++)
        {
            var normal = Mesher.FaceNormal(side);
            bool positive = (side & 1) == 0;
            for (int v = 0; v < size; v++)
            for (int u = 0; u < size; u++)
            {
                bool found = false;
                for (int depth = 0; depth < size; depth++)
                {
                    var cell = VolumeSeams.Point(side, positive ? size - 1 - depth : depth, u, v);
                    var material = source.At(cell);
                    if (material == VoxelMaterial.Air)
                        continue;
                    if (!found)
                        fallback.Add(material);
                    found = true;
                    if (source.At(cell + normal) != VoxelMaterial.Air)
                        continue;
                    exposed.Add(material);
                    break;
                }
            }
            var candidate = exposed.Winner();
            if (candidate == VoxelMaterial.Air)
                candidate = fallback.Winner();
            faces[side] = candidate == VoxelMaterial.Air ? correction.Material : candidate;
            exposed.Reset();
            fallback.Reset();
        }
    }
}
