using Voxelith.Tests;
using Voxelith.Demo;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

const int seed = 1337;
VoxelAo? ao;
try { ao = VoxelAo.Parse(ref args); }
catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
try { TextureOptions.Configure(ref args); }
catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
if (args is ["--sun-demo" or "--sun-study", ..]) return SunExperiment.Run(args, ao);
if (args is ["--sun-smoke"]) return SunQuality.Contracts();
if (args is ["--cluster-capture" or "--cluster-replay" or "--cluster-route", ..])
    return ClusterExperiment.Run(args, ao);
if (args is ["--cluster-light-smoke"]) return ClusterLightChecks.Run();
if (args is ["--tile-light-smoke"]) return TileLightChecks.Run();
if (args is ["--tile-light-route", "settlement" or "alpine" or "vertical", "1080" or "1420", var lamps,
    "global" or "tile16" or "tile32", var cap, "timing" or "quality" or "quality-cpu" or "verify" or "cpu" or "fragment", var directory, .. var tileExtra] &&
    int.TryParse(lamps, out int registered) && registered is 1 or 128 or 512 && int.TryParse(cap, out int limit) && limit is 8 or 32 or 64 &&
    tileExtra is [] or ["large" or "overlap" or "sparse"])
{
    var (w, h) = args[2] == "1080" ? (1920, 1080) : (3440, 1420);
    var tiles = args[4] == "global" ? null : new TileLightGrid(w, h, args[4] == "tile16" ? 16 : 32, limit);
    bool probe = args[6] is "quality" or "quality-cpu";
    if (probe && (ao != null || tiles == null || args[1] != "settlement") || tileExtra is ["large"] && registered != 1) return 2;
    int factor = probe ? (w == 1920 ? 4 : 5) : 1;
    return OpenLightRoute.Run(args[1], w / factor, h / factor, registered, limit,
        args[6] == "timing" ? "stable" : args[6], directory, ao, tiles, extended: true, fixture: tileExtra.FirstOrDefault() ?? "mixed");
}
if (args is ["--open-light-route", "settlement" or "alpine" or "vertical", var resolution, var countArg, var budgetArg,
    "reference" or "raw" or "stable" or "verify" or "quality", var lightOutput] &&
    int.TryParse(countArg, out int sourceCount) && sourceCount is 128 or 512 &&
    int.TryParse(budgetArg, out int routeBudget) && routeBudget is 8 or 32 or 64 &&
    resolution is "1080" or "1420" or "probe")
{
    bool quality = args[5] == "quality";
    if (quality != (resolution == "probe") || quality && (args[1] != "settlement" || routeBudget != 32 || ao != null)) return 2;
    var (w, h) = resolution switch { "1080" => (1920, 1080), "1420" => (3440, 1420), _ => (480, 270) };
    return OpenLightRoute.Run(args[1], w, h, sourceCount, routeBudget, args[5], lightOutput, ao);
}
if (args is ["--shadow-build-smoke", var buildOutput]) return TerrainDemo.ShadowBuildSmoke(buildOutput, ao);
if (args is ["--shadow-boundary", "128" or "256" or "512", var edgeOutput]) return ShadowBoundary.Run(int.Parse(args[1]), edgeOutput);
if (args is ["--world-sun-route", .. var sunRoute]) return TerrainDemo.WorldSunRoute(sunRoute, ao);
if (args is ["--world-shadow-route", .. var worldShadowArgs]) return WorldShadowRoute.Run(worldShadowArgs, ao);
if (args is ["--point-shadow-smoke"]) return ShadowOracle.Smoke();
if (args is ["--point-shadow-study", .. var shadowOptions]) return PointShadowStudy.Run(shadowOptions, ao);
if (args is ["--point-light-smoke"]) return PointLightChecks.Contracts();
if (args is ["--point-light-demo"]) return PointLightDemo.Run(ao);
if (args is ["--point-light-study", "reference" or "gpu" or "cpu" or "legacy" or "verify", _, ..] &&
    (args.Length == 3 || args is [_, _, _, "large"] or [_, "reference", _, "extreme"] or [_, "gpu" or "cpu", _, "reverse"]))
    return PointLightDemo.Run(ao, args[2], args[1], args.Length == 4 ? args[3] : "");
