using Geewiz.Core;
using Geewiz.Vulkan;
using ImGuiNET;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>A picture the editor's interface can show: its id for <see cref="VkInterface"/> (0 while it has nothing drawn).</summary>
internal interface IUiTexture
{
    nint UiId { get; }
}

/// <summary>
/// The editor's graphics on Vulkan: one device (the window's), its scene renderer, and the interface renderer that shows every view's picture. Each view
/// (Game, Scene, previews, thumbnails) draws into a <see cref="VulkanRenderTexture"/> of its own.
/// </summary>
internal sealed class VulkanGraphics(VkGpu gpu, VkSceneRenderer renderer, VkInterface ui) : IGraphics
{
    public VkGpu Gpu => gpu;
    public VkSceneRenderer Renderer => renderer;
    public VkInterface Ui => ui;

    public float PixelDensity => ImGui.GetCurrentContext() != 0 ? MathF.Max(1, ImGui.GetIO().DisplayFramebufferScale.X) : 1f;

    public RenderTexture CreateRenderTexture() => new VulkanRenderTexture(this);

    /// <summary>A texture asset's id for the interface (icons, thumbnails of images).</summary>
    public nint InterfaceTextureOf(Texture texture) => ui.IdOf(texture);
}

/// <summary>
/// A view's picture: the scene renderer draws each frame into it, and the window's interface pass (later in the same queue) shows it. Keeps the view's
/// histories (clouds, temporal resolve, close-range light, reflections) from frame to frame.
/// </summary>
internal sealed class VulkanRenderTexture(VulkanGraphics graphics) : RenderTexture, IUiTexture
{
    VkTarget? _target;
    bool _drawn, _disposed;
    readonly CloudFrameState _history = new();
    readonly TemporalHistory _temporal = new();
    readonly ScreenLightState _screenLight = new();
    readonly ReflectionState _reflections = new();
    readonly MotionState _motion = new();
    readonly ObjectMotion _objects = new();
    int _width, _height;

    public override int Width => _width;
    public override int Height => _height;

    public nint UiId => _target is { } target && _drawn ? graphics.Ui.IdOf(target, Sharp) : 0;

    /// <summary>The last frame's draws (what was recorded and what was kept).</summary>
    public int LastDraws { get; private set; }

    /// <summary>The picture as drawn: RGBA, 8 bits each, top row first.</summary>
    public byte[]? ReadPixels() => _target is { } target && _drawn ? graphics.Renderer.ReadBack(target) : null;

    public override void Render(int width, int height, Action<IRenderContext> draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width != _width || height != _height) Allocate(width, height);
        _temporal.Begin();
        // Draw copies the used prefixes into Vulkan frame storage before returning.
        using var scratch = new VulkanContext.InstanceScratch();
        var context = new VulkanContext(width, height, graphics.Renderer, _history, _temporal, _screenLight, _reflections, _motion, _objects) { Scratch = scratch };
        using (Profiler.Scope("Vulkan: Record the scene")) draw(context);
        Profiler.Counter("Vulkan: uniform templates made", context.TemplatesMade);
        Profiler.Counter("Vulkan: uniform templates reused", context.TemplatesReused);
        VkFrame frame;
        using (Profiler.Scope("Vulkan: Frame")) frame = context.Frame();
        LastDraws = frame.Draws.Count + frame.Materials.Count;
        using (Profiler.Scope("Vulkan: Draw")) graphics.Renderer.Draw(_target!, frame);
        _drawn = true;
    }

    void Allocate(int width, int height)
    {
        Release();
        (_width, _height) = (width, height);
        _target = graphics.Renderer.CreateTarget(width, height);
    }

    void Release()
    {
        if (_target is not { } target) return;
        graphics.Ui.Retire(target);
        (_target, _drawn) = (null, false);
        _history.Valid = _history.Drawn = false;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        graphics.Renderer.ForgetHistory(_history);
    }
}
