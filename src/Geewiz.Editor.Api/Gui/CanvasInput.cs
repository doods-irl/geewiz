using System.Numerics;

namespace Geewiz.Editor;

/// <summary>Device-independent input over a Gui canvas.</summary>
public readonly record struct CanvasInput(bool Hovered, Vector2 MousePosition, Vector2 MouseDelta,
    bool LeftDown, bool RightDown, bool MiddleDown, float Scroll, KeyModifiers Modifiers);
