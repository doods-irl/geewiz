using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz.Vulkan;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Windowing;
using SilkKey = Silk.NET.Input.Key;

namespace Geewiz.Editor.Host;

/// <summary>
/// The editor's ImGui backend on Vulkan: the context, the window's keyboard, text and mouse fed to it as events, its display size and pixel density each frame,
/// the font atlas uploaded as a texture, and each finished frame's triangles handed to <see cref="VkInterface"/> to draw. (What Silk.NET's OpenGL ImGui
/// controller did, without OpenGL.)
/// </summary>
internal sealed class VulkanImGui : IDisposable
{
    readonly IWindow _window;
    readonly IInputContext _input;
    readonly VkInterface _ui;
    readonly nint _context;
    readonly List<char> _typed = [];
    Vector2 _scroll;
    bool _frameBegun;

    public VulkanImGui(IWindow window, IInputContext input, VkInterface ui, Action configure)
    {
        (_window, _input, _ui) = (window, input, ui);
        _context = ImGui.CreateContext();
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        configure();
        UploadFonts();

        foreach (var keyboard in input.Keyboards)
        {
            keyboard.KeyDown += (_, key, _) => Key(key, true);
            keyboard.KeyUp += (_, key, _) => Key(key, false);
            keyboard.KeyChar += (_, c) => _typed.Add(c);
        }
        foreach (var mouse in input.Mice)
        {
            mouse.MouseDown += (_, button) => Button(button, true);
            mouse.MouseUp += (_, button) => Button(button, false);
            mouse.Scroll += (_, wheel) => _scroll += new Vector2(wheel.X, wheel.Y);
        }
        SetFrameData(1f / 60);
        ImGui.NewFrame();
        _frameBegun = true;
    }

    /// <summary>Builds the font atlas and hands it to the interface renderer as a texture (again after fonts change).</summary>
    public unsafe void UploadFonts()
    {
        var io = ImGui.GetIO();
        io.Fonts.GetTexDataAsRGBA32(out nint pixels, out var width, out var height, out _);
        var bytes = new byte[width * height * 4];
        Marshal.Copy(pixels, bytes, 0, bytes.Length);
        var atlas = new Texture("ImGui fonts", width, height, bytes);
        io.Fonts.SetTexID(_ui.IdOf(atlas));
        _fonts = atlas;
        io.Fonts.ClearTexData();
    }

    Texture? _fonts;

    void SetFrameData(float delta)
    {
        var io = ImGui.GetIO();
        var size = _window.Size;
        var framebuffer = _window.FramebufferSize;
        io.DisplaySize = new Vector2(size.X, size.Y);
        if (size.X > 0 && size.Y > 0) io.DisplayFramebufferScale = new Vector2((float)framebuffer.X / size.X, (float)framebuffer.Y / size.Y);
        io.DeltaTime = Math.Max(delta, 1e-5f);
    }

    /// <summary>Finishes the frame begun before (if it wasn't drawn) and starts the next, with this frame's input.</summary>
    public void Update(float delta)
    {
        if (_frameBegun) ImGui.Render();
        SetFrameData(delta);
        var io = ImGui.GetIO();
        // The font atlas's texture stays known to the renderer while it is used.
        if (_fonts is not null) io.Fonts.SetTexID(_ui.IdOf(_fonts));
        if (_input.Mice.Count > 0)
        {
            var mouse = _input.Mice[0];
            io.AddMousePosEvent(mouse.Position.X, mouse.Position.Y);
            // A scripted pointer (--exec down/up) has no button events: pass on what it holds.
            if (mouse is DevMouse { DevWheel: not 0 } turned) io.AddMouseWheelEvent(0, turned.DevWheel);
            if (mouse is DevMouse)
                for (var b = 0; b < 3; b++)
                {
                    var held = mouse.IsButtonPressed(b switch { 0 => MouseButton.Left, 1 => MouseButton.Right, _ => MouseButton.Middle });
                    if (held != _devHeld[b]) io.AddMouseButtonEvent(b, _devHeld[b] = held);
                }
        }
        if (_scroll != Vector2.Zero)
        {
            io.AddMouseWheelEvent(_scroll.X, _scroll.Y);
            _scroll = Vector2.Zero;
        }
        foreach (var c in _typed) io.AddInputCharacter(c);
        _typed.Clear();
        _frameBegun = true;
        ImGui.NewFrame();
    }

