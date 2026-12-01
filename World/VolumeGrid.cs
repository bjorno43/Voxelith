using System.Numerics;

namespace Voxelith.World;

internal sealed class VolumeGrid
{
    private readonly SectionData detail;
    private readonly CoarseFaces faces;
    private readonly Layer[]? layers;
    public VolumeBrick Brick { get; }
    public SectionState State { get; }
    public int PayloadBytes { get; }
    internal SectionData Detail => detail;
    public bool HasVariableLayers => layers != null;
    public int BottomY => layers == null ? Brick.Origin.Y : layers[0].Band.Y;
    public int TopY => layers == null ? Brick.Origin.Y + Brick.Size : layers[^1].Band.End;
    private sealed record Layer(VolumeBand Band, CoarseFaces Faces);

    public VolumeGrid(VolumeBrick brick, SectionData detail)
    {
        Brick = brick;
        this.detail = detail;
        State = detail.State;
        PayloadBytes = detail.PayloadBytes;
    }

    private VolumeGrid(VolumeBrick brick, CoarseFaces faces)
    {
        Brick = brick;
        this.faces = faces;
        State = !faces.IsUniform ? SectionState.Mixed : faces.Uniform == 0 ? SectionState.Empty : SectionState.Uniform;
        PayloadBytes = faces.PayloadBytes;
    }

    private VolumeGrid(VolumeBrick brick, Layer[] layers)
    {
        Brick = brick;
        this.layers = layers;
        State = layers.All(layer => layer.Faces.IsUniform && layer.Faces.Uniform == VoxelMaterial.Air)
            ? SectionState.Empty : SectionState.Mixed;
        PayloadBytes = layers.Sum(layer => layer.Faces.PayloadBytes);
    }

    public uint Face(int x, int y, int z, int direction)
    {
        int index = Terrain.Offset(x, y, z);
        if (Brick.Level == 0)
            return detail.Get(index);
        return faces.Get(index * Mesher.DirectionCount + direction);
    }

    public bool Contains(Cell cell)
    {
        var origin = Brick.Origin;
        int size = Brick.Size;
        return (uint)(cell.X - origin.X) < size && (uint)(cell.Y - origin.Y) < size && (uint)(cell.Z - origin.Z) < size;
    }

    public int StepAt(int worldY) => layers == null ? Brick.Step : FindLayer(worldY)?.Band.Step ?? Brick.Step;

    private Layer? FindLayer(int y)
    {
        if (layers == null)
            return null;
        foreach (var layer in layers)
            if (y >= layer.Band.Y && y < layer.Band.End)
                return layer;
        return null;
    }

    public uint MaterialAt(Cell cell, int direction)
    {
        var origin = Brick.Origin;
        if (layers != null)
        {
            var layer = FindLayer(cell.Y);
            if (layer == null)
                return VoxelMaterial.Air;
            int step = layer.Band.Step;
            int index = ((cell.Z - origin.Z) / step * (Brick.Size / step) + (cell.X - origin.X) / step)
                * Mesher.DirectionCount + direction;
            return layer.Faces.Get(index);
        }
        int level = Brick.Level;
        return Face((cell.X - origin.X) >> level, (cell.Y - origin.Y) >> level, (cell.Z - origin.Z) >> level, direction);
    }

    public bool IsSolidAt(Cell cell) => MaterialAt(cell, 0) != VoxelMaterial.Air;

    public static VolumeGrid Generate(Terrain terrain, VolumeBrick brick, IReadOnlyDictionary<Cell, uint> edits)
    {
        if (brick.Level == 0)
        {
            var detail = terrain.GenerateSection(brick.First);
            var local = edits.Count == 0 ? null : edits.ToDictionary(edit => SectionCoord.Index(edit.Key), edit => (uint)edit.Value);
            return new(brick, Terrain.ApplySectionEdits(detail, local));
        }

        using var sample = Voxelith.Benchmarks.SectionWorkStudy.Measure(Voxelith.Benchmarks.SectionWorkStudy.Phase.LodGenerate);
        var generator = terrain.SectionGenerator;
        var origin = brick.Origin;
        var layout = terrain.VolumeBoundary.Layout(brick);
        if (layout != null)
        {
            if (layout.Length == 0)
                return new(brick, new CoarseFaces(0, null));
            var layers = new Layer[layout.Length];
            for (int i = 0; i < layout.Length; i++)
            {
                var band = layout[i];
                var material = GenerateMaterials(generator, new(origin.X, band.Y, origin.Z),
                    band.Step, brick.Size / band.Step, 1, edits);
                layers[i] = new(band, material);
            }
            return new(brick, layers);
        }
        if (edits.Count == 0 && generator.TryUniformSlabHandle(origin.Y, origin.Y + brick.Size, out var uniform))
            return new(brick, new CoarseFaces(uniform, null));

        var faces = GenerateMaterials(generator, origin, brick.Step, Terrain.ChunkSize, Terrain.ChunkSize, edits);
        return new(brick, faces);
    }