#if VOXEL_AO_PILOT
if (args is ["--ao-study", .. var aoOptions]) return AoStudy.Run(aoOptions);
#endif
if (args is ["--alpine-altitude-flight", var traceFile])
    return AlpineAltitudeFlight.Run(traceFile);
if (args is ["--texture-preview", var output])
    return TextureDrawStudy.Run(TerrainRenderMode.Gpu, output);
if (args is ["--texture-benchmark", "cpu" or "gpu"])
    return TextureDrawStudy.Run(Enum.Parse<TerrainRenderMode>(args[1], true));
if (args is ["--voxel-ao-smoke"]) return VoxelAoSmoke.Run();
if (args is ["--texture-smoke", "cpu" or "gpu" or "verify" or "legacy"])
    return TextureSmoke.Run(Enum.Parse<TerrainRenderMode>(args[1], true));
if (args is ["--wide-material-smoke"]) return WideMaterialSmoke.Run();
if (args is ["--lod-material-study"]) return LodMaterialStudy.Run(seed);
if (args is ["--material-gpu-study", var size, var culling, .. var extra] && int.TryParse(size, out int visible)
    && visible is 8 or 256 or 4096 && culling is "gpu" or "cpu" or "verify" or "legacy" && extra is [] or ["high"])
    return MaterialGpuStudy.Run(visible, Enum.Parse<TerrainRenderMode>(culling, true), extra.Length != 0);
