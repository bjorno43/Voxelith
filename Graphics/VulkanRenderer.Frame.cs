using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;
using Voxelith.World;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private SwapchainKHR swapchain;
    private Image[] images = [];
    private ImageView[] colorViews = [];
    private Semaphore[] renderFinished = [];
    private Extent2D extent;
    private Image depthImage;
    private DeviceMemory depthMemory;
    private ImageView depthView;
    private Format depthFormat;
    private readonly bool enableDepthProbe;
    private MappedBuffer depthProbe;
    private bool copyDepth;
    private readonly bool enableColorProbe;
    private MappedBuffer colorProbe;
    internal bool ProbeColor { get; set; }
    private PipelineLayout layout;
    private Pipeline pipeline;
    private readonly bool interactivePresentation;
    private bool vsync;
    private PresentModeKHR? loggedPresentMode;
    public bool UncappedPresentAvailable { get; private set; } = true;

    public void SetVSync(bool enabled)
    {
        if (vsync == enabled)
            return;
        vsync = enabled;
        resizePending = true;
    }

    public float AspectRatio => (float)Math.Max(1, window.FramebufferSize.X) / Math.Max(1, window.FramebufferSize.Y);

    private void CreateSwapchain()
    {
        Check(surfaceApi.GetPhysicalDeviceSurfaceCapabilities(physicalDevice, surface, out var capabilities), "Read surface capabilities");
        uint count = 0;
        Check(surfaceApi.GetPhysicalDeviceSurfaceFormats(physicalDevice, surface, &count, null), "List surface formats");
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* ptr = formats)
            Check(surfaceApi.GetPhysicalDeviceSurfaceFormats(physicalDevice, surface, &count, ptr), "List surface formats");
        if (formats.Length == 0)
            throw new InvalidOperationException("The surface has no compatible formats.");

        var format = formats.FirstOrDefault(it => it.Format == Format.B8G8R8A8Srgb && it.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr);
        if (format.Format == Format.Undefined)
            format = formats.FirstOrDefault(it => it.Format == Format.R8G8B8A8Srgb && it.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr);
        if (format.Format == Format.Undefined)
            format = formats[0];
        if (format.Format == Format.Undefined)
            format.Format = Format.B8G8R8A8Srgb;
        if (textured && (format.ColorSpace != ColorSpaceKHR.SpaceSrgbNonlinearKhr ||
            format.Format is not (Format.B8G8R8A8Srgb or Format.R8G8B8A8Srgb)))
            throw new NotSupportedException("Opaque terrain textures require an sRGB surface. Use --textures off on this display.");

        extent = capabilities.CurrentExtent;
        if (extent.Width == uint.MaxValue)
        {
            var size = window.FramebufferSize;
            extent = new Extent2D(
                Math.Clamp((uint)size.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp((uint)size.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        }

        uint imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount != 0)
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
        var alphaModes = capabilities.SupportedCompositeAlpha;
        var alpha = (CompositeAlphaFlagsKHR)(1u << BitOperations.TrailingZeroCount((uint)alphaModes));
        PresentMode = measure || (interactivePresentation && !vsync)
            ? SelectUncappedPresentMode() : PresentModeKHR.FifoKhr;
        if (enableColorProbe && ((capabilities.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) == 0 ||
            format.Format is not (Format.B8G8R8A8Srgb or Format.R8G8B8A8Srgb)))
            throw new NotSupportedException("Material readback requires a transferable sRGB swapchain.");
        var info = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = surface,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit | (enableColorProbe ? ImageUsageFlags.TransferSrcBit : 0),
            ImageSharingMode = SharingMode.Exclusive,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = PresentMode,
            Clipped = true
        };
        Check(swapchainApi.CreateSwapchain(device, &info, null, out swapchain), "Create swapchain");

        count = 0;
        Check(swapchainApi.GetSwapchainImages(device, swapchain, &count, null), "List swapchain images");
        images = new Image[count];
        fixed (Image* ptr = images)
            Check(swapchainApi.GetSwapchainImages(device, swapchain, &count, ptr), "List swapchain images");

        colorViews = new ImageView[count];
        renderFinished = new Semaphore[count];
        for (int i = 0; i < count; i++)
        {
            colorViews[i] = CreateImageView(images[i], format.Format, ImageAspectFlags.ColorBit);
            // Presentation can outlive the frame fence. Reacquiring the image makes its semaphore reusable.
            renderFinished[i] = CreateSemaphore();
        }

        if (enableColorProbe) colorProbe = CreateMappedBuffer((ulong)extent.Width * extent.Height * 4, BufferUsageFlags.TransferDstBit);
        CreateDepthImage();
        CreatePipeline(format.Format);
        swapchainColorFormat = format.Format;
        if (prewarmOverlay)
            PrepareOverlayResources();
        if (interactivePresentation && PresentMode != loggedPresentMode)
        {
            Console.WriteLine($"Vulkan present mode: {PresentMode}");
            loggedPresentMode = PresentMode;
        }
    }

    private PresentModeKHR SelectUncappedPresentMode()
    {
        uint count = 0;
        Check(surfaceApi.GetPhysicalDeviceSurfacePresentModes(physicalDevice, surface, &count, null), "List present modes");
        var modes = new PresentModeKHR[count];
        fixed (PresentModeKHR* ptr = modes)
            Check(surfaceApi.GetPhysicalDeviceSurfacePresentModes(physicalDevice, surface, &count, ptr), "List present modes");
        UncappedPresentAvailable = true;
        if (Array.IndexOf(modes, PresentModeKHR.ImmediateKhr, 0, (int)count) >= 0)
            return PresentModeKHR.ImmediateKhr;
        if (!measure && Array.IndexOf(modes, PresentModeKHR.MailboxKhr, 0, (int)count) >= 0)
            return PresentModeKHR.MailboxKhr;
        if (measure)
            throw new NotSupportedException("Uncapped benchmark requires VK_PRESENT_MODE_IMMEDIATE_KHR on this surface.");
        UncappedPresentAvailable = false;
        Console.Error.WriteLine("Uncapped presentation is unavailable on this surface. Using FIFO.");
        return PresentModeKHR.FifoKhr;
    }

    private void CreateDepthImage()
    {
        Format[] candidates = enableDepthProbe ? [Format.D32Sfloat] : [Format.D32Sfloat, Format.D16Unorm];
        var features = FormatFeatureFlags.DepthStencilAttachmentBit |
            (enableDepthProbe ? FormatFeatureFlags.TransferSrcBit : 0);
        depthFormat = candidates.First(candidate =>
        {
            vk.GetPhysicalDeviceFormatProperties(physicalDevice, candidate, out var properties);
            return (properties.OptimalTilingFeatures & features) == features;
        });
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = depthFormat,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit | (enableDepthProbe ? ImageUsageFlags.TransferSrcBit : 0),
            SharingMode = SharingMode.Exclusive
        };
        Check(vk.CreateImage(device, &info, null, out depthImage), "Create depth image");
        vk.GetImageMemoryRequirements(device, depthImage, out var requirements);
        depthMemory = Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit);
        Check(vk.BindImageMemory(device, depthImage, depthMemory, 0), "Bind depth image memory");
        depthView = CreateImageView(depthImage, depthFormat, ImageAspectFlags.DepthBit);
        if (enableDepthProbe)
            depthProbe = CreateMappedBuffer((ulong)extent.Width * extent.Height * sizeof(float), BufferUsageFlags.TransferDstBit);
    }

    private ImageView CreateImageView(Image image, Format format, ImageAspectFlags aspect)
    {
        var info = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1)
        };
        Check(vk.CreateImageView(device, &info, null, out var view), "Create image view");
        return view;
    }

    public bool Draw(Matrix4x4 viewProjection, out DrawTiming timing, LodDrawList? terrainCut = null,
        OverlayCanvas? overlay = null, bool profile = false)
    {
        FramePhases phases = default;
        return Draw(viewProjection, out timing, terrainCut, overlay, profile, ref phases);
    }

    public bool Draw(Matrix4x4 viewProjection, out DrawTiming timing, LodDrawList? terrainCut,
        OverlayCanvas? overlay, bool profile, ref FramePhases phases)
    {
        timing = default;
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return false;
        if (resizePending)
        {
            var resize = phases.Start();
            Check(vk.DeviceWaitIdle(device), "Wait for resize");
            DestroySwapchain();
            CreateSwapchain();
            resizePending = false;
            phases.Swapchain.End(resize);
        }

        var fence = frameFence;
        bool timed = measure || profile;
        long start = timed ? Stopwatch.GetTimestamp() : 0;
        Check(vk.WaitForFences(device, 1, &fence, true, ulong.MaxValue), "Wait for previous frame");
        long fenceEnd = timed ? Stopwatch.GetTimestamp() : 0;
        var phase = phases.Start();
        VerifyCulling();
        if (profile && GpuCulling)
            ReadProfileCulling();
        else
            pendingProfileCandidates = 0;
        double? previousGpu = ReadGpuTime();
        if (arenaTimestampPending)
        {
            phases.PreviousArenaGpuMs = ReadTimestampPair(2);
            phases.PreviousArenaFenceMs = timed ? Stopwatch.GetElapsedTime(start, fenceEnd).TotalMilliseconds : null;
            arenaTimestampPending = false;
        }
        phases.MetricsReadback.End(phase);
        long uploadStart = timed ? Stopwatch.GetTimestamp() : 0;
        // The fence covers the copy and every draw that could still read its source.
        RetireArena(ref phases);
        int uploadedMeshes = 0;
        phase = phases.Start();
        if (migrationPrefix == 0)
        {
            uploadedMeshes = pendingMeshes.Count;
            UploadPendingMeshes(ref phases);
        }
        phases.MeshUpload.End(phase);
        if (overlay != null)
        {
            phase = phases.Start();
            PrepareOverlay(overlay);
            phases.OverlayPrepare.End(phase);
        }
        if (lighting != null) UploadLights();
        if (lighting is { Enabled: true, SunStudy: { } daylight }) PrepareSun(daylight);
        long uploadEnd = timed ? Stopwatch.GetTimestamp() : 0;

        uint imageIndex = 0;
        var acquired = swapchainApi.AcquireNextImage(device, swapchain, ulong.MaxValue, imageAvailable, default, &imageIndex);
        if (acquired == Result.ErrorOutOfDateKhr)
        {
            resizePending = true;
            return false;
        }
        if (acquired != Result.SuboptimalKhr)
            Check(acquired, "Acquire swapchain image");
        long acquireEnd = timed ? Stopwatch.GetTimestamp() : 0;

        phase = phases.Start();
        var terrainTiming = Record(imageIndex, viewProjection, terrainCut, overlay, profile, timed, ref phases);
        phases.Record.End(phase);
        phase = phases.Start();
        Check(vk.ResetFences(device, 1, &fence), "Reset frame fence");

        var wait = imageAvailable;
        var signal = renderFinished[imageIndex];
        var command = commandBuffer;
        var waitStage = PipelineStageFlags.ColorAttachmentOutputBit;
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &wait,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &command,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &signal
        };
        Check(vk.QueueSubmit(queue, 1, &submit, fence), "Submit frame");
        if (migrationPrefix != 0)
        {
            retiredArena = migrationSource;
            retiredPrefix = migrationPrefix;
            migrationSource = default;
            migrationPrefix = 0;
            arenaTimestampPending = timed && timestampQueries.Handle != 0;
        }
        phases.Submit.End(phase);
        if (TerrainMode == TerrainRenderMode.Verify)
            verificationCount = terrainTiming.Candidates;
        if (profile && GpuCulling)
            pendingProfileCandidates = terrainTiming.Candidates;
        timestampPending = timed && timestampQueries.Handle != 0;
        long submitEnd = timed ? Stopwatch.GetTimestamp() : 0;

        var chain = swapchain;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &signal,
            SwapchainCount = 1,
            PSwapchains = &chain,
            PImageIndices = &imageIndex
        };
        var presented = swapchainApi.QueuePresent(queue, &present);
        if (timed)
        {
            long presentEnd = Stopwatch.GetTimestamp();
            timing = new DrawTiming(
                Stopwatch.GetElapsedTime(start, fenceEnd).TotalMilliseconds,
                Stopwatch.GetElapsedTime(uploadStart, uploadEnd).TotalMilliseconds, uploadedMeshes,
                Stopwatch.GetElapsedTime(uploadEnd, acquireEnd).TotalMilliseconds,
                Stopwatch.GetElapsedTime(acquireEnd, submitEnd).TotalMilliseconds,
                Stopwatch.GetElapsedTime(submitEnd, presentEnd).TotalMilliseconds, previousGpu, terrainTiming);
        }
        if (presented is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr)
            resizePending = true;
        else
            Check(presented, "Present frame");
        if (acquired == Result.SuboptimalKhr)
            resizePending = true;

        return presented != Result.ErrorOutOfDateKhr;
    }

    private TerrainTiming Record(uint imageIndex, Matrix4x4 viewProjection, LodDrawList? terrainCut,
        OverlayCanvas? overlay, bool profile, bool timed, ref FramePhases phases)
    {
        Check(vk.ResetCommandBuffer(commandBuffer, 0), "Reset frame commands");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Check(vk.BeginCommandBuffer(commandBuffer, &begin), "Begin frame commands");
        if (timed && timestampQueries.Handle != 0)
        {
            vk.CmdResetQueryPool(commandBuffer, timestampQueries, 0, TimestampCount);
            vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.TopOfPipeBit, timestampQueries, 0);
        }
        RecordArenaTransfer(timed, ref phases);
        double terrainCpu = 0;
        if (SharedTerrain)
        {
            long prepareStart = measure ? Stopwatch.GetTimestamp() : 0;
            candidateCount = 0;
            if (terrainCut is { } sharedCut)
                PrepareTerrain(sharedCut, viewProjection, ref phases);
            if (GpuCulling && candidateCount > 0)
                RecordCulling(profile);
            if (measure)
                terrainCpu = Stopwatch.GetElapsedTime(prepareStart).TotalMilliseconds;
        }
        if (shadowImage.Handle != 0 && lighting?.Shadows is { } shadows) RecordShadows(shadows, timed);
        if (sunImage.Handle != 0 && lighting!.Enabled) RecordSun(lighting.SunStudy!, timed);
        Transition(images[imageIndex], ImageAspectFlags.ColorBit, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.ColorAttachmentOutputBit, 0, AccessFlags.ColorAttachmentWriteBit);
        Transition(depthImage, ImageAspectFlags.DepthBit, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            0, AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit);

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = colorViews[imageIndex],
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = lighting is { Enabled: true, SunStudy: { } sky } ? new ClearColorValue(sky.Sky.X, sky.Sky.Y, sky.Sky.Z, 1f) : new ClearColorValue(.30f, .54f, .77f, 1f) }
        };
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depthView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = copyDepth ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1, 0) }
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
            PDepthAttachment = &depth
        };
        vk.CmdBeginRendering(commandBuffer, &rendering);
        var terrainPipeline = pipeline;
        if (lighting?.Enabled == true)
            terrainPipeline = lighting.UseTiles ? tilePipeline : lighting.Shadows?.Enabled == true ? shadowLightPipeline : lightPipeline;
        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Graphics, terrainPipeline);
        var table = materialSet;
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Graphics, layout, 0, 1, &table, 0, null);
        var viewport = new Viewport(0, 0, extent.Width, extent.Height, 0, 1);
        var scissor = new Rect2D(default, extent);
        vk.CmdSetViewport(commandBuffer, 0, 1, &viewport);
        vk.CmdSetScissor(commandBuffer, 0, 1, &scissor);
        // GLSL reads the row-major System.Numerics matrix as its column-major transpose.
        vk.CmdPushConstants(commandBuffer, layout, DrawStages, 0, (uint)sizeof(Matrix4x4), &viewProjection);

        if (ao != null)
        {
            var eye = new Cell((int)MathF.Floor(AoEye.X), (int)MathF.Floor(AoEye.Y), (int)MathF.Floor(AoEye.Z));
            int* origin = stackalloc int[4] { eye.X, eye.Y, eye.Z, AoRadius };
            var fraction = new Vector4(AoEye - eye.Position, AoStrength);
            vk.CmdPushConstants(commandBuffer, layout, DrawStages, 80, 16, origin);
            vk.CmdPushConstants(commandBuffer, layout, DrawStages, 96, 16, &fraction);
        }
        long drawStart = measure ? Stopwatch.GetTimestamp() : 0;
        uint drawCalls = 0;
        uint? cpuVisible = null;
        if (profile && !GpuCulling)
            ProfileSubmission = default;
        if (SharedTerrain)
        {
            if (candidateCount > 0)
            {
                BindTerrainVertices(vertexArena.Buffer);
                if (GpuCulling)
                {
                    drawCalls = DrawTerrainIndirect();
                }
                else
                {
                    drawCalls = DrawTerrainDirect(profile);
                    cpuVisible = drawCalls;
                }
            }
        }
        else if (terrainCut is { } cut)
        {
            if (cut.Volumes is { } volumes)
                foreach (var volume in volumes)
                    if (meshes.TryGetValue(MeshKey.Volume(volume), out var volumeMesh))
                        DrawMesh(volumeMesh, volume.Brick.Origin);
            if (cut.Sections is { } sections)
                foreach (var section in sections)
                    if (meshes.TryGetValue(MeshKey.Section(section), out var sectionMesh))
                        DrawMesh(sectionMesh, section.Origin);
            foreach (var coord in cut.Chunks)
                if (meshes.TryGetValue(MeshKey.Fine(coord), out var mesh))
                    DrawMesh(mesh, coord.Origin);
            foreach (var tile in cut.Tiles)
                if (meshes.TryGetValue(MeshKey.Coarse(tile), out var mesh))
                    DrawMesh(mesh, tile.Origin);
        }
        else
        {
            foreach (var (key, mesh) in meshes)
                DrawMesh(mesh, key.Position);
        }
        if (measure)
            terrainCpu += Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds;

        if (crosshair.VertexCount != 0)
        {
            var pixelToClip = Matrix4x4.CreateScale(2f / extent.Width, 2f / extent.Height, 1);
            vk.CmdPushConstants(commandBuffer, layout, DrawStages, 0, (uint)sizeof(Matrix4x4), &pixelToClip);
            if (SharedTerrain)
            {
                BindTerrainVertices(crosshair.Buffer);
                vk.CmdDraw(commandBuffer, crosshair.VertexCount, 1, 0, 0);
            }
            else
                DrawMesh(crosshair, default);
        }

        if (overlay != null)
        {
            var phase = phases.Start();
            DrawOverlay(overlay);
            phases.OverlayRecord.End(phase);
        }
        vk.CmdEndRendering(commandBuffer);
        if (copyDepth)
        {
            RecordDepthCopy();
            copyDepth = false;
        }
        if (ProbeColor)
        {
            if (!enableColorProbe) throw new InvalidOperationException("Color probe was not enabled.");
            ProbeColor = false;
            Transition(images[imageIndex], ImageAspectFlags.ColorBit, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
                PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.TransferBit, AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit);
            CopyImageToProbe(images[imageIndex], ImageAspectFlags.ColorBit, colorProbe);
            Transition(images[imageIndex], ImageAspectFlags.ColorBit, ImageLayout.TransferSrcOptimal, ImageLayout.PresentSrcKhr,
                PipelineStageFlags.TransferBit, PipelineStageFlags.BottomOfPipeBit, AccessFlags.TransferReadBit, 0);
        }
        else
            Transition(images[imageIndex], ImageAspectFlags.ColorBit, ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr,
            PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.BottomOfPipeBit, AccessFlags.ColorAttachmentWriteBit, 0);
        if (timed && timestampQueries.Handle != 0)
            vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.BottomOfPipeBit, timestampQueries, 1);
        Check(vk.EndCommandBuffer(commandBuffer), "End frame commands");
        return new TerrainTiming(candidateCount, drawCalls, cpuVisible, terrainCpu);
    }

    private void DrawMesh(Mesh mesh, Cell origin)
    {
        vk.CmdPushConstants(commandBuffer, layout, DrawStages, (uint)sizeof(Matrix4x4), (uint)sizeof(Cell), &origin);
        var buffer = mesh.Buffer;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(commandBuffer, 0, 1, &buffer, &offset);
        vk.CmdDraw(commandBuffer, mesh.VertexCount, 1, 0, 0);
    }

    public void ProbeNextFrameDepth()
    {
        if (!enableDepthProbe)
            throw new InvalidOperationException("The renderer has no depth probe.");
        copyDepth = true;
    }

    // Call after Draw successfully submitted the requested frame.
    public float[] ReadFrameDepth()
    {
        if (depthProbe.Address == 0)
            throw new InvalidOperationException("The depth probe is unavailable.");
        var fence = frameFence;
        Check(vk.WaitForFences(device, 1, &fence, true, ulong.MaxValue), "Wait for depth readback");
        return new ReadOnlySpan<float>((void*)depthProbe.Address, checked((int)(extent.Width * extent.Height))).ToArray();
    }

    private void RecordDepthCopy()
    {
        Transition(depthImage, ImageAspectFlags.DepthBit, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit, PipelineStageFlags.TransferBit,
            AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.TransferReadBit);
        CopyImageToProbe(depthImage, ImageAspectFlags.DepthBit, depthProbe);
    }

    internal byte[] ReadFrameColor()
    {
        if (colorProbe.Address == 0) throw new InvalidOperationException("No color probe.");
        var fence = frameFence;
        Check(vk.WaitForFences(device, 1, &fence, true, ulong.MaxValue), "Wait for color readback");
        var rgba = new ReadOnlySpan<byte>((void*)colorProbe.Address, checked((int)colorProbe.Bytes)).ToArray();
        if (swapchainColorFormat == Format.B8G8R8A8Srgb)
            for (int i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        return rgba;
    }

    private void CopyImageToProbe(Image image, ImageAspectFlags aspect, MappedBuffer probe)
    {
        var region = new BufferImageCopy
        {
            ImageSubresource = new(aspect, 0, 0, 1),
            ImageExtent = new(extent.Width, extent.Height, 1)
        };
        vk.CmdCopyImageToBuffer(commandBuffer, image, ImageLayout.TransferSrcOptimal, probe.Buffer, 1, &region);
        var barrier = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.HostReadBit
        };
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.HostBit, 0, 1, &barrier, 0, null, 0, null);
    }

    private void Transition(Image image, ImageAspectFlags aspect, ImageLayout oldLayout, ImageLayout newLayout,
        PipelineStageFlags sourceStage, PipelineStageFlags destinationStage, AccessFlags sourceAccess, AccessFlags destinationAccess, uint levels = 1, uint layers = 1)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = sourceAccess,
            DstAccessMask = destinationAccess,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(aspect, 0, levels, 0, layers)
        };
        vk.CmdPipelineBarrier(commandBuffer, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private void DestroySwapchain()
    {
        if (sunDepth.Handle != 0) vk.DestroyPipeline(device, sunDepth, null);
        sunDepth = default;
        DestroyShadowPipelines();
        if (tilePipeline.Handle != 0) vk.DestroyPipeline(device, tilePipeline, null);
        tilePipeline = default;
        if (lightPipeline.Handle != 0) vk.DestroyPipeline(device, lightPipeline, null);
        lightPipeline = default;
        if (pipeline.Handle != 0)
            vk.DestroyPipeline(device, pipeline, null);
        if (layout.Handle != 0)
            vk.DestroyPipelineLayout(device, layout, null);
        if (depthView.Handle != 0)
            vk.DestroyImageView(device, depthView, null);
        DestroyMappedBuffer(colorProbe);
        colorProbe = default;
        DestroyMappedBuffer(depthProbe);
        depthProbe = default;
        if (depthImage.Handle != 0)
            vk.DestroyImage(device, depthImage, null);
        if (depthMemory.Handle != 0)
            FreeMemory(depthMemory);

        foreach (var view in colorViews)
            if (view.Handle != 0)
                vk.DestroyImageView(device, view, null);
        foreach (var semaphore in renderFinished)
            if (semaphore.Handle != 0)
                vk.DestroySemaphore(device, semaphore, null);
        if (swapchain.Handle != 0)
            swapchainApi.DestroySwapchain(device, swapchain, null);

        pipeline = default;
        layout = default;
        depthView = default;
        depthImage = default;
        depthMemory = default;
        swapchain = default;
        images = [];
        colorViews = [];
        renderFinished = [];
    }
}
