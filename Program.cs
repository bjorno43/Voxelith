using Voxelith.Tests;
using Voxelith.Demo;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Voxelith.Benchmarks;
using Voxelith.Graphics;
using Voxelith.World;

const int seed = 1337;
if (args is ["--vulkan-lifetime-smoke"])
    return VulkanLifetimeSmoke.Run();
if (args is ["--section-smoke"])
    return SectionSmoke.Run();
if (args is ["--vertical-smoke"])
    return VerticalSmoke.Run();
if (args is ["--volume-smoke"])
    return VolumeSmoke.Run();
if (args is ["--alpine-smoke"])
    return AlpineSmoke.Run();
if (args is ["--planner-smoke"])
    return PlannerSmoke.Run();
if (args is ["--save-smoke"])
    return SaveSmoke.Run();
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
if (args is ["--vertical-benchmark" or "--volume-benchmark"] or
    ["--vertical-benchmark" or "--volume-benchmark", "tall" or "verify"] or ["--volume-benchmark", "stress"])
{
    if (detailRadius > SectionStreamer.MaxHorizontalRadius)
    {
        Console.Error.WriteLine($"Section streaming supports a horizontal radius of at most {SectionStreamer.MaxHorizontalRadius}.");
        return 2;
    }
    return VerticalBenchmark.Run(seed, detailRadius, verticalRadius, tall: args is [_, "tall"],
        verify: args is [_, "verify"], volumetric: args[0] == "--volume-benchmark", stress: args is [_, "stress"]);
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
    Console.Error.WriteLine("Usage: dotnet run -- [--world <file> [--generator hills|flat|alpine|vertical]] [--detail-radius <chunks>] [--vertical-radius <sections>]");
    Console.Error.WriteLine("Technical terrain: --alpine-benchmark [gpu|verify], --vertical-benchmark [tall|verify] or --volume-benchmark [tall|verify|stress]");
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
if (!interactive && profilerBenchmarkMode == null && selectedStage.HasValue)
{
    Console.Error.WriteLine("--streaming-stage is available in interactive worlds and the profiler benchmark.");
    return 2;
}

WorldSession? openedSession = null;
TerrainRenderMode terrainMode = lodBenchmarkMode ?? TerrainRenderMode.Legacy;
if (profilerBenchmarkMode != null)
    terrainMode = profilerRenderer switch { "gpu" => TerrainRenderMode.Gpu, "verify" => TerrainRenderMode.Verify, _ => TerrainRenderMode.Cpu };
if (interactive)
{
    string? rendererChoice = Environment.GetEnvironmentVariable("VOXELITH_TERRAIN_RENDERER");
    if (rendererChoice is not (null or "" or "cpu" or "gpu"))
    {
        Console.Error.WriteLine("VOXELITH_TERRAIN_RENDERER must be 'cpu' or 'gpu'.");
        return 2;
    }
    terrainMode = rendererChoice == "gpu" ? TerrainRenderMode.Gpu : TerrainRenderMode.Cpu;
    try
    {
        openedSession = DemoWorlds.Open(savePath, seed, requestedGenerator);
        Console.WriteLine($"World save: {openedSession.Path} ({openedSession.Definition.GeneratorId}, seed {openedSession.Definition.Seed})");
    }
    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine($"Could not open world '{savePath}': {exception.Message}");
        return 1;
    }
}
using var session = openedSession;
bool sectionStreaming = session != null && (session.Terrain.RequiresSectionStreaming || verticalArgument >= 0);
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
    stage, sectionStreaming ? verticalRadius : null);
VulkanWindow.Run(window);
if (session != null && !session.Flush())
    return 1;
return !interactive && !demo.AutomationFinished ? 1 : 0;