if (args is ["--convert-save", ..])
{
    if (args is not ([_, _, _] or [_, _, _, "--legacy-material-map", _]))
    {
        Console.Error.WriteLine("Usage: --convert-save <v1-or-v2-file> <new-v3-file> [--legacy-material-map <json>]");
        return 2;
    }
    try
    {
        var map = args.Length == 5 ? WorldSaveMigration.ReadMap(args[4]) : null;
        WorldSaveMigration.Convert(args[1], args[2], DemoWorlds.Generators, DemoMaterials.Registry, map);
        Console.WriteLine($"Verified v3 copy: {Path.GetFullPath(args[2])}");
        return 0;
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
}
if (args is ["--section-palette-study"])
    return SectionPaletteStudy.Run();
if (args is ["--material-storage-study"])
    return MaterialStorageStudy.Run(seed);
if (args is ["--volume-gain-study", var gainWorld] && gainWorld is "flat" or "hills" or "alpine" or "vertical")
    return VolumeGainStudy.Run(gainWorld);
if (args is ["--volume-quality-study", var studyWorld, var studyMode, .. var studyOptions])
    return VolumeQualityStudy.Run(seed, studyWorld, studyMode, studyOptions);
if (args is ["--vulkan-lifetime-smoke"])
    return VulkanLifetimeSmoke.Run();
if (args is ["--section-palette-smoke"])
    return SectionPaletteSmoke.Run();
if (args is ["--section-smoke"])
    return SectionSmoke.Run();
if (args is ["--vertical-smoke"])
    return VerticalSmoke.Run();
if (args is ["--volume-smoke"])
    return VolumeSmoke.Run();
if (args is ["--publication-smoke"])
    return VolumePublicationSmoke.Run();
if (args is ["--async-volume-smoke"])
    return VolumePublicationSmoke.Run(asyncPlanning: true);
if (args is ["--incremental-volume-smoke"])
    return IncrementalVolumeSmoke.Run();
if (args is ["--alpine-smoke"])
    return AlpineSmoke.Run();
if (args is ["--planner-smoke"])
    return PlannerSmoke.Run();
if (args is ["--save-smoke"])
    return SaveSmoke.Run();
if (args is ["--material-save-smoke"])
    return MaterialSaveSmoke.Run();
if (args is ["--save-smoke-child", var phase, var testPath])
    return SaveSmoke.RunChild(phase, testPath);

int detailRadius = TerrainStreamer.DefaultRadius;
int radiusArgument = Array.IndexOf(args, "--detail-radius");
if (radiusArgument >= 0)
{
    if (radiusArgument + 1 >= args.Length || !int.TryParse(args[radiusArgument + 1], out detailRadius) ||
        detailRadius < 0 || detailRadius > TerrainStreamer.MaxRadius)
    {
        Console.Error.WriteLine($"--detail-radius requires an integer from 0 through {TerrainStreamer.MaxRadius}.");
        return 2;
    }
    args = [.. args[..radiusArgument], .. args[(radiusArgument + 2)..]];
}
int verticalRadius = SectionStreamer.DefaultVerticalRadius;
int verticalArgument = Array.IndexOf(args, "--vertical-radius");
if (verticalArgument >= 0)
{
    if (verticalArgument + 1 >= args.Length || !int.TryParse(args[verticalArgument + 1], out verticalRadius) ||
        verticalRadius < 1 || verticalRadius > SectionStreamer.MaxVerticalRadius)
    {
        Console.Error.WriteLine($"--vertical-radius requires an integer from 1 through {SectionStreamer.MaxVerticalRadius}.");
        return 2;
    }
    args = [.. args[..verticalArgument], .. args[(verticalArgument + 2)..]];
}
bool asyncPlanning = true;
VolumePlannerVariant planner = VolumePlannerVariant.Incremental;
int plannerArgument = Array.IndexOf(args, "--volume-planner");
if (plannerArgument >= 0)
{
    if (plannerArgument + 1 >= args.Length || args[plannerArgument + 1] is not
        ("sync" or "async" or "topology" or "frontier" or "incremental"))
    {
        Console.Error.WriteLine("--volume-planner expects sync, async, topology, frontier or incremental.");
        return 2;
    }
    asyncPlanning = args[plannerArgument + 1] != "sync";
    planner = args[plannerArgument + 1] switch
    {
        "topology" => VolumePlannerVariant.Topology,
        "frontier" => VolumePlannerVariant.Frontier,
        "incremental" => VolumePlannerVariant.Incremental,
        _ => VolumePlannerVariant.Full
    };
    args = [.. args[..plannerArgument], .. args[(plannerArgument + 2)..]];
}
WorldDaylight? daylight;
try { daylight = WorldDaylight.Parse(ref args); }
catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
bool shadowStart = args.Contains("--point-shadows");
if (shadowStart) args = args.Where(a => a != "--point-shadows").ToArray();
bool explicitShadowSize = args.Contains("--shadow-size");
if (!TakeOption(ref args, "--shadow-size", 128, 512, PointShadowMaps.DefaultResolution, out int shadowSize) ||
    shadowSize is not (128 or 256 or 512))
{
    Console.Error.WriteLine("--shadow-size accepts 128, 256 or 512 pixels per face.");
    return 2;
}
bool lightStart = shadowStart || args.Contains("--point-lights");
if (lightStart) args = args.Where(a => a != "--point-lights").ToArray();
bool explicitLightBudget = args.Contains("--light-budget");
if (!TakeOption(ref args, "--light-budget", 1, PointLightFrame.MaxSelected, 32, out int lightBudget)) return 2;
if ((ao != null || (daylight != null || lightStart || explicitLightBudget || explicitShadowSize) && !args.Contains("--volume-lod3")) && !args.Contains("--volume-lod6"))
    args = [.. args, "--volume-lod6"];
int volumeOptIn = Array.IndexOf(args, "--volume-lod6");
bool shortVolumeReference = args.Contains("--volume-lod3");
if (shortVolumeReference)
{
    if (volumeOptIn >= 0)
    {
        Console.Error.WriteLine("Choose one volumetric LOD range.");
        return 2;
    }
    args = args.Where(arg => arg != "--volume-lod3").ToArray();
}
bool localPublication = false;
int publicationArgument = Array.IndexOf(args, "--volume-publication");
if (publicationArgument >= 0)
{
    if (publicationArgument + 1 >= args.Length || args[publicationArgument + 1] is not ("full" or "local"))
    {
        Console.Error.WriteLine("--volume-publication expects full or local.");
        return 2;
    }
    localPublication = args[publicationArgument + 1] == "local";
    args = [.. args[..publicationArgument], .. args[(publicationArgument + 2)..]];
    volumeOptIn = Array.IndexOf(args, "--volume-lod6");
}
bool hasVolumeOptions = args.Any(arg => arg is "--lod-horizontal" or "--lod-vertical" or "--volume-jobs");
if (volumeOptIn < 0 && hasVolumeOptions)
{
    Console.Error.WriteLine("LOD distance and job options require --volume-lod6.");
    return 2;
}
VolumeLodSettings? volumeSettings = null;
if (volumeOptIn >= 0)
{
    args = [.. args[..volumeOptIn], .. args[(volumeOptIn + 1)..]];
    if (!TakeOption(ref args, "--lod-horizontal", VolumeLodSettings.MinDistance, VolumeLodSettings.MaxHorizontal,
            VolumeLodSettings.DefaultHorizontal, out int horizontal) ||
        !TakeOption(ref args, "--lod-vertical", VolumeLodSettings.MinDistance, VolumeLodSettings.MaxVertical,
            VolumeLodSettings.DefaultVertical, out int vertical) ||
        !TakeOption(ref args, "--volume-jobs", 1, VolumeLodStreamer.JobLimit, VolumeLodStreamer.JobLimit, out int jobs))
        return 2;
    volumeSettings = new VolumeLodSettings(horizontal, vertical, jobs, localPublication, asyncPlanning, planner) { Ao = ao };
}
if ((daylight != null || lightStart || explicitLightBudget || explicitShadowSize) && args.Any(a => a.StartsWith("--") &&
    a is not ("--world" or "--generator" or "--materials" or "--place-material" or "--streaming-stage")))
{
    Console.Error.WriteLine("Light options require an interactive volumetric world.");
    return 2;
}
if (args is ["--ao-route", "alpine" or "vertical", var widthText, var heightText, var routeDirectory, var drawMode]
    && volumeSettings is { } routeSettings && int.TryParse(widthText, out int routeWidth) &&
    int.TryParse(heightText, out int routeHeight) && routeWidth is >= 320 and <= 4096 && routeHeight is >= 240 and <= 2160
    && drawMode is "gpu" or "verify" or "legacy" or "cpu" or "pilot")
    return AoIntegrationRoute.Run(args[1], routeWidth, routeHeight, routeDirectory, drawMode, routeSettings, detailRadius, verticalRadius);
if (ao != null && args.Length != 0 && !args.Any(arg => arg is "--world" or "--materials" or "--place-material"))
{
    Console.Error.WriteLine("Use --ao on with an interactive volumetric world or the AO integration route.");
    return 2;
}
if (shortVolumeReference && args is not ([] or ["--world", _] or ["--world", _, "--generator", "vertical"]))
{
    Console.Error.WriteLine("--volume-lod3 selects the interactive Vertical reference.");
    return 2;
}
if (args is ["--volume-sight"])
{
    if (volumeSettings is not { HorizontalDistance: >= 2048 } sight || detailRadius > SectionStreamer.MaxHorizontalRadius)
    {
        Console.Error.WriteLine("The sight test requires --volume-lod6, a horizontal distance of 2048 and a supported detail radius.");
        return 2;
    }
    return VolumeSightSmoke.Run(seed, sight, detailRadius, verticalRadius);
}
if (args is ["--compat-benchmark", "hills" or "flat" or "alpine", "legacy" or "volume"] or
    ["--compat-benchmark", "hills" or "flat" or "alpine", "legacy" or "volume", "verify"])
{
    if (detailRadius > SectionStreamer.MaxHorizontalRadius || volumeSettings.HasValue ||
        ((publicationArgument >= 0 || plannerArgument >= 0) && args[2] != "volume"))
    {
        Console.Error.WriteLine("The comparison benchmark uses fixed LOD distances and a supported detail radius.");
        return 2;
    }
    return LegacyVolumeBenchmark.Run(seed, args[1], args[2] == "volume", detailRadius, verticalRadius,
        args.Length == 4, localPublication, asyncPlanning, planner);
}
if ((publicationArgument >= 0 || plannerArgument >= 0) && !volumeSettings.HasValue)
{
    Console.Error.WriteLine("Volumetric planner and publication options require --volume-lod6 or the volumetric compatibility benchmark.");
    return 2;
}
if (args is ["--vertical-benchmark" or "--volume-benchmark"] or
    ["--vertical-benchmark" or "--volume-benchmark", "tall" or "verify"] or ["--volume-benchmark", "stress" or "stress-long"])
{
    if (detailRadius > SectionStreamer.MaxHorizontalRadius)
    {
        Console.Error.WriteLine($"Section streaming supports a horizontal radius of at most {SectionStreamer.MaxHorizontalRadius}.");
        return 2;
    }
    bool volumetric = args[0] == "--volume-benchmark";
    if (!volumetric && volumeSettings.HasValue)
    {
        Console.Error.WriteLine("The section-only benchmark does not accept --volume-lod6. Use --volume-benchmark.");
        return 2;
    }
    return VerticalBenchmark.Run(seed, detailRadius, verticalRadius, tall: args is [_, "tall"],
        verify: args is [_, "verify"], volumetric, stress: args is [_, "stress" or "stress-long"], volumeSettings,
        longStress: args is [_, "stress-long"]);
}
int studyArgument = Array.IndexOf(args, "--streaming-study");
if (studyArgument >= 0)
    args = [.. args[..studyArgument], .. args[(studyArgument + 1)..]];
int stageArgument = Array.IndexOf(args, "--streaming-stage");
StreamingStage? selectedStage = null;
if (stageArgument >= 0)
{
    if (stageArgument + 1 == args.Length || args[stageArgument + 1] is not ("reference" or "detail" or "lod" or "batched"))
    {
        Console.Error.WriteLine("--streaming-stage expects reference, detail, lod or batched.");
        return 2;
    }
    selectedStage = Enum.Parse<StreamingStage>(args[stageArgument + 1], ignoreCase: true);
    args = [.. args[..stageArgument], .. args[(stageArgument + 2)..]];
}

bool smoke = args is ["--smoke"];
bool streamSmoke = args is ["--stream-smoke"];
bool benchmark = args is ["--benchmark"];
bool streamBenchmark = args is ["--stream-benchmark"];
bool alpineBenchmark = args is ["--alpine-benchmark"] or ["--alpine-benchmark", "gpu" or "verify"];
if (alpineBenchmark)
    args = ["--profiler-benchmark", "capture", "uncapped", args.Length == 2 ? args[1] : "gpu"];
string? profilerBenchmarkMode = args is ["--profiler-benchmark", "off" or "overlay" or "capture" or "both"] or
    ["--profiler-benchmark", "off" or "overlay" or "capture" or "both", "30" or "60" or "100" or "capped" or "uncapped"] or
    ["--profiler-benchmark", "off" or "overlay" or "capture" or "both", "30" or "60" or "100" or "capped" or "uncapped", "gpu" or "verify"]
    ? args[1] : null;
string? profilerPacing = profilerBenchmarkMode != null && args.Length >= 3 ? args[2] : null;
string? profilerRenderer = profilerBenchmarkMode != null && args.Length == 4 ? args[3] : null;
if (studyArgument >= 0 && profilerPacing == null)
{
    Console.Error.WriteLine("--streaming-study requires a capped or uncapped profiler benchmark.");
    return 2;
}
TerrainRenderMode? lodBenchmarkMode = args switch
{
    ["--lod-benchmark"] or ["--lod-benchmark", "cpu"] => TerrainRenderMode.Cpu,
    ["--lod-benchmark", "unculled"] => TerrainRenderMode.Unculled,
    ["--lod-benchmark", "gpu"] => TerrainRenderMode.Gpu,
    ["--lod-benchmark", "verify"] => TerrainRenderMode.Verify,
    _ => null
};
bool lodBenchmark = lodBenchmarkMode.HasValue;
string? catalogPath = null, placementKey = null;
foreach (string option in new[] { "--materials", "--place-material" })
{
    int index = Array.IndexOf(args, option);
    if (index < 0) continue;
    if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"{option} requires a value.");
        return 2;
    }
    if (option == "--materials") catalogPath = args[index + 1]; else placementKey = args[index + 1];
    args = [.. args[..index], .. args[(index + 2)..]];
}
uint placement = DemoMaterials.Stone;
bool interactive = args.Length == 0;
string savePath = Path.Combine("saves", "world.json");
string? requestedGenerator = null;
if (args is ["--world", var worldPath])
{
    interactive = true;
    savePath = worldPath;
}
else if (args is ["--world", var newWorldPath, "--generator", var generatorId])
{
    interactive = true;
    savePath = newWorldPath;
    requestedGenerator = generatorId;
}
if (!interactive && !smoke && !streamSmoke && !benchmark && !streamBenchmark && !lodBenchmark && profilerBenchmarkMode == null)
{
    Console.Error.WriteLine("Usage: dotnet run -- [--world <file> [--generator hills|flat|alpine|vertical|shadow-room]] [--detail-radius <chunks>] [--vertical-radius <sections>]");
    Console.Error.WriteLine("Voxel AO: --volume-lod6 --ao on|off [--ao-radius 16..96] [--ao-strength 0..1] [--ao-masks 0..4096]. F8 toggles shading.");
    Console.Error.WriteLine("Terrain textures: --textures on|off [--anisotropy 1..16] [--texture-dir <root>].");
    Console.Error.WriteLine("Alpine vertical flight: --alpine-altitude-flight <output.csv> [--textures on|off].");
    Console.Error.WriteLine("Volumetric daylight: --sun [--hour H] [--day-seconds 1..86400] [--time-rate 0..64] [--time-paused] [--cascades 0..4] [--sun-size 256|512|1024] [--sun-distance 32..256] [--sun-filter nearest|pcf2|pcf3|voxel].");
    Console.Error.WriteLine("World lights: --point-lights [--light-budget 1..64]. L toggles the volumetric lighting pipeline.");
    Console.Error.WriteLine("Volumetric point shadows: --point-shadows [--shadow-size 128|256|512]. H toggles, J picks last torch, K picks camera lamp.");
    Console.Error.WriteLine("Construction fixture: --world saves/shadow-room.json --generator shadow-room --point-shadows.");
    Console.Error.WriteLine("Point light pilot: --point-light-demo | --point-light-smoke | --point-light-study gpu|cpu|verify|legacy|reference <directory>.");
    Console.Error.WriteLine("Texture tests: --texture-smoke cpu|gpu|verify|legacy, --texture-benchmark cpu|gpu, --texture-preview <output.ppm>.");
    Console.Error.WriteLine("Interactive materials: --materials <catalog.json> [--place-material <namespace:key>]. New worlds with a catalog use v3.");
    Console.Error.WriteLine("Material saves: --convert-save <v1-or-v2-file> <new-v3-file> [--legacy-material-map <json>] | --material-save-smoke");
    Console.Error.WriteLine("Technical terrain: --alpine-benchmark [gpu|verify], --vertical-benchmark [tall|verify], --volume-benchmark [tall|verify|stress], --volume-sight or --compat-benchmark <hills|flat|alpine> <legacy|volume>");
    Console.Error.WriteLine("Volumetric options: --volume-lod6 [--lod-horizontal <voxels>] [--lod-vertical <voxels>] [--volume-jobs <workers>] [--volume-publication full|local] [--volume-planner sync|async|topology|frontier|incremental]. Vertical reference: --volume-lod3.");
    Console.Error.WriteLine("Quality pilot: --volume-quality-study flat|hills|alpine|vertical quality|distance|error [pixels]");
    Console.Error.WriteLine("Split gain study: --volume-gain-study flat|hills|alpine|vertical");
    Console.Error.WriteLine("Test modes: --smoke | --section-smoke | --vertical-smoke | --volume-smoke | --planner-smoke | --stream-smoke | --save-smoke | --vulkan-lifetime-smoke | --benchmark | --stream-benchmark | --lod-benchmark [unculled|cpu|gpu|verify]");
    Console.Error.WriteLine("Profiler benchmark: --profiler-benchmark <off|overlay|capture|both> [30|60|100|uncapped [gpu|verify]] [--detail-radius <chunks>] [--streaming-study] [--streaming-stage <reference|detail|lod|batched>]");
    return 2;
}
if (!interactive && profilerBenchmarkMode == null && radiusArgument >= 0)
{
    Console.Error.WriteLine("--detail-radius is available in interactive worlds and the profiler benchmark.");
    return 2;
}
if (!interactive && verticalArgument >= 0)
{
    Console.Error.WriteLine("--vertical-radius is available in interactive worlds and the vertical benchmark.");
    return 2;
}
if (volumeSettings.HasValue && !interactive)
{
    Console.Error.WriteLine("--volume-lod6 requires an interactive world, --volume-benchmark or --volume-sight.");
    return 2;
}
if (!interactive && profilerBenchmarkMode == null && selectedStage.HasValue)
{
    Console.Error.WriteLine("--streaming-stage is available in interactive worlds and the profiler benchmark.");
    return 2;
}