    readonly bool[] _devHeld = new bool[3];

    static void Button(MouseButton button, bool down)
    {
        var index = button switch { MouseButton.Left => 0, MouseButton.Right => 1, MouseButton.Middle => 2, MouseButton.Button4 => 3, MouseButton.Button5 => 4, _ => -1 };
        if (index >= 0) ImGui.GetIO().AddMouseButtonEvent(index, down);
    }

    static void Key(SilkKey key, bool down)
    {
        var io = ImGui.GetIO();
        switch (key)
        {
            case SilkKey.ControlLeft or SilkKey.ControlRight: io.AddKeyEvent(ImGuiKey.ModCtrl, down); break;
            case SilkKey.ShiftLeft or SilkKey.ShiftRight: io.AddKeyEvent(ImGuiKey.ModShift, down); break;
            case SilkKey.AltLeft or SilkKey.AltRight: io.AddKeyEvent(ImGuiKey.ModAlt, down); break;
            case SilkKey.SuperLeft or SilkKey.SuperRight: io.AddKeyEvent(ImGuiKey.ModSuper, down); break;
        }
        if (ImGuiKeyOf(key) is { } mapped) io.AddKeyEvent(mapped, down);
    }

    /// <summary>The ImGui key for a window key (letters, digits, function and keypad keys run in order in both).</summary>
    internal static ImGuiKey? ImGuiKeyOf(SilkKey key)
    {
        if (key is >= SilkKey.A and <= SilkKey.Z) return ImGuiKey.A + (key - SilkKey.A);
        if (key is >= SilkKey.Number0 and <= SilkKey.Number9) return ImGuiKey._0 + (key - SilkKey.Number0);
        if (key is >= SilkKey.F1 and <= SilkKey.F12) return ImGuiKey.F1 + (key - SilkKey.F1);
        if (key is >= SilkKey.Keypad0 and <= SilkKey.Keypad9) return ImGuiKey.Keypad0 + (key - SilkKey.Keypad0);
        return key switch
        {
            SilkKey.Tab => ImGuiKey.Tab,
            SilkKey.Left => ImGuiKey.LeftArrow,
            SilkKey.Right => ImGuiKey.RightArrow,
            SilkKey.Up => ImGuiKey.UpArrow,
            SilkKey.Down => ImGuiKey.DownArrow,
            SilkKey.PageUp => ImGuiKey.PageUp,
            SilkKey.PageDown => ImGuiKey.PageDown,
            SilkKey.Home => ImGuiKey.Home,
            SilkKey.End => ImGuiKey.End,
            SilkKey.Insert => ImGuiKey.Insert,
            SilkKey.Delete => ImGuiKey.Delete,
            SilkKey.Backspace => ImGuiKey.Backspace,
            SilkKey.Space => ImGuiKey.Space,
            SilkKey.Enter => ImGuiKey.Enter,
            SilkKey.Escape => ImGuiKey.Escape,
            SilkKey.ControlLeft => ImGuiKey.LeftCtrl,
            SilkKey.ShiftLeft => ImGuiKey.LeftShift,
            SilkKey.AltLeft => ImGuiKey.LeftAlt,
            SilkKey.SuperLeft => ImGuiKey.LeftSuper,
            SilkKey.ControlRight => ImGuiKey.RightCtrl,
            SilkKey.ShiftRight => ImGuiKey.RightShift,
            SilkKey.AltRight => ImGuiKey.RightAlt,
            SilkKey.SuperRight => ImGuiKey.RightSuper,
            SilkKey.Menu => ImGuiKey.Menu,
            SilkKey.Apostrophe => ImGuiKey.Apostrophe,
            SilkKey.Comma => ImGuiKey.Comma,
            SilkKey.Minus => ImGuiKey.Minus,
            SilkKey.Period => ImGuiKey.Period,
            SilkKey.Slash => ImGuiKey.Slash,
            SilkKey.Semicolon => ImGuiKey.Semicolon,
            SilkKey.Equal => ImGuiKey.Equal,
            SilkKey.LeftBracket => ImGuiKey.LeftBracket,
            SilkKey.BackSlash => ImGuiKey.Backslash,
            SilkKey.RightBracket => ImGuiKey.RightBracket,
            SilkKey.GraveAccent => ImGuiKey.GraveAccent,
            SilkKey.CapsLock => ImGuiKey.CapsLock,
            SilkKey.ScrollLock => ImGuiKey.ScrollLock,
            SilkKey.NumLock => ImGuiKey.NumLock,
            SilkKey.PrintScreen => ImGuiKey.PrintScreen,
            SilkKey.Pause => ImGuiKey.Pause,
            SilkKey.KeypadDecimal => ImGuiKey.KeypadDecimal,
            SilkKey.KeypadDivide => ImGuiKey.KeypadDivide,
            SilkKey.KeypadMultiply => ImGuiKey.KeypadMultiply,
            SilkKey.KeypadSubtract => ImGuiKey.KeypadSubtract,
            SilkKey.KeypadAdd => ImGuiKey.KeypadAdd,
            SilkKey.KeypadEnter => ImGuiKey.KeypadEnter,
            SilkKey.KeypadEqual => ImGuiKey.KeypadEqual,
            _ => null,
        };
    }

