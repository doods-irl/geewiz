using System.Numerics;

namespace Geewiz;

/// <summary>The game's screen: its size in pixels (as shown in the Game view, or the built game's window).</summary>
public static class Screen
{
    // Per thread (the editor's main thread; tests run side by side). 0 means "not set yet": 1920 × 1080.
    [ThreadStatic] static int _width, _height;
    [ThreadStatic] static Vector2 _origin, _display; // where the game is drawn in the editor window (logical pixels)

    public static int Width => _width > 0 ? _width : 1920;
    public static int Height => _height > 0 ? _height : 1080;
    public static Vector2 Size => new(Width, Height);
    static Vector2 Display => _display.X > 0 ? _display : Size;

    /// <summary>Called by the editor's Game view each frame: where the game is drawn and how many pixels it has.</summary>
    public static void SetGameView(Vector2 windowOrigin, Vector2 displaySize, Vector2 pixels)
    {
        (_origin, _display) = (windowOrigin, Vector2.Max(displaySize, Vector2.One));
        (_width, _height) = ((int)MathF.Max(1, pixels.X), (int)MathF.Max(1, pixels.Y));
    }

    /// <summary>Where the game is drawn in the window, in its logical pixels.</summary>
    public static (Vector2 Origin, Vector2 Size) View => (_origin, Display);

    /// <summary>Turns movement in the editor window into game pixels.</summary>
    public static Vector2 FromWindowDelta(Vector2 delta) => delta * Size / Display;

    /// <summary>A position in the editor window as game pixels (from the game's top-left), and whether it's over the game.</summary>
    public static (Vector2 Point, bool Inside) FromWindow(Vector2 window)
    {
        var point = (window - _origin) * Size / Display;
        return (point, point.X >= 0 && point.Y >= 0 && point.X < Width && point.Y < Height);
    }
}

/// <summary>The mouse pointer: hide it, or lock it to the game for mouse-look (Escape lets go while playing in the editor).</summary>
public static class Cursor
{
    public static bool Visible { get; set; } = true;

    /// <summary>Locked: hidden and held in place; <see cref="Input.MouseDelta"/> still reports movement.</summary>
    public static bool Locked { get; set; }

    public static void Reset() => (Visible, Locked) = (true, false);
}

/// <summary>
/// Sends scripts the mouse events Unity has, for objects with colliders under the mouse (seen from the main
/// camera): OnMouseEnter, OnMouseOver (every frame), OnMouseExit, OnMouseDown, OnMouseDrag (every frame while
/// held), OnMouseUp, and OnMouseUpAsButton / OnMouseClick (released over the same object). UI under the mouse blocks them.
/// </summary>
internal sealed class MouseEvents
{
    Entity? _hovered, _pressed;

    public void Update()
    {
        Entity? hit = null;
        if (Input.MouseOverGame && !Input.PointerOverUI && Physics.MouseRaycast(out var rayHit, hitTriggers: true)) hit = rayHit.Entity;

        if (hit != _hovered)
        {
            if (_hovered is { } left) ScriptRunner.Send(left, "OnMouseExit");
            if (hit is not null) ScriptRunner.Send(hit, "OnMouseEnter");
            _hovered = hit;
        }
        if (_hovered is { } over) ScriptRunner.Send(over, "OnMouseOver");

        if (Input.MousePressed(0) && _hovered is { } pressed)
        {
            _pressed = pressed;
            ScriptRunner.Send(pressed, "OnMouseDown");
        }
        else if (Input.MouseDown(0) && _pressed is { } dragged) ScriptRunner.Send(dragged, "OnMouseDrag");

        if (Input.MouseReleased(0) && _pressed is { } released)
        {
            ScriptRunner.Send(released, "OnMouseUp");
            if (released == _hovered)
            {
                ScriptRunner.Send(released, "OnMouseUpAsButton");
                ScriptRunner.Send(released, "OnMouseClick");
            }
            _pressed = null;
        }
    }
}