WorldSession? openedSession = null;
TerrainRenderMode terrainMode = lodBenchmarkMode ?? TerrainRenderMode.Legacy;
if (profilerBenchmarkMode != null)
    terrainMode = profilerRenderer switch { "gpu" => TerrainRenderMode.Gpu, "verify" => TerrainRenderMode.Verify, _ => TerrainRenderMode.Cpu };
if (!interactive && (catalogPath != null || placementKey != null)) return 2;
if (interactive)
{
    string? rendererChoice = Environment.GetEnvironmentVariable("VOXELITH_TERRAIN_RENDERER");
    if (rendererChoice is not (null or "" or "cpu" or "gpu"))
    {
        Console.Error.WriteLine("VOXELITH_TERRAIN_RENDERER must be 'cpu' or 'gpu'.");
        return 2;
    }
    try
    {
        var requested = shortVolumeReference ? DemoWorlds.Vertical : requestedGenerator;
        var installed = catalogPath == null ? DemoMaterials.Registry : DemoMaterials.LoadCatalog(catalogPath);
        openedSession = WorldSession.Open(savePath, new(seed, requested ?? DemoWorlds.Reference, 1), requested,
            DemoWorlds.Generators, installed, createV3: catalogPath != null);
        if (placementKey != null)
        {
            placement = openedSession.Materials.HandleOf(placementKey);
            if (placement == 0 || (!openedSession.WideEdits && !MaterialRegistry.IsHistorical(placement)))
                throw new InvalidDataException("Choose a solid material and use a v3 world for additional materials (--convert-save).");
        }
        if (openedSession.Terrain.RequiresSectionStreaming && !shortVolumeReference)
            volumeSettings ??= new(VolumeLodSettings.DefaultHorizontal, VolumeLodSettings.DefaultVertical, VolumeLodStreamer.JobLimit);
        bool volumetricWorld = openedSession.Terrain.RequiresSectionStreaming || volumeSettings.HasValue;
        terrainMode = rendererChoice == "gpu" || (volumetricWorld && rendererChoice is null or "")
            ? TerrainRenderMode.Gpu : TerrainRenderMode.Cpu;
        Console.WriteLine($"World save: {openedSession.Path} ({openedSession.Definition.GeneratorId}, seed {openedSession.Definition.Seed})");
    }
    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
    {
        openedSession?.Dispose();
        Console.Error.WriteLine($"Could not open world '{savePath}': {exception.Message}");
        return 1;
    }
}
using var session = openedSession;
bool sectionStreaming = session != null && (session.Terrain.RequiresSectionStreaming || verticalArgument >= 0 ||
    volumeSettings.HasValue);