    readonly List<VkUiDraw> _draws = [];
    byte[] _vertices = [];
    ushort[] _indices = [];

    /// <summary>Ends the frame and draws it into the window's open pass.</summary>
    public unsafe void Render(Silk.NET.Vulkan.CommandBuffer commands, int framebufferWidth, int framebufferHeight)
    {
        if (!_frameBegun) return;
        _frameBegun = false;
        ImGui.Render();
        var data = ImGui.GetDrawData();
        if (data.CmdListsCount == 0 || data.TotalVtxCount == 0) return;
        var vertexBytes = data.TotalVtxCount * VkInterface.VertexSize;
        if (_vertices.Length < vertexBytes) _vertices = new byte[vertexBytes * 2];
        if (_indices.Length < data.TotalIdxCount) _indices = new ushort[data.TotalIdxCount * 2];
        _draws.Clear();
        int vertexAt = 0, indexAt = 0;
        for (var n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            new ReadOnlySpan<byte>((void*)list.VtxBuffer.Data, list.VtxBuffer.Size * VkInterface.VertexSize).CopyTo(_vertices.AsSpan(vertexAt * VkInterface.VertexSize));
            new ReadOnlySpan<ushort>((void*)list.IdxBuffer.Data, list.IdxBuffer.Size).CopyTo(_indices.AsSpan(indexAt));
            for (var c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                if (cmd.UserCallback != 0) continue;
                _draws.Add(new VkUiDraw(cmd.TextureId, cmd.ClipRect, cmd.ElemCount, (uint)(indexAt + cmd.IdxOffset), (int)(vertexAt + cmd.VtxOffset)));
            }
            vertexAt += list.VtxBuffer.Size;
            indexAt += list.IdxBuffer.Size;
        }
        _ui.Draw(commands, _vertices.AsSpan(0, vertexBytes), _indices.AsSpan(0, indexAt), _draws, data.DisplayPos, data.DisplaySize, data.FramebufferScale,
            framebufferWidth, framebufferHeight);
    }

    public void Dispose()
    {
        ImGui.DestroyContext(_context);
    }
}
