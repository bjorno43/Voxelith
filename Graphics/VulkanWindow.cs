using Silk.NET.Windowing;

namespace Voxelith.Graphics;

internal static class VulkanWindow
{
    // The parameterless Silk.NET Run extension resets the native window on return.
    // Keep it alive until the caller has disposed the input and Vulkan surface.
    public static void Run(IWindow window)
    {
        window.Initialize();
        window.Run(() =>
        {
            window.DoEvents();
            if (!window.IsClosing)
                window.DoUpdate();
            if (!window.IsClosing)
                window.DoRender();
        });
        window.DoEvents();
    }
}
