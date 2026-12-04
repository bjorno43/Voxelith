using System.Numerics;
using Silk.NET.Core.Native;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using Voxelith.World;
using Buffer = Silk.NET.Vulkan.Buffer;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer : IDisposable
{
    private readonly Vk vk = Vk.GetApi();
    private readonly IWindow window;
    private readonly MaterialRegistry materials;
    private readonly int terrainHeight;
    private readonly Dictionary<MeshKey, Mesh> meshes = [];
    private readonly Dictionary<MeshKey, TerrainMeshData> pendingMeshes = [];
    private readonly Dictionary<DeviceMemory, ulong>? deviceLocalAllocations;
    private readonly bool prewarmOverlay;
    public ulong DeviceLocalBytes { get; private set; }
    private Instance instance;
    private KhrSurface surfaceApi = null!;
    private SurfaceKHR surface;
    private PhysicalDevice physicalDevice;
    private Device device;
    private Queue queue;
    private uint queueFamily;
    private KhrSwapchain swapchainApi = null!;
    private CommandPool commandPool;
    private CommandBuffer commandBuffer;
    private Fence frameFence;
    private Semaphore imageAvailable;
    private Mesh crosshair;
    private bool resizePending = true;
    private bool disposed;

    private readonly record struct Mesh(Buffer Buffer, DeviceMemory Memory, uint VertexCount, ulong AllocationBytes,
        uint FirstVertex = 0);
    private readonly record struct MeshKey(ChunkCoord Origin, int Level, int SectionY = 0, long VolumeId = 0)
    {
        public static MeshKey Fine(ChunkCoord coord) => new(coord, -1);
        public static MeshKey Section(SectionCoord coord) => new(coord.Column, -2, coord.Y);
        public static MeshKey Coarse(LodTile tile) => new(tile.OriginChunk, tile.Level);
        public static MeshKey Volume(VolumeMesh mesh) =>
            new(mesh.Brick.First.Column, mesh.Brick.Level, mesh.Brick.First.Y, mesh.Id);
        public bool HasVerticalBounds => Level == -2 || VolumeId != 0;
        public bool IsCoarse => VolumeId != 0 ? Level > 0 : Level >= 0;
        public Cell Position => Origin.Origin with { Y = SectionY << Terrain.ChunkShift };
    }

    public TerrainRenderMode TerrainMode { get; private set; }
    private bool SharedTerrain => TerrainMode != TerrainRenderMode.Legacy;
    private bool GpuCulling => TerrainMode is TerrainRenderMode.Gpu or TerrainRenderMode.Verify;

    public VulkanRenderer(IWindow window, MaterialRegistry materials, int terrainHeight, Vertex[] screenReticle, bool measure = false, TerrainRenderMode terrainMode = TerrainRenderMode.Legacy,
        bool interactivePresentation = false, bool enableProfiler = false, bool enableDepthProbe = false, bool enableColorProbe = false, bool defaultTextures = false, VoxelAo? voxelAo = null, PointLightFrame? lighting = null)
    {
        this.lighting = lighting;
        ao = voxelAo;
        AoStrength = ao?.Strength ?? 0;
        AoRadius = ao?.Radius ?? 0;
        textured = TextureOptions.Enabled ?? defaultTextures;
        this.window = window;
        this.materials = materials;
        this.terrainHeight = terrainHeight;
        this.measure = measure;
        this.interactivePresentation = interactivePresentation;
        this.enableDepthProbe = enableDepthProbe;
        this.enableColorProbe = enableColorProbe;
        deviceLocalAllocations = enableProfiler ? [] : null;
        prewarmOverlay = enableProfiler;
        TerrainMode = terrainMode;
        try
        {
            CreateDevice();
            CreateCommands();
            CreateMaterialTable();
            if (SharedTerrain)
                CreateTerrainBuffers();
            if (GpuCulling)
                CreateCullingPipeline();
            if (measure || enableProfiler)
                CreateTimestampQueries();
            crosshair = UploadMesh(screenReticle);
            window.FramebufferResize += OnResize;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void CreateDevice()
    {
        var windowSurface = window.VkSurface ?? throw new InvalidOperationException("Window does not provide a Vulkan surface.");
        byte** extensions = windowSurface.GetRequiredExtensions(out uint extensionCount);
        if (Environment.GetEnvironmentVariable("VOXELITH_VULKAN_VALIDATION") == "1")
        {
            byte** layers = stackalloc byte*[1];
            layers[0] = (byte*)SilkMarshal.StringToPtr("VK_LAYER_KHRONOS_validation");
            try
            {
                CreateInstance(extensions, extensionCount, layers, 1);
            }
            finally
            {
                SilkMarshal.Free((nint)layers[0]);
            }
        }
        else
        {
            CreateInstance(extensions, extensionCount, null, 0);
        }

        if (!vk.TryGetInstanceExtension(instance, out surfaceApi))
            throw new InvalidOperationException("VK_KHR_surface is unavailable.");
        surface = windowSurface.Create<AllocationCallbacks>(instance.ToHandle(), null).ToSurface();

        uint count = 0;
        Check(vk.EnumeratePhysicalDevices(instance, &count, null), "Enumerate physical devices");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* devicesPtr = devices)
            Check(vk.EnumeratePhysicalDevices(instance, &count, devicesPtr), "Enumerate physical devices");

        int bestScore = 0;
        foreach (var candidate in devices)
        {
            vk.GetPhysicalDeviceProperties(candidate, out var properties);
            if (properties.ApiVersion < Vk.Version13 || !SupportsRequiredFeatures(candidate))
                continue;
            if (FindQueue(candidate) is not uint family)
                continue;

            int score = properties.DeviceType == PhysicalDeviceType.DiscreteGpu ? 2 : 1;
            if (score > bestScore)
            {
                bestScore = score;
                physicalDevice = candidate;
                queueFamily = family;
            }
        }

        if (physicalDevice.Handle == 0)
            throw new InvalidOperationException("A Vulkan 1.3 device with dynamic rendering and a graphics/present queue is required.");

        if (GpuCulling && !SupportsGpuCulling())
        {
            if (measure || TerrainMode == TerrainRenderMode.Verify)
                throw new NotSupportedException("GPU culling needs a graphics/compute queue and Vulkan multiDrawIndirect and drawIndirectFirstInstance.");
            Console.WriteLine("GPU culling is unavailable. Using CPU frustum culling.");
            TerrainMode = TerrainRenderMode.Cpu;
        }
        vk.GetPhysicalDeviceFeatures(physicalDevice, out var availableFeatures);
        vk.GetPhysicalDeviceProperties(physicalDevice, out var deviceProperties);
        Anisotropy = textured && availableFeatures.SamplerAnisotropy
            ? Math.Min(TextureOptions.Anisotropy, deviceProperties.Limits.MaxSamplerAnisotropy) : 1f;
        var enabledFeatures = new PhysicalDeviceFeatures
        {
            SamplerAnisotropy = Anisotropy > 1,
            MultiDrawIndirect = GpuCulling,
            DrawIndirectFirstInstance = GpuCulling
        };

        float priority = 1;
        var queueInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = queueFamily,
            QueueCount = 1,
            PQueuePriorities = &priority
        };
        var rendering = new PhysicalDeviceDynamicRenderingFeatures
        {
            SType = StructureType.PhysicalDeviceDynamicRenderingFeatures,
            DynamicRendering = true
        };
        HasMemoryBudget = SupportsExtension(physicalDevice, "VK_EXT_memory_budget");
        byte** enabledExtensions = stackalloc byte*[2];
        byte* budgetExtension = HasMemoryBudget ? (byte*)SilkMarshal.StringToPtr("VK_EXT_memory_budget") : null;
        byte* swapchainExtension = (byte*)SilkMarshal.StringToPtr(KhrSwapchain.ExtensionName);
        try
        {
            enabledExtensions[0] = swapchainExtension;
            enabledExtensions[1] = budgetExtension;
            var info = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                PNext = &rendering,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &queueInfo,
                PEnabledFeatures = &enabledFeatures,
                EnabledExtensionCount = HasMemoryBudget ? 2u : 1u,
                PpEnabledExtensionNames = enabledExtensions
            };
            Check(vk.CreateDevice(physicalDevice, &info, null, out device), "Create logical device");
        }
        finally
        {
            SilkMarshal.Free((nint)swapchainExtension);
            if (budgetExtension != null) SilkMarshal.Free((nint)budgetExtension);
        }

        vk.GetDeviceQueue(device, queueFamily, 0, out queue);
        if (!vk.TryGetDeviceExtension(instance, device, out swapchainApi))
            throw new InvalidOperationException("VK_KHR_swapchain is unavailable.");

        vk.GetPhysicalDeviceProperties(physicalDevice, out var selected);
        DeviceName = SilkMarshal.PtrToString((nint)selected.DeviceName) ?? "Unknown";
        DriverVersion = selected.DriverVersion;
        timestampPeriod = selected.Limits.TimestampPeriod;
        if (measure)
        {
            var driver = new PhysicalDeviceDriverProperties { SType = StructureType.PhysicalDeviceDriverProperties };
            var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &driver };
            vk.GetPhysicalDeviceProperties2(physicalDevice, &properties);
            DriverInfo = SilkMarshal.PtrToString((nint)driver.DriverInfo) ?? "";
        }
        Console.WriteLine($"Vulkan device: {DeviceName}");
    }

    private void CreateInstance(byte** extensions, uint extensionCount, byte** layers, uint layerCount)
    {
        var app = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version13 };
        var info = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &app,
            EnabledExtensionCount = extensionCount,
            PpEnabledExtensionNames = extensions,
            EnabledLayerCount = layerCount,
            PpEnabledLayerNames = layers
        };
        Check(vk.CreateInstance(&info, null, out instance), "Create Vulkan instance");
    }

    private bool SupportsRequiredFeatures(PhysicalDevice candidate)
    {
        var rendering = new PhysicalDeviceDynamicRenderingFeatures { SType = StructureType.PhysicalDeviceDynamicRenderingFeatures };
        var features = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &rendering };
        vk.GetPhysicalDeviceFeatures2(candidate, &features);
        if (!rendering.DynamicRendering)
            return false;

        return SupportsExtension(candidate, KhrSwapchain.ExtensionName);
    }

    private bool SupportsExtension(PhysicalDevice candidate, string name)
    {
        uint count = 0;
        Check(vk.EnumerateDeviceExtensionProperties(candidate, (byte*)null, &count, null), "List device extensions");
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* ptr = extensions)
        {
            Check(vk.EnumerateDeviceExtensionProperties(candidate, (byte*)null, &count, ptr), "List device extensions");
            for (int i = 0; i < count; i++)
                if (SilkMarshal.PtrToString((nint)ptr[i].ExtensionName) == name)
                    return true;
        }
        return false;
    }

    private uint? FindQueue(PhysicalDevice candidate)
    {
        uint count = 0;
        vk.GetPhysicalDeviceQueueFamilyProperties(candidate, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* ptr = families)
            vk.GetPhysicalDeviceQueueFamilyProperties(candidate, &count, ptr);

        uint? fallback = null;
        for (uint i = 0; i < count; i++)
        {
            if ((families[i].QueueFlags & QueueFlags.GraphicsBit) == 0)
                continue;

            Check(surfaceApi.GetPhysicalDeviceSurfaceSupport(candidate, i, surface, out var present), "Check present support");
            if (!present)
                continue;
            if (!GpuCulling || (families[i].QueueFlags & QueueFlags.ComputeBit) != 0)
                return i;
            fallback ??= i;
        }
        return fallback;
    }

    private void CreateCommands()
    {
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = queueFamily,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit
        };
        Check(vk.CreateCommandPool(device, &pool, null, out commandPool), "Create command pool");
        var command = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        Check(vk.AllocateCommandBuffers(device, &command, out commandBuffer), "Allocate command buffer");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
        Check(vk.CreateFence(device, &fence, null, out frameFence), "Create frame fence");
        imageAvailable = CreateSemaphore();
    }

    private Semaphore CreateSemaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(vk.CreateSemaphore(device, &info, null, out var semaphore), "Create semaphore");
        return semaphore;
    }

    public int PendingMeshCount => pendingMeshes.Count;
    public Action<long>? OnVolumeMeshUploaded { get; set; }
    public Action<ChunkCoord>? OnColumnMeshUploaded { get; set; }
    public Action<LodTile>? OnLodMeshUploaded { get; set; }
    public ulong TerrainArenaLimit { get; set; } = uint.MaxValue * 16ul;

    public void SetMesh(ChunkCoord coord, Vertex[] vertices) => pendingMeshes[MeshKey.Fine(coord)] = vertices;
    public void SetSectionMesh(SectionCoord coord, Vertex[] vertices)
        => SetBoundedMesh(MeshKey.Section(coord), vertices);

    public void SetVolumeMesh(VolumeMesh mesh, Vertex[] vertices)
        => SetBoundedMesh(MeshKey.Volume(mesh), vertices);

    public void SetAoMesh(VolumeMesh mesh, VoxelGpuVertex[] vertices) => SetBoundedMesh(MeshKey.Volume(mesh), new(vertices));

    private void SetBoundedMesh(MeshKey key, TerrainMeshData vertices)
    {
        if (vertices.Length == 0 && !meshes.ContainsKey(key))
            pendingMeshes.Remove(key);
        else
            pendingMeshes[key] = vertices;
    }

    public bool HasSectionMesh(SectionCoord coord) => meshes.ContainsKey(MeshKey.Section(coord)) &&
        !pendingMeshes.ContainsKey(MeshKey.Section(coord));
    public bool HasVolumeMesh(VolumeMesh mesh) => meshes.ContainsKey(MeshKey.Volume(mesh));
    public ulong MeasureSelectedMeshBytes(LodDrawList cut)
    {
        ulong bytes = 0;
        if (cut.Volumes is { } volumes)
            foreach (var volume in volumes)
                Add(MeshKey.Volume(volume));
        foreach (var tile in cut.Tiles)
            Add(MeshKey.Coarse(tile));
        foreach (var column in cut.Chunks)
            Add(MeshKey.Fine(column));
        return bytes;

        void Add(MeshKey key)
        {
            if (meshes.TryGetValue(key, out var mesh))
                bytes += mesh.AllocationBytes;
        }
    }
    public void SetLodMesh(LodTile tile, Vertex[] vertices) => pendingMeshes[MeshKey.Coarse(tile)] = vertices;
    public int MeshCount => meshes.Count;
    public ulong MeshMemoryBytes { get; private set; }

    private void UploadPendingMeshes(ref FramePhases phases)
    {
        ulong batchVerticesLeft = 0;
        // Retire buffers first to make room when the active window moves.
        foreach (var (coord, vertices) in pendingMeshes)
        {
            batchVerticesLeft += (ulong)vertices.Length;
            if (vertices.Length == 0 && meshes.Remove(coord, out var old))
            {
                MeshMemoryBytes -= old.AllocationBytes;
                ReleaseTerrainMesh(old, ref phases);
            }
        }
        foreach (var (coord, vertices) in pendingMeshes)
        {
            if (vertices.Length == 0)
                continue;
            if (coord.VolumeId != 0) Voxelith.Benchmarks.EditChain.Current?.Mark("upload-start", VolumeBrick.At(new(coord.Origin.X, coord.SectionY, coord.Origin.Z), coord.Level));
            var replacement = SharedTerrain ? UploadToArena(vertices, batchVerticesLeft, ref phases) : UploadMesh(vertices);
            batchVerticesLeft -= (ulong)vertices.Length;
            if (meshes.TryGetValue(coord, out var old))
            {
                MeshMemoryBytes -= old.AllocationBytes;
                ReleaseTerrainMesh(old, ref phases);
            }
            meshes[coord] = replacement;
            if (coord.VolumeId != 0) Voxelith.Benchmarks.EditChain.Current?.Mark("upload-end", VolumeBrick.At(new(coord.Origin.X, coord.SectionY, coord.Origin.Z), coord.Level));
            if (coord.VolumeId != 0)
                OnVolumeMeshUploaded?.Invoke(coord.VolumeId);
            else if (coord.Level >= 0)
                OnLodMeshUploaded?.Invoke(LodTile.At(coord.Origin, coord.Level));
            else if (coord.Level == -1)
                OnColumnMeshUploaded?.Invoke(coord.Origin);
            MeshMemoryBytes += replacement.AllocationBytes;
        }
        pendingMeshes.Clear();
    }

    private void ReleaseTerrainMesh(Mesh mesh, ref FramePhases phases)
    {
        var phase = phases.Start();
        if (SharedTerrain)
            ReleaseVertices(mesh);
        else
            DestroyMesh(mesh);
        phases.BufferManagement.End(phase);
    }

    private Mesh UploadMesh(TerrainMeshData vertices)
    {
        if (vertices.Length == 0)
            return default;

        ulong size = (ulong)vertices.Length * (ulong)sizeof(Vertex);
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.VertexBufferBit,
            SharingMode = SharingMode.Exclusive
        };
        Check(vk.CreateBuffer(device, &info, null, out var buffer), "Create mesh buffer");
        DeviceMemory memory = default;
        try
        {
            vk.GetBufferMemoryRequirements(device, buffer, out var requirements);
            memory = Allocate(requirements, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            Check(vk.BindBufferMemory(device, buffer, memory, 0), "Bind mesh buffer memory");
            void* destination;
            Check(vk.MapMemory(device, memory, 0, size, 0, &destination), "Map mesh buffer");
            vertices.Write(new Span<byte>(destination, checked((int)size)), ao != null);
            vk.UnmapMemory(device, memory);
            return new Mesh(buffer, memory, (uint)vertices.Length, requirements.Size);
        }
        catch
        {
            DestroyMesh(new Mesh(buffer, memory, 0, 0));
            throw;
        }
    }

    private DeviceMemory Allocate(MemoryRequirements requirements, MemoryPropertyFlags flags) =>
        Allocate(requirements, flags, out _);

    private DeviceMemory Allocate(MemoryRequirements requirements, MemoryPropertyFlags flags,
        out MemoryPropertyFlags actualFlags, bool checkBudget = false)
    {
        var budget = new PhysicalDeviceMemoryBudgetPropertiesEXT { SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt };
        bool query = checkBudget && HasMemoryBudget;
        PhysicalDeviceMemoryProperties properties;
        if (query)
        {
            var info = new PhysicalDeviceMemoryProperties2 { SType = StructureType.PhysicalDeviceMemoryProperties2, PNext = &budget };
            vk.GetPhysicalDeviceMemoryProperties2(physicalDevice, &info);
            properties = info.MemoryProperties;
        }
        else vk.GetPhysicalDeviceMemoryProperties(physicalDevice, out properties);
        for (int i = 0; i < properties.MemoryTypeCount; i++)
        {
            if ((requirements.MemoryTypeBits & (1u << i)) == 0 ||
                (properties.MemoryTypes[i].PropertyFlags & flags) != flags ||
                properties.MemoryHeaps[(int)properties.MemoryTypes[i].HeapIndex].Size < requirements.Size)
                continue;

            int heap = (int)properties.MemoryTypes[i].HeapIndex;
            if (query && budget.HeapBudget[heap] - Math.Min(budget.HeapBudget[heap], budget.HeapUsage[heap]) < requirements.Size)
                continue;
            actualFlags = properties.MemoryTypes[i].PropertyFlags;
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = requirements.Size,
                MemoryTypeIndex = (uint)i
            };
            Check(vk.AllocateMemory(device, &allocation, null, out var memory), "Allocate GPU memory");
            if (deviceLocalAllocations != null &&
                (actualFlags & MemoryPropertyFlags.DeviceLocalBit) != 0)
            {
                deviceLocalAllocations.Add(memory, requirements.Size);
                DeviceLocalBytes += requirements.Size;
            }
            return memory;
        }
        throw new GpuMemoryUnavailableException($"No Vulkan heap for {flags} has room for {requirements.Size} bytes.");
    }

    private void FreeMemory(DeviceMemory memory)
    {
        if (deviceLocalAllocations != null && deviceLocalAllocations.Remove(memory, out ulong bytes))
            DeviceLocalBytes -= bytes;
        vk.FreeMemory(device, memory, null);
    }

    private void DestroyMesh(Mesh mesh)
    {
        if (mesh.Buffer.Handle != 0)
            vk.DestroyBuffer(device, mesh.Buffer, null);
        if (mesh.Memory.Handle != 0)
            FreeMemory(mesh.Memory);
    }

    private void OnResize(Vector2D<int> _) => resizePending = true;

    private sealed class GpuMemoryUnavailableException(string message) : InvalidOperationException(message);

    private static void Check(Result result, string operation)
    {
        if (result == Result.ErrorOutOfDeviceMemory)
            throw new GpuMemoryUnavailableException($"{operation} failed: {result}.");
        if (result != Result.Success)
            throw new InvalidOperationException($"{operation} failed: {result}.");
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        window.FramebufferResize -= OnResize;

        if (device.Handle != 0)
        {
            vk.DeviceWaitIdle(device);
            if (overlayPipeline.Handle != 0)
                vk.DestroyPipeline(device, overlayPipeline, null);
            if (overlayLayout.Handle != 0)
                vk.DestroyPipelineLayout(device, overlayLayout, null);
            DestroySwapchain();
            DestroyCullingPipeline();
            DestroyMaterialTable();
            DestroyMappedBuffer(candidates);
            DestroyMappedBuffer(vertexArena);
            DestroyMappedBuffer(migrationSource);
            DestroyMappedBuffer(retiredArena);
            DestroyMappedBuffer(overlayBuffer);
            DestroyMesh(crosshair);
            foreach (var mesh in meshes.Values)
                DestroyMesh(mesh);
            if (imageAvailable.Handle != 0)
                vk.DestroySemaphore(device, imageAvailable, null);
            if (frameFence.Handle != 0)
                vk.DestroyFence(device, frameFence, null);
            if (timestampQueries.Handle != 0)
                vk.DestroyQueryPool(device, timestampQueries, null);
            if (commandPool.Handle != 0)
                vk.DestroyCommandPool(device, commandPool, null);
            swapchainApi?.Dispose();
            vk.DestroyDevice(device, null);
        }
        if (surface.Handle != 0)
            surfaceApi.DestroySurface(instance, surface, null);
        surfaceApi?.Dispose();
        if (instance.Handle != 0)
            vk.DestroyInstance(instance, null);
        vk.Dispose();
    }
}
