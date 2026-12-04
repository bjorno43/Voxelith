using System.Numerics;
using Voxelith.World;

namespace Voxelith.Demo;

internal static class DemoMaterials
{
    public const Material Grass = 1, Soil = 2, Stone = 3, Slate = 4, Snow = 5, Bark = 6, Leaves = 7, Marker = 8;
    private sealed record CatalogEntry(string Key, string Name, float[] Top, float[] Side, float[] Bottom, bool LandscapeTint = false, FaceTextures? Textures = null, float[]? Emission = null);
    public static MaterialRegistry LoadCatalog(string path)
    {
        CatalogEntry[] entries;
        try
        {
            using var input = File.OpenRead(path);
            entries = System.Text.Json.JsonSerializer.Deserialize<CatalogEntry[]>(input, new System.Text.Json.JsonSerializerOptions
                { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
                  UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow }) ?? throw new InvalidDataException("Empty material catalog.");
        }
        catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("Invalid material catalog.", ex); }
        var definitions = Registry.InteractiveEntries.Select(e => KeyValuePair.Create(e.Key, e.Definition)).ToList();
        foreach (var e in entries)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.Name)) throw new InvalidDataException("Missing material name.");
            MaterialRegistry.ValidateKey(e.Key);
            var emission = e.Emission switch
            {
                null => Vector3.Zero,
                [var r, var g, var b] => new Vector3(r, g, b),
                _ => throw new InvalidDataException("Emission requires three linear RGB components.")
            };
            definitions.Add(new(e.Key, new(e.Name, Rgb(e.Top), Rgb(e.Side), Rgb(e.Bottom), e.LandscapeTint, e.Textures) { Emission = emission }));
        }
        return new(definitions);
        static Vector3 Rgb(float[]? value) => value is [var r, var g, var b] && value.All(v => float.IsFinite(v) && v >= 0 && v <= 1)
            ? new(r, g, b) : throw new InvalidDataException("Material colors require three linear RGB values in [0,1].");
    }

    private static FaceTextures Block(string name) => FaceTextures.All("voxelith:block/" + name);
    public static MaterialRegistry Registry { get; } = new([
        new("voxelith:grass", new("Grass", new(.23f, .48f, .17f), new(.26f, .37f, .14f), new(.38f, .23f, .13f), true,
            Block("grass_side") with { Top = "voxelith:block/grass", Bottom = "voxelith:block/soil" })),
        new("voxelith:soil", new("Soil", new(.38f, .23f, .13f), true, Block("soil"))),
        new("voxelith:stone", new("Stone", new(.35f, .35f, .39f), textures: Block("stone"))),
        new("voxelith:slate", new("Slate", new(.20f, .25f, .31f), textures: Block("slate"))),
        new("voxelith:snow", new("Snow", new(.73f, .83f, .89f), textures: Block("snow"))),
        new("voxelith:bark", new("Bark", new(.39f, .24f, .10f), new(.24f, .13f, .065f), new(.35f, .20f, .09f),
            Textures: Block("bark") with { Top = "voxelith:block/rings", Bottom = "voxelith:block/rings" })),
        new("voxelith:leaves", new("Leaves", new(.12f, .36f, .16f), true, Block("leaves"))),
        new("voxelith:marker", new("Benchmark marker", new Vector3(.81f, .14f, .29f)))]);
}

internal static class DemoWorlds
{
    public const string Reference = "hills";
    public const string ShadowRoom = "shadow-room";
    public const string Alpine = "alpine";
    public const string Vertical = "vertical";
    public static readonly Vector3 AlpineSpawn = new(28, 55, 88);

    public static GeneratorRegistry Generators { get; } = new GeneratorRegistry()
        .Register(Reference, 1, seed => new Hills(seed))
        .Register("flat", 1, seed => new FlatTerrain(seed))
        .Register(Alpine, 1, seed => new AlpineTerrain(seed))
        .RegisterSections(ShadowRoom, 1, _ => new ShadowRooms(DemoMaterials.Marker, construction: true))
        .RegisterSections(Vertical, 1, seed => new VerticalTerrain(seed));

    public static WorldSession Open(string path, int defaultSeed, string? generator = null, Action? beforeCommit = null) =>
        WorldSession.Open(path, new WorldDefinition(defaultSeed, generator ?? Reference, 1), generator,
            Generators, DemoMaterials.Registry, beforeCommit);
}
