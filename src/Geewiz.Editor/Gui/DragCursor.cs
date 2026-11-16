using System.Numerics;

namespace Geewiz.Editor.Host;

/// <summary>
/// While you drag a number to change it, the pointer is hidden and held still (the drag is read from its movement),
/// and when you let go it's exactly where you pressed.
/// </summary>
public sealed class DragCursor(Action<bool> hold, Action<Vector2> restore)
{
    Vector2 _start;

    /// <summary>The pointer is hidden and held right now.</summary>
    public bool Held { get; private set; }

    /// <summary>How far the mouse must move with the button down before it counts as a drag (a plain click types the value instead).</summary>
    public const float Threshold = 3f;

    /// <summary>
    /// Once a frame (and after each drag widget). <paramref name="dragging"/>: the widget under the press is being dragged.
    /// <paramref name="pressedAt"/>: where the button went down.
    /// </summary>
    public void Update(bool dragging, bool buttonDown, Vector2 pressedAt)
    {
        if (!Held && dragging && buttonDown)
        {
            Held = true;
            _start = pressedAt;
            hold(true);
        }
        else if (Held && !buttonDown) Release();
    }

    /// <summary>Gives the pointer back, at the spot the press began.</summary>
    public void Release()
    {
        if (!Held) return;
        Held = false;
        hold(false);
        restore(_start);
    }
}