    private static CoarseFaces GenerateMaterials(ISectionGenerator generator, Cell origin, int step, int side, int layers,
        IReadOnlyDictionary<Cell, uint> edits)
    {
        int stride = Math.Max(1, step / 4);
        int samples = step / stride, width = side * samples;
        int height = layers * samples;
        bool wide = generator is not IByteSectionGenerator || edits.Values.Any(handle => handle > byte.MaxValue);
        int length = checked(width * width * height);
        var legacy = stride > 1 ? generator as LegacySectionGenerator : null;
        using var scratchUsage = Voxelith.Benchmarks.LodScratchStudy.Track(length, wide, legacy != null);
        var source = new SampleBuffer(length, wide);
        var top = legacy == null ? null : new Material[width * width * height];
        var bottom = legacy == null ? null : new Material[width * width * height];
        for (int z = 0; z < width; z++)
        for (int x = 0; x < width; x++)
        {
            int worldX = origin.X + x * stride + stride / 2, worldZ = origin.Z + z * stride + stride / 2;
            int line = (z * width + x) * height;
            if (legacy == null)
            {
                source.Sample(generator, worldX, worldZ, origin.Y + stride / 2, stride, line, height);
                continue;
            }
            var column = legacy.SampleColumn(worldX, worldZ);
            ulong solid = column.Solid & GeneratedColumn.Below(legacy.Bounds.MaxYExclusive);
            ulong up = solid & ~(solid >> 1), down = solid & ~(solid << 1);
            // Sparse anchors vote for occupancy. The generator's bitmask also gives them
            // the actual exposed material between anchors without any extra column samples.
            for (int y = 0; y < height; y++)
            {
                int worldY = origin.Y + y * stride + stride / 2;
                if (!legacy.Bounds.Contains(worldY) || (solid & (1UL << worldY)) == 0)
                    continue;
                source[line + y] = column.At(worldY);
                int cubeY = origin.Y + y / samples * step;
                ulong above = up & GeneratedColumn.Below(Math.Min(cubeY + step, worldY + stride)) & ~GeneratedColumn.Below(worldY);
                ulong below = down & GeneratedColumn.Below(worldY + 1) & ~GeneratedColumn.Below(Math.Max(cubeY, worldY - stride + 1));
                if (above != 0) top![line + y] = column.At(BitOperations.TrailingZeroCount(above));
                if (below != 0) bottom![line + y] = column.At(BitOperations.Log2(below));
            }
        }

        bool sparseEdits = step > (1 << VolumeBrick.RootLevel);
        int sampleWeight = stride * stride * stride;
        var editedCells = new HashSet<int>();
        var corrections = new Dictionary<int, EditCorrection>();
        foreach (var (cell, material) in edits)
        {
            int x = cell.X - origin.X, y = cell.Y - origin.Y, z = cell.Z - origin.Z;
            if ((uint)y >= layers * step)
                continue;
            int index = (y / step * side + z / step) * side + x / step;
            bool sampled = x % stride == stride / 2 && y % stride == stride / 2 && z % stride == stride / 2;
            int sampleIndex = ((z / stride * width + x / stride) * height) + y / stride;
            if (sparseEdits)
            {
                var previous = sampled ? source[sampleIndex] : generator.SampleHandle(cell);
                int delta = (material != VoxelMaterial.Air ? 1 : 0) - (previous != VoxelMaterial.Air ? 1 : 0);
                var correction = corrections.GetValueOrDefault(index);
                // A changed anchor still supplies material votes. Undo its weighted occupancy change before adding the single edit.
                uint representative = material == VoxelMaterial.Air ? previous : material;
                if (correction.Material != VoxelMaterial.Air &&
                    (representative == VoxelMaterial.Air || correction.Material < representative))
                    representative = correction.Material;
                corrections[index] = new(correction.Occupancy + delta * (sampled ? 1 - sampleWeight : 1),
                    representative);
            }
            else
                editedCells.Add(index);
            if (sampled)
            {
                source[sampleIndex] = material;
                if (top != null) top[sampleIndex] = bottom![sampleIndex] = VoxelMaterial.Air;
            }
        }

        Span<uint> page = stackalloc uint[SectionData.Volume];
        var materials = new CoarseFaces.Builder(checked(side * side * layers * Mesher.DirectionCount), page);
        Span<uint> keys = stackalloc uint[64], target = stackalloc uint[Mesher.DirectionCount];
        Span<int> counts = stackalloc int[64];
        var exposed = new MaterialVotes(keys[..32], counts[..32]);
        var fallback = new MaterialVotes(keys[32..], counts[32..]);
        var exact = stride > 1 && editedCells.Count != 0 ? new SampleBuffer(step * step * step, wide) : default;
        for (int y = 0; y < layers; y++)
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int index = (y * side + z) * side + x;
            target.Clear();
            if (stride > 1 && editedCells.Contains(index))
            {
                var cellOrigin = origin + new Cell(x * step, y * step, z * step);
                for (int dz = 0; dz < step; dz++)
                for (int dx = 0; dx < step; dx++)
                    exact.Sample(generator, cellOrigin.X + dx, cellOrigin.Z + dz, cellOrigin.Y, 1, (dz * step + dx) * step, step);
                for (int dz = 0; dz < step; dz++)
                for (int dx = 0; dx < step; dx++)
                for (int dy = 0; dy < step; dy++)
                    if (edits.TryGetValue(cellOrigin + new Cell(dx, dy, dz), out var value))
                        exact[(dz * step + dx) * step + dy] = value;
                Aggregate(new(exact, step, step, default, step), target, ref exposed, ref fallback);
            }
            else
                Aggregate(new(source, width, height, new(x * samples, y * samples, z * samples), samples, top, bottom),
                    target, ref exposed, ref fallback, sparseEdits ? sampleWeight : 1, corrections.GetValueOrDefault(index));
            materials.Add(target);
        }
        return materials.Finish();
    }

    private readonly struct SampleBuffer(int length, bool wide)
    {
        private readonly byte[]? small = wide ? null : new byte[length];
        private readonly uint[]? large = wide ? new uint[length] : null;
        public uint this[int index]
        {
            get => large == null ? small![index] : large[index];
            set { if (large == null) small![index] = checked((byte)value); else large[index] = value; }
        }
        public void Sample(ISectionGenerator generator, int x, int z, int y, int stride, int offset, int count)
        {
            if (large == null)
                generator.SampleVerticalLine(x, z, y, stride, small.AsSpan(offset, count));
            else if (generator is IByteSectionGenerator)
            {
                Span<byte> narrow = stackalloc byte[count];
                generator.SampleVerticalLine(x, z, y, stride, narrow);
                for (int i = 0; i < count; i++) large[offset + i] = narrow[i];
            }
            else
                for (int i = 0; i < count; i++)
                {
                    int height = y + i * stride;
                    large[offset + i] = generator.Bounds.Contains(height) ? generator.SampleHandle(new(x, height, z)) : 0;
                }
        }
    }

    private readonly record struct Samples(SampleBuffer Source, int Width, int Height, Cell First, int Side,
        Material[]? Top = null, Material[]? Bottom = null)
    {
        public uint At(Cell local)
        {
            var p = local + First;
            return (uint)p.X < Width && (uint)p.Y < Height && (uint)p.Z < Width ?
                Source[(p.Z * Width + p.X) * Height + p.Y] : VoxelMaterial.Air;
        }

        public uint ExposedAt(Cell local, int side, uint fallback)
        {
            var votes = side == 2 ? Top : side == 3 ? Bottom : null;
            if (votes == null) return fallback;
            var p = local + First;
            var vote = votes[(p.Z * Width + p.X) * Height + p.Y];
            return vote == VoxelMaterial.Air ? fallback : vote;
        }
    }

    private readonly record struct EditCorrection(int Occupancy, uint Material);

    private static void Aggregate(Samples source, Span<uint> faces, ref MaterialVotes exposed,
        ref MaterialVotes fallback, int sampleWeight = 1, EditCorrection correction = default)
    {
        int size = source.Side, count = 0;
        uint first = source.At(default);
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
        if (uniform && (source.Top == null || first == VoxelMaterial.Air))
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
                    exposed.Add(source.ExposedAt(cell, side, material));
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
