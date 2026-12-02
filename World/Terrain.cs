using System.Numerics;
using System.Runtime.CompilerServices;

namespace Voxelith.World;

internal readonly record struct Cell(int X, int Y, int Z)
{
    public static Cell operator +(Cell a, Cell b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public Vector3 Position => new(X, Y, Z);
}

internal readonly record struct ChunkCoord(int X, int Z)
{
    public static ChunkCoord FromCell(Cell cell) => new(cell.X >> Terrain.ChunkShift, cell.Z >> Terrain.ChunkShift);
    public Cell Origin => new(X << Terrain.ChunkShift, 0, Z << Terrain.ChunkShift);
    public ChunkCoord Offset(int x, int z) => new(X + x, Z + z);
}

internal sealed class Terrain
{
    public const int ChunkShift = 4;
    public const int ChunkSize = 1 << ChunkShift;
    public const int MaxHeight = 64;
    public WorldBounds Bounds { get; }
    public VolumeWorldBoundary VolumeBoundary { get; }
    public int WorldHeight => Bounds.MaxYExclusive - Bounds.MinY;
    private readonly Dictionary<SectionCoord, SectionData> sections = [];
    private readonly HashSet<ChunkCoord> columns = [];
    private readonly Dictionary<ChunkCoord, Dictionary<int, Dictionary<int, MaterialHandle>>> edits = [];
    private readonly ISectionGenerator generator;
    private readonly bool retainUnloadedEdits;
    private readonly MaterialRegistry? sessionMaterials;
    private readonly bool legacySave;

    public Terrain(ITerrainGenerator generator, bool retainUnloadedEdits = false, ChunkEdits[]? savedEdits = null)
        : this(new LegacySectionGenerator(generator), retainUnloadedEdits)
    {
        if (savedEdits != null)
            RestoreEdits(savedEdits);
    }

    public Terrain(ISectionGenerator generator, bool retainUnloadedEdits = false, MaterialRegistry? sessionMaterials = null, bool legacySave = false)
    {
        Bounds = generator.Bounds;
        if (generator is LegacySectionGenerator && Bounds.MaxYExclusive is < 1 or > MaxHeight)
            throw new ArgumentOutOfRangeException(nameof(generator), "World height must be between 1 and 64.");
        if (Bounds.MinY >= Bounds.MaxYExclusive || (long)Bounds.MaxYExclusive - Bounds.MinY > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(generator), "Invalid vertical world bounds.");
        this.generator = generator;
        VolumeBoundary = new(Bounds);
        this.retainUnloadedEdits = retainUnloadedEdits;
        this.sessionMaterials = sessionMaterials;
        this.legacySave = legacySave;
    }

    public long EditRevision { get; private set; }
    public long OccupancyRevision { get; private set; }
    internal Dictionary<int, uint>? SnapshotSectionEdits(SectionCoord coord) =>
        CopyEditsInSection(coord) is { } changes ? new(changes) : null;
    public bool RequiresSectionStreaming => generator is not LegacySectionGenerator;
    internal MaterialRegistry? Materials => sessionMaterials;
    internal ISectionGenerator SectionGenerator => generator;
    public int LoadedCount => columns.Count;
    public int ResidentSections => sections.Count;
    public bool IsLoaded(ChunkCoord coord) => columns.Contains(coord);

    public SectionStorageMetrics MeasureSectionStorage()
    {
        int empty = 0, uniform = 0, mixed = 0;
        long payload = 0, arrays = 0, padding = 0;
        foreach (var section in sections.Values)
        {
            switch (section.State)
            {
                case SectionState.Empty: empty++; break;
                case SectionState.Uniform: uniform++; break;
                case SectionState.Mixed:
                    mixed++;
                    payload += section.PayloadBytes;
                    arrays += section.ArrayCount;
                    padding += section.ArrayPadding;
                    break;
            }
        }

        // Resident key/value payload only. Excludes dictionary structural overhead,
        // backing-array headers, unused capacity, and worker snapshots.
        long entries = (long)sections.Count * (Unsafe.SizeOf<SectionCoord>() + Unsafe.SizeOf<SectionData>()) +
            (long)columns.Count * Unsafe.SizeOf<ChunkCoord>();
        if (Voxelith.Benchmarks.SectionWorkStudy.Enabled)
            Voxelith.Benchmarks.SectionWorkStudy.Resident(sections.EnsureCapacity(0), columns.EnsureCapacity(0), payload, arrays, padding);
        return new(empty, uniform, mixed, payload, entries);
    }

    public bool Unload(ChunkCoord coord)
    {
        if (!columns.Remove(coord))
            return false;
        for (int y = Bounds.FirstSectionY; y <= Bounds.LastSectionY; y++)
            sections.Remove(new(coord.X, y, coord.Z));
        return true;
    }

    public bool UnloadSection(SectionCoord coord)
    {
        if (columns.Contains(coord.Column))
            throw new InvalidOperationException("Unload the full column while it has a column streaming lease.");
        return sections.Remove(coord);
    }

    public SectionData[] GenerateChunk(ChunkCoord coord)
    {
        if (generator is LegacySectionGenerator legacy)
            return legacy.Generate(coord);
        var result = new SectionData[Bounds.SectionCount];
        for (int i = 0; i < result.Length; i++)
            result[i] = GenerateSection(new(coord.X, Bounds.FirstSectionY + i, coord.Z));
        return result;
    }

    public SectionData GenerateSection(SectionCoord coord)
    {
        using var sample = Voxelith.Benchmarks.SectionWorkStudy.Measure(Voxelith.Benchmarks.SectionWorkStudy.Phase.Generate);
        var generated = IntersectsWorld(coord) ? generator.GenerateSection(coord) : SectionData.Empty;
        if (sessionMaterials != null) generated.ValidateInteractive(sessionMaterials);
        return generated;
    }

    public void Load(ChunkCoord coord, SectionData[] generated)
    {
        if (generated.Length != Bounds.SectionCount)
            throw new ArgumentException("Expected one entry per vertical section.", nameof(generated));
        for (int i = 0; i < generated.Length; i++)
            LoadSection(new(coord.X, Bounds.FirstSectionY + i, coord.Z), generated[i]);
        columns.Add(coord);
    }

    public void LoadSection(SectionCoord coord, SectionData generated)
    {
        if (!IntersectsWorld(coord) || generated.State == SectionState.Unknown)
            throw new ArgumentException("Expected generated data for a section inside the world.", nameof(generated));
        if (sessionMaterials != null) generated.ValidateInteractive(sessionMaterials);
        sections.Add(coord, ApplySectionEdits(generated, CopyEditsInSection(coord)));
    }

    private IReadOnlyDictionary<int, MaterialHandle>? CopyEditsInSection(SectionCoord coord) =>
        edits.TryGetValue(coord.Column, out var vertical) && vertical.TryGetValue(coord.Y, out var changes) ? changes : null;

    internal static SectionData ApplySectionEdits(SectionData generated, IReadOnlyDictionary<int, MaterialHandle>? changes)
    {
        if (changes is { Count: 1 })
            foreach (var (index, handle) in changes) return generated.WithEdit(index, handle);
        if (changes is { Count: > 1 })
        {
            var copy = new uint[SectionData.Volume];
            for (int i = 0; i < copy.Length; i++)
                copy[i] = generated.Get(i);
            foreach (var (index, material) in changes)
                copy[index] = material;
            generated = SectionData.Pack(copy);
        }
        return generated;
    }

    internal Dictionary<Cell, MaterialHandle> SnapshotVolumeEdits(VolumeBrick brick)
    {
        var result = new Dictionary<Cell, MaterialHandle>();
        var first = brick.First;
        int span = brick.Span;
        if (edits.Count < span * span)
        {
            foreach (var (column, vertical) in edits)
                if ((uint)(column.X - first.X) < span && (uint)(column.Z - first.Z) < span)
                    CopyColumn(column, vertical);
            return result;
        }
        for (int z = 0; z < span; z++)
        for (int x = 0; x < span; x++)
        {
            var column = new ChunkCoord(first.X + x, first.Z + z);
            if (edits.TryGetValue(column, out var vertical))
                CopyColumn(column, vertical);
        }
        return result;

        void CopyColumn(ChunkCoord column, Dictionary<int, Dictionary<int, MaterialHandle>> vertical)
        {
            foreach (var (y, changes) in vertical)
            {
                if ((uint)(y - first.Y) >= span)
                    continue;
                var origin = new SectionCoord(column.X, y, column.Z).Origin;
                foreach (var (index, material) in changes)
                    result.Add(origin + new Cell(index & 15, index >> 8, (index >> 4) & 15), material);
            }
        }
    }

    public bool IntersectsWorld(SectionCoord coord) =>
        coord.Y >= Bounds.FirstSectionY && coord.Y <= Bounds.LastSectionY;

    public SectionData GetSection(SectionCoord coord) =>
        IntersectsWorld(coord) ? sections.GetValueOrDefault(coord) : SectionData.Empty;

    public bool IsResident(SectionCoord coord) => sections.ContainsKey(coord);

    public SectionNeighborhood SnapshotSection(SectionCoord coord) => new(GetSection(coord),
        GetSection(coord.Offset(new(-1, 0, 0))), GetSection(coord.Offset(new(1, 0, 0))),
        GetSection(coord.Offset(new(0, -1, 0))), GetSection(coord.Offset(new(0, 1, 0))),
        GetSection(coord.Offset(new(0, 0, -1))), GetSection(coord.Offset(new(0, 0, 1)))) { Materials = sessionMaterials };

    public SectionNeighborhood[] Snapshot(ChunkCoord coord)
    {
        var snapshot = new SectionNeighborhood[Bounds.SectionCount];
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = SnapshotSection(new(coord.X, Bounds.FirstSectionY + i, coord.Z));
        return snapshot;
    }

    public Vertex[] BuildMesh(ChunkCoord coord) => DetailColumnMesh.Build(Snapshot(coord), Bounds.FirstSectionY);

    public bool TryGetHandle(Cell cell, out MaterialHandle material)
    {
        material = VoxelMaterial.Air;
        if (!Bounds.Contains(cell.Y))
            return true;
        if (!sections.TryGetValue(SectionCoord.FromCell(cell), out var data))
            return false;
        material = data.Get(SectionCoord.Index(cell));
        return true;
    }

    public bool TryGet(Cell cell, out MaterialHandle material) => TryGetHandle(cell, out material);
    public MaterialHandle Get(Cell cell) => TryGetHandle(cell, out var material) ? material : VoxelMaterial.Air;

    public int SetSection(Cell cell, MaterialHandle handle, Span<SectionCoord> affected)
    {
        sessionMaterials?.InteractiveMaterial(handle);
        if (legacySave && (!MaterialRegistry.IsHistorical(handle) || sessionMaterials![handle].IsMissing))
            throw new InvalidDataException("This material requires a v3 world. Use --convert-save to create a separate v3 copy.");
        var coord = SectionCoord.FromCell(cell);
        if (!Bounds.Contains(cell.Y) || !sections.TryGetValue(coord, out var data))
            return 0;
        int index = SectionCoord.Index(cell);
        uint previousMaterial = data.Get(index);
        if (previousMaterial == handle)
            return 0;
        var trace = Voxelith.Benchmarks.EditChain.Current;
        trace?.Mark("mutation-start");
        if ((previousMaterial == 0) != (handle == 0)) OccupancyRevision++;
        if (retainUnloadedEdits)
        {
            RememberEdit(coord, cell, index, handle);
            EditRevision++;
        }
        trace?.Mark("palette-start");
        sections[coord] = data.WithEdit(index, handle, trace);
        trace?.Mark("mutation-end");

        affected[0] = coord;
        int count = 1;
        for (int direction = 0; direction < Mesher.DirectionCount; direction++)
        {
            var adjacent = SectionCoord.FromCell(cell + Mesher.FaceNormal(direction));
            if (adjacent != coord && sections.ContainsKey(adjacent))
                affected[count++] = adjacent;
        }
        return count;
    }

    // The detail streamer publishes a column as a unit, so vertical neighbors share a revision.
    public int Set(Cell cell, MaterialHandle material, Span<ChunkCoord> affected)
    {
        Span<SectionCoord> changed = stackalloc SectionCoord[4];
        int count = SetSection(cell, material, changed);
        int columnsChanged = 0;
        foreach (var section in changed[..count])
            if (columnsChanged == 0 || section.Column != affected[0])
                affected[columnsChanged++] = section.Column;
        return columnsChanged;
    }

    public ChunkEdits[] CopyEdits()
    {
        RequireLegacyGenerator();
        return edits.Select(chunk => CopyChunkEdits(chunk.Key, chunk.Value)).ToArray();
    }

    public ChunkEdits[] CopyLodEdits(LodTile tile)
    {
        RequireLegacyGenerator();
        var snapshot = new List<ChunkEdits>();
        const int halo = 1;
        int span = tile.ChunkSpan + 2 * halo;
        if (span * span <= edits.Count)
        {
            var origin = tile.OriginChunk;
            for (int z = -halo; z < tile.ChunkSpan + halo; z++)
            for (int x = -halo; x < tile.ChunkSpan + halo; x++)
            {
                var coord = origin.Offset(x, z);
                if (edits.TryGetValue(coord, out var changes))
                    snapshot.Add(CopyChunkEdits(coord, changes));
            }
        }
        else
        {
            foreach (var (coord, changes) in edits)
                if (tile.DistanceInChunks(coord) <= halo)
                    snapshot.Add(CopyChunkEdits(coord, changes));
        }
        return snapshot.ToArray();
    }

    private static ChunkEdits CopyChunkEdits(ChunkCoord coord, Dictionary<int, Dictionary<int, MaterialHandle>> changes) =>
        new(coord.X, coord.Z, changes.SelectMany(layer => layer.Value.Select(voxel =>
            VoxelEdit.FromSectionAddress(layer.Key, voxel.Key, voxel.Value))).ToArray());

    public SectionEdits[] CopySectionEdits() => edits.OrderBy(column => column.Key.X).ThenBy(column => column.Key.Z)
        .SelectMany(column => column.Value.OrderBy(layer => layer.Key)
            .Select(layer => new SectionEdits(column.Key.X, layer.Key, column.Key.Z, layer.Value.OrderBy(voxel => voxel.Key)
                .Select(voxel => new SectionVoxelEdit(voxel.Key, checked((Material)voxel.Value))).ToArray()))).ToArray();

    public MaterialEdit[] CopyMaterialEdits() => edits.SelectMany(column => column.Value.SelectMany(layer =>
        layer.Value.Select(v => new MaterialEdit(new(column.Key.X, layer.Key, column.Key.Z), v.Key, v.Value)))).ToArray();

    internal void RestoreMaterialEdits(MaterialEdit[] restored)
    {
        if (sessionMaterials != null)
            foreach (var edit in restored) sessionMaterials.InteractiveMaterial(edit.Handle);
        foreach (var edit in restored) EditMap(edit.Section)[edit.Index] = edit.Handle;
    }

    public void RestoreEdits(ChunkEdits[] chunks)
    {
        foreach (var chunk in chunks)
        foreach (var voxel in chunk.Voxels)
        {
            var (y, index) = voxel.SectionAddress;
            EditMap(new(chunk.X, y, chunk.Z)).Add(index, voxel.Material);
        }
    }

    public void RestoreEdits(SectionEdits[] savedSections)
    {
        foreach (var section in savedSections)
        {
            var map = EditMap(section.Coord);
            foreach (var voxel in section.Voxels)
                map.Add(voxel.Index, voxel.Material);
        }
    }

    private Dictionary<int, MaterialHandle> EditMap(SectionCoord coord)
    {
        if (!edits.TryGetValue(coord.Column, out var vertical))
            edits.Add(coord.Column, vertical = []);
        if (!vertical.TryGetValue(coord.Y, out var changes))
            vertical.Add(coord.Y, changes = []);
        return changes;
    }

    private void RememberEdit(SectionCoord coord, Cell cell, int index, MaterialHandle material)
    {
        if (generator.SampleHandle(cell) == material)
        {
            if (edits.TryGetValue(coord.Column, out var vertical) && vertical.TryGetValue(coord.Y, out var changes) &&
                changes.Remove(index) && changes.Count == 0)
            {
                vertical.Remove(coord.Y);
                if (vertical.Count == 0)
                    edits.Remove(coord.Column);
            }
            return;
        }
        EditMap(coord)[index] = material;
    }

    private LegacySectionGenerator RequireLegacyGenerator() => generator as LegacySectionGenerator
        ?? throw new InvalidOperationException("This operation requires a legacy column generator.");

    internal GeneratedColumn SampleColumn(int x, int z) => RequireLegacyGenerator().SampleColumn(x, z);
    internal int GeneratedHeight(int x, int z) => 63 - BitOperations.LeadingZeroCount(SampleColumn(x, z).Solid);

    public (Cell Hit, Cell? Previous)? Cast(Vector3 origin, Vector3 direction, float reach, bool stopAtUnknown = false)
    {
        var cell = new Cell((int)MathF.Floor(origin.X), (int)MathF.Floor(origin.Y), (int)MathF.Floor(origin.Z));
        int x = Math.Sign(direction.X), y = Math.Sign(direction.Y), z = Math.Sign(direction.Z);
        var step = new Vector3(Interval(direction.X), Interval(direction.Y), Interval(direction.Z));
        var next = new Vector3(
            Boundary(origin.X, cell.X, x, step.X),
            Boundary(origin.Y, cell.Y, y, step.Y),
            Boundary(origin.Z, cell.Z, z, step.Z));

        Cell? previous = null;
        float distance = 0;
        while (distance <= reach)
        {
            if (!TryGetHandle(cell, out var material) && stopAtUnknown)
                return null;
            if (material != VoxelMaterial.Air)
                return (cell, previous);
            previous = cell;
            if (next.X <= next.Y && next.X <= next.Z)
            {
                distance = next.X;
                next.X += step.X;
                cell = cell with { X = cell.X + x };
            }
            else if (next.Y <= next.Z)
            {
                distance = next.Y;
                next.Y += step.Y;
                cell = cell with { Y = cell.Y + y };
            }
            else
            {
                distance = next.Z;
                next.Z += step.Z;
                cell = cell with { Z = cell.Z + z };
            }
        }
        return null;
    }

    private static float Interval(float direction) =>
        direction == 0 ? float.PositiveInfinity : MathF.Abs(1 / direction);

    private static float Boundary(float origin, int cell, int step, float interval) =>
        step > 0 ? (cell + 1 - origin) * interval :
        step < 0 ? (origin - cell) * interval : float.PositiveInfinity;

    internal static int Offset(int x, int y, int z) =>
        (y * ChunkSize + (z & (ChunkSize - 1))) * ChunkSize + (x & (ChunkSize - 1));

}
