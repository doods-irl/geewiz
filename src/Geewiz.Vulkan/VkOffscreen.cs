namespace Geewiz.Vulkan;

/// <summary>
/// Vulkan drawing with no window (milestone M0 in docs/vulkan-backend.md): a device, a <see cref="VkSceneRenderer"/>, and a target that is read back. For tests and
/// comparing with the OpenGL renderer.
/// </summary>
public sealed class VkOffscreen : IDisposable
{
    readonly VkGpu _gpu;
    readonly VkSceneRenderer _renderer;
    VkTarget? _target;

    VkOffscreen(VkGpu gpu)
    {
        _gpu = gpu;
        _renderer = new VkSceneRenderer(gpu);
    }

    /// <summary>The graphics card (or software device) it draws with.</summary>
    public string DeviceName => _gpu.DeviceName;

    /// <summary>A Vulkan device to draw with, or null (with why) when there is none to be had (see <see cref="VkGpu.TryCreate"/>).</summary>
    public static VkOffscreen? TryCreate(out string? why, string? preferred = null)
    {
        if (VkGpu.TryCreate(out why, preferred) is not { } gpu) return null;
        try { return new VkOffscreen(gpu); }
        catch (InvalidOperationException e)
        {
            gpu.Dispose();
            why = e.Message;
            return null;
        }
    }

    /// <summary>Draws a frame into a picture <paramref name="width"/> × <paramref name="height"/> and reads it back: RGBA, 8 bits each (sRGB), top row first.</summary>
    public byte[] Render(VkFrame frame, int width, int height)
    {
        if (_target is not { } t || t.Width != width || t.Height != height)
        {
            _target?.Dispose();
            _target = _renderer.CreateTarget(width, height);
        }
        _renderer.Draw(_target, frame);
        return _renderer.ReadBack(_target);
    }

    public void Dispose()
    {
        _target?.Dispose();
        _renderer.Dispose();
        _gpu.Dispose();
    }
}