if (sectionStreaming && (detailRadius > SectionStreamer.MaxHorizontalRadius || selectedStage.HasValue))
{
    Console.Error.WriteLine($"Section streaming uses the update path and supports a horizontal radius of at most {SectionStreamer.MaxHorizontalRadius}.");
    return 2;
}
StreamingStage stage = selectedStage ?? (interactive || alpineBenchmark ? StreamingStage.Batched : StreamingStage.Reference);

string? benchmarkOutput = benchmark ? Environment.GetEnvironmentVariable("VOXELITH_BENCHMARK_OUTPUT") : null;
bool benchmarkWindow = benchmark || streamBenchmark || lodBenchmark;
var options = WindowOptions.DefaultVulkan;
options.Title = "Voxelith";
options.Size = benchmarkWindow ? new Vector2D<int>(1920, 1080) :
    smoke || streamSmoke ? new Vector2D<int>(720, 480) : new Vector2D<int>(1280, 720);
options.UpdatesPerSecond = 120;
if (interactive || benchmarkWindow)
{
    options.FramesPerSecond = 0;
    options.VSync = false;
}
if (benchmarkWindow)
    options.UpdatesPerSecond = 0;
if (profilerBenchmarkMode != null)
{
    options.Size = new Vector2D<int>(3440, 1440);
    options.FramesPerSecond = profilerPacing switch { "30" => 30, "60" => 60, "uncapped" => 0, _ => 100 };
    options.VSync = false;
}
if (stage == StreamingStage.Batched)
    options.UpdatesPerSecond = 240;
