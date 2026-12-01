using System.Numerics;
using Voxelith.World;

namespace Voxelith.Demo;

internal static class DemoMaterials
{
    public const Material Grass = 1, Soil = 2, Stone = 3, Slate = 4, Snow = 5, Bark = 6, Leaves = 7, Marker = 8;
    private sealed record CatalogEntry(string Key, string Name, float[] Top, float[] Side, float[] Bottom, bool LandscapeTint = false);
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
            definitions.Add(new(e.Key, new(e.Name, Rgb(e.Top), Rgb(e.Side), Rgb(e.Bottom), e.LandscapeTint)));
        }
        return new(definitions);
        static Vector3 Rgb(float[]? value) => value is [var r, var g, var b] && value.All(v => float.IsFinite(v) && v >= 0 && v <= 1)
            ? new(r, g, b) : throw new InvalidDataException("Material colors require three linear RGB values in [0,1].");
    }

    public static MaterialRegistry Registry { get; } = new([
        new("voxelith:grass", new("Grass", new(.23f, .48f, .17f), new(.26f, .37f, .14f), new(.38f, .23f, .13f), true)),
        new("voxelith:soil", new("Soil", new Vector3(.38f, .23f, .13f), true)),
        new("voxelith:stone", new("Stone", new Vector3(.35f, .35f, .39f))),
        new("voxelith:slate", new("Slate", new Vector3(.20f, .25f, .31f))),
        new("voxelith:snow", new("Snow", new Vector3(.73f, .83f, .89f))),
        new("voxelith:bark", new("Bark", new(.39f, .24f, .10f), new(.24f, .13f, .065f), new(.35f, .20f, .09f))),
        new("voxelith:leaves", new("Leaves", new Vector3(.12f, .36f, .16f), true)),
        new("voxelith:marker", new("Benchmark marker", new Vector3(.81f, .14f, .29f)))]);
}

internal static class DemoWorlds
{
    public const string Reference = "hills";
    public const string Alpine = "alpine";
    public const string Vertical = "vertical";
    public static readonly Vector3 AlpineSpawn = new(28, 55, 88);

    public static GeneratorRegistry Generators { get; } = new GeneratorRegistry()
        .Register(Reference, 1, seed => new Hills(seed))
        .Register("flat", 1, seed => new FlatTerrain(seed))
        .Register(Alpine, 1, seed => new AlpineTerrain(seed))
        .RegisterSections(Vertical, 1, seed => new VerticalTerrain(seed));

    public static WorldSession Open(string path, int defaultSeed, string? generator = null, Action? beforeCommit = null) =>
        WorldSession.Open(path, new WorldDefinition(defaultSeed, generator ?? Reference, 1), generator,
            Generators, DemoMaterials.Registry, beforeCommit);
}
