using Voxelith.Demo;
using Voxelith.World;

namespace Voxelith.Benchmarks;

internal sealed class AoScene : IAoReferenceScene
{
    internal static readonly Cell EditCell = new(-16, 16, 0);
    private sealed class Gallery : ISectionGenerator
    {
        public WorldBounds Bounds => new(0, 32);
        public byte Sample(Cell p)
        {
            var (x, y, z) = p;
            if (y < 3) return DemoMaterials.Stone;
            if (y == 3) return DemoMaterials.Grass;
            // A corner, a stair flight and a long slab crossing the 0:1 interface at X=0.
            if (x is >= -12 and < 12 && z is >= -12 and < -10 && y < 14 ||
                x is >= -12 and < -10 && z is >= -12 and < 8 && y < 14) return DemoMaterials.Slate;
            if (x is >= -8 and < 12 && z is >= -10 and < 4 && y < 4 + (4 - z) / 2)
                return DemoMaterials.Stone;
            if (x is >= -4 and < 12 && z is >= -10 and < -2 && y is >= 14 and < 16)
                return DemoMaterials.Snow;
            // Open cave mouth facing +Z with a solid roof, sidewalls and a back wall.
            if (x is >= 14 and < 28 && z is >= -22 and < -2 &&
                (y is >= 12 and < 16 || y < 12 && (x < 16 || x >= 26 || z < -20)))
                return DemoMaterials.Stone;
            if (x is >= -4 and < -2 && z is >= 10 and < 12 && y < 13) return DemoMaterials.Bark;
            if (Math.Abs(x + 3) + Math.Abs(z - 11) + 2 * Math.Abs(y - 13) < 8) return DemoMaterials.Leaves;
            // Top at Y=16; the edit touches the corner of eight detail sections.
            if (x is >= -22 and < -12 && z is >= -6 and < 4 && y < 16) return DemoMaterials.Soil;
            return 0;
        }
    }

    private readonly VolumeGrid?[] sections;
    private readonly Dictionary<VolumeBrick, VolumeBrick[][]> neighbors;
    internal readonly VolumeBrick[] Bricks;
    internal readonly Terrain World;
    internal readonly long Revision;

    internal readonly AoSourceMasks? Source;

    internal AoScene(bool mixed, bool sourceAo)
    {
        World = new(new Gallery(), retainUnloadedEdits: true, sessionMaterials: DemoMaterials.Registry);
        if (sourceAo) Source = new AoSourceMasks(World);
        var editSection = SectionCoord.FromCell(EditCell);
        for (int dx = -1; dx <= 0; dx++)
            for (int dy = -1; dy <= 0; dy++)
                for (int dz = -1; dz <= 0; dz++)
                {
                    var adjacent = editSection.Offset(new(dx, dy, dz));
                    World.LoadSection(adjacent, World.GenerateSection(adjacent));
                }
        sections = new VolumeGrid[32];
        var keys = new HashSet<VolumeBrick>();
        for (int x = -2; x < 2; x++)
            for (int z = -2; z < 2; z++)
                for (int y = 0; y < 2; y++)
                    keys.Add(VolumeBrick.At(new(x, y, z), mixed && x >= 0 ? 1 : 0));
        Bricks = keys.OrderBy(b => b.Level).ThenBy(b => b.First.X).ThenBy(b => b.First.Y).ThenBy(b => b.First.Z).ToArray();
        var cut = new VolumeCut(Bricks, World.Bounds, balanced: true);
        neighbors = Bricks.ToDictionary(b => b, cut.Neighbors);
        foreach (var b in Bricks)
        {
            var grid = VolumeGrid.Generate(World, b, World.SnapshotVolumeEdits(b));
            for (int x = 0; x < b.Span; x++)
                for (int z = 0; z < b.Span; z++)
                    for (int y = 0; y < b.Span; y++)
                        sections[Index(b.First.Offset(new(x, y, z)))] = grid;
        }
    }

    private AoScene(AoScene old, SectionCoord owner)
    {
        World = old.World;
        Revision = World.EditRevision;
        Bricks = old.Bricks;
        neighbors = old.neighbors;
        sections = (VolumeGrid?[])old.sections.Clone();
        var brick = VolumeBrick.At(owner, 0);
        if (Grid(brick).Brick != brick) throw new InvalidOperationException("The edit fixture needs a detail owner.");
        sections[Index(owner)] = new VolumeGrid(brick, World.GetSection(owner));
        if (old.Source != null)
            Source = new AoSourceMasks(old.Source, EditCell, Grid(brick).IsSolidAt(EditCell));
    }

    internal AoScene Edit(bool add)
    {
        Span<SectionCoord> affected = stackalloc SectionCoord[4];
        if (World.SetSection(EditCell, add ? DemoMaterials.Stone : 0u, affected) != 4)
            throw new InvalidOperationException("Expected a visible corner edit.");
        return new(this, SectionCoord.FromCell(EditCell));
    }

    // One world-unit halo, including edge and corner contributors. Off uses the six face dependencies.
    internal VolumeBrick[] Affected(bool ao)
    {
        var changed = new HashSet<VolumeBrick>();
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    if (!ao && Math.Abs(x) + Math.Abs(y) + Math.Abs(z) > 1) continue;
                    var grid = Find(EditCell + new Cell(x, y, z));
                    if (grid != null) changed.Add(grid.Brick);
                }
        return Bricks.Where(changed.Contains).ToArray();
    }

    internal static int Index(SectionCoord c) => (c.Y * 4 + c.Z + 2) * 4 + c.X + 2;

    private static bool Inside(SectionCoord c) => (uint)(c.X + 2) < 4 && (uint)(c.Z + 2) < 4 && (uint)c.Y < 2;
    private VolumeGrid Grid(VolumeBrick b) => sections[Index(b.First)]!;
    private VolumeGrid? Find(Cell p)
    {
        var c = SectionCoord.FromCell(p);
        return Inside(c) ? sections[Index(c)] : null;
    }
    public bool Solid(Cell p)
    {
        var coord = SectionCoord.FromCell(p);
        return Inside(coord) && (Source?.Solid(coord, p) ?? sections[Index(coord)]!.IsSolidAt(p));
    }
    public Vertex[] BaseMesh(VolumeBrick brick) => VolumeSeams.Build(Grid(brick),
        neighbors[brick].Select(face => Array.ConvertAll(face, Grid)).ToArray(), DemoMaterials.Registry);
}