options.IsVisible = interactive;
using var window = Window.Create(options);
using var demo = new TerrainDemo(window, seed, smoke, streamSmoke,
    benchmark ? new BenchmarkRun(seed, benchmarkOutput) : null, streamBenchmark ? new StreamingBenchmark(seed) : null,
    session, lodBenchmark ? new LodBenchmark(seed) : null, terrainMode, detailRadius,
    profilerBenchmarkMode != null ? new ProfilerBenchmark(profilerBenchmarkMode, profilerPacing, studyArgument >= 0 || alpineBenchmark, stage, alpineBenchmark) : null,
    stage, sectionStreaming ? verticalRadius : null, volumeSettings, placement, lightStart, lightBudget, shadowStart, shadowSize, daylight: daylight);
VulkanWindow.Run(window);
if (session != null && !session.Flush())
    return 1;
return !interactive && !demo.AutomationFinished ? 1 : 0;

static bool TakeOption(ref string[] arguments, string name, int min, int max, int fallback, out int value)
{
    value = fallback;
    int index = Array.IndexOf(arguments, name);
    if (index < 0)
        return true;
    if (index + 1 >= arguments.Length || !int.TryParse(arguments[index + 1], out value) || value < min || value > max)
    {
        Console.Error.WriteLine($"{name} requires an integer from {min} through {max}.");
        return false;
    }
    arguments = [.. arguments[..index], .. arguments[(index + 2)..]];
    return true;
}

