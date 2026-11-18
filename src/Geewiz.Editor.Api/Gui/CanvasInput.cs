using System.Numerics;

namespace Geewiz.Editor;

/// <summary>Keys a canvas understands while the pointer is over it (so a node editor can delete, select all, frame).</summary>
[Flags]
public enum CanvasKeys
{
    None = 0,
    /// <summary>Delete or Backspace.</summary>
    Delete = 1,
    /// <summary>Cmd/Ctrl+A.</summary>
    SelectAll = 2,
    /// <summary>F: show the selection (or everything).</summary>
    Frame = 4,
    /// <summary>Escape.</summary>
    Cancel = 8,
}

/// <summary>
/// Device-independent input over a Gui canvas: where the pointer is (from the canvas's top-left), which buttons are down and
/// which just changed, the wheel, held modifiers and the few keys a diagram uses.
/// </summary>
public readonly record struct CanvasInput(bool Hovered, Vector2 MousePosition, Vector2 MouseDelta,
    bool LeftDown, bool RightDown, bool MiddleDown, float Scroll, KeyModifiers Modifiers)
{
    /// <summary>Sideways wheel or trackpad scroll.</summary>
    public float ScrollH { get; init; }

    /// <summary>The button went down over the canvas this frame.</summary>
    public bool LeftPressed { get; init; }

    /// <summary>The button that went down over the canvas was let go this frame (wherever the pointer is now).</summary>
    public bool LeftReleased { get; init; }
    public bool RightPressed { get; init; }
    public bool RightReleased { get; init; }
    public bool LeftDoubleClicked { get; init; }

    /// <summary>Space is held (a way to pan with the left button).</summary>
    public bool SpaceHeld { get; init; }

    public CanvasKeys Keys { get; init; }
}
