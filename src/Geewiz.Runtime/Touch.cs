using System.Numerics;

namespace Geewiz;

/// <summary>Where a finger is in its life: it touched down, moved, held still, lifted, or was taken away (the game lost focus).</summary>
public enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }

/// <summary>A finger on the screen, as a device reports it each frame: which finger (stable while it's down) and where, in game pixels.</summary>
public readonly record struct TouchContact(int Id, Vector2 Position);

/// <summary>
/// One finger: which (<see cref="Id"/>, the same from touching down to lifting), where it is and started (game pixels, top-left is 0,0, y down), how far it
/// moved this frame, what it's doing, and for how long it's been down. A lifted finger is reported once more, as <see cref="TouchPhase.Ended"/>.
/// </summary>
public readonly record struct Touch(int Id, Vector2 Position, Vector2 StartPosition, Vector2 Delta, TouchPhase Phase, float Duration)
{
    /// <summary>Still on the screen (began, moved or held).</summary>
    public bool IsDown => Phase is TouchPhase.Began or TouchPhase.Moved or TouchPhase.Stationary;
}

/// <summary>Which way a <see cref="Swipe"/> went (screen up is up).</summary>
public enum SwipeDirection { Left, Right, Up, Down }

/// <summary>A quick flick: where it started and ended, its main direction, and its speed (game pixels a second).</summary>
public readonly record struct Swipe(Vector2 Start, Vector2 End, SwipeDirection Direction, float Speed)
{
    public Vector2 Vector => End - Start;
}

/// <summary>Keeps each finger's story from frame to frame (Input.Update feeds it the contacts).</summary>
internal sealed class TouchTracker
{
    readonly Dictionary<int, (Vector2 Start, Vector2 Last, float Since)> _down = [];
    readonly List<Touch> _touches = [];
    public IReadOnlyList<Touch> Touches => _touches;

    public void Update(IReadOnlyList<TouchContact> contacts, float now, bool cancel = false)
    {
        _touches.Clear();
        var seen = new HashSet<int>();
        if (!cancel)
            foreach (var c in contacts)
            {
                if (!seen.Add(c.Id)) continue;
                if (_down.TryGetValue(c.Id, out var known))
                {
                    var delta = c.Position - known.Last;
                    _touches.Add(new Touch(c.Id, c.Position, known.Start, delta, delta.LengthSquared() > 0 ? TouchPhase.Moved : TouchPhase.Stationary, now - known.Since));
                    _down[c.Id] = (known.Start, c.Position, known.Since);
                }
                else
                {
                    _touches.Add(new Touch(c.Id, c.Position, c.Position, Vector2.Zero, TouchPhase.Began, 0));
                    _down[c.Id] = (c.Position, c.Position, now);
                }
            }
        foreach (var (id, gone) in _down.Where(d => !seen.Contains(d.Key)).ToList())
        {
            _touches.Add(new Touch(id, gone.Last, gone.Start, Vector2.Zero, cancel ? TouchPhase.Canceled : TouchPhase.Ended, now - gone.Since));
            _down.Remove(id);
        }
    }
}

/// <summary>
/// Gestures made with touches (or the mouse, which acts as a finger unless Project Settings &gt; Input says not): ask each frame, as with
/// <see cref="Input.Pressed"/>.
/// <code>
/// if (Gestures.Tapped(out var at)) Select(at);
/// if (Gestures.Swiped(out var swipe) &amp;&amp; swipe.Direction == SwipeDirection.Left) NextPage();
/// zoom *= Gestures.Pinch;                       // 1 when nobody pinches
/// yaw += Gestures.Twist;                        // degrees, anticlockwise on screen
/// pan += Gestures.Drag + Gestures.TwoFingerDrag;
/// </code>
/// Distances are in game pixels at 1080 lines (scaled with the screen), times in seconds; <see cref="Settings"/> changes them. A gesture that used two
/// fingers isn't also a tap or swipe when they lift.
/// </summary>
public static class Gestures
{
    /// <summary>How the gestures are told apart.</summary>
    public sealed class Options
    {
        /// <summary>How far a finger can wander and still tap or long-press.</summary>
        public float TapSlop { get; set; } = 18;
        /// <summary>The longest a tap's touch lasts.</summary>
        public float TapSeconds { get; set; } = 0.3f;
        /// <summary>The longest gap between taps that count as a double tap (or more).</summary>
        public float MultiTapSeconds { get; set; } = 0.3f;
        /// <summary>How long a still finger is held for a long press.</summary>
        public float LongPressSeconds { get; set; } = 0.5f;
        /// <summary>The shortest swipe.</summary>
        public float SwipeDistance { get; set; } = 80;
        /// <summary>The longest a swipe can take.</summary>
        public float SwipeSeconds { get; set; } = 0.6f;
    }

    public static Options Settings { get; } = new();

    [ThreadStatic] static State? _state;
    static State S => _state ??= new State();

    sealed class State
    {
        public Vector2? Tap, LongPress;
        public int TapCount;
        public Swipe? Swipe;
        public Vector2 Drag, TwoFingerDrag;
        public float Pinch = 1, Twist;
        public bool Dragging;
        // Across frames.
        public bool Multi, LongPressed, PastSlop;
        public (float Time, Vector2 At, int Count)? LastTap;
        public (int A, int B, Vector2 PA, Vector2 PB)? Pair;
    }

    /// <summary>A finger tapped this frame (where). <see cref="TapCount"/> says whether it was a double tap or more.</summary>
    public static bool Tapped(out Vector2 at)
    {
        at = S.Tap ?? default;
        return S.Tap.HasValue;
    }

    /// <summary>A finger tapped this frame: true when it's the second tap in quick succession (or more: see <see cref="TapCount"/>).</summary>
    public static bool DoubleTapped(out Vector2 at) => Tapped(out at) && S.TapCount >= 2;

    /// <summary>The number of quick taps in a row the latest tap makes (1, 2, 3...), this frame.</summary>
    public static int TapCount => S.Tap.HasValue ? S.TapCount : 0;

    /// <summary>A finger has been held still long enough (once per press, where).</summary>
    public static bool LongPressed(out Vector2 at)
    {
        at = S.LongPress ?? default;
        return S.LongPress.HasValue;
    }

    /// <summary>A finger flicked across the screen and lifted this frame.</summary>
    public static bool Swiped(out Swipe swipe)
    {
        swipe = S.Swipe ?? default;
        return S.Swipe.HasValue;
    }

    /// <summary>How far one finger dragged this frame (after it moved past the tap slop), in game pixels; zero otherwise.</summary>
    public static Vector2 Drag => S.Drag;
    public static bool IsDragging => S.Dragging;

    /// <summary>How much two fingers spread this frame: 1.1 is 10% further apart, 1 when there's no pinch.</summary>
    public static float Pinch => S.Pinch;

    /// <summary>How far two fingers turned this frame, in degrees (anticlockwise on screen positive), 0 when there's no twist.</summary>
    public static float Twist => S.Twist;

    /// <summary>How far the middle of two fingers moved this frame.</summary>
    public static Vector2 TwoFingerDrag => S.TwoFingerDrag;

    internal static void Reset() => _state = new State();

    /// <summary>Reads this frame's touches (Input.Update calls it).</summary>
    internal static void Update(IReadOnlyList<Touch> touches, float now, float unit)
    {
        var s = S;
        (s.Tap, s.LongPress, s.Swipe, s.Drag, s.TwoFingerDrag, s.Pinch, s.Twist, s.Dragging) = (null, null, null, Vector2.Zero, Vector2.Zero, 1, 0, false);
        var o = Settings;
        var slop = o.TapSlop * unit;
        var down = touches.Where(t => t.IsDown).ToList();
        if (down.Count >= 2) s.Multi = true;

        // Two fingers: spread, turn and move together, from the first two down.
        if (down.Count >= 2)
        {
            var (a, b) = (down[0], down[1]);
            if (s.Pair is var (ia, ib, pa, pb) && ia == a.Id && ib == b.Id)
            {
                var before = pb - pa;
                var now2 = b.Position - a.Position;
                if (before.Length() > 1e-3f && now2.Length() > 1e-3f)
                {
                    s.Pinch = now2.Length() / before.Length();
                    // Screen y points down: turning anticlockwise as seen is a negative angle in these coordinates.
                    var turn = MathF.Atan2(now2.Y, now2.X) - MathF.Atan2(before.Y, before.X);
                    if (turn > MathF.PI) turn -= MathF.Tau;
                    if (turn < -MathF.PI) turn += MathF.Tau;
                    s.Twist = -float.RadiansToDegrees(turn);
                }
                s.TwoFingerDrag = (a.Position + b.Position) / 2 - (pa + pb) / 2;
            }
            s.Pair = (a.Id, b.Id, a.Position, b.Position);
        }
        else s.Pair = null;

        // One finger: drag past the slop, a long press, or on lifting a tap or a swipe.
        if (down.Count == 1 && !s.Multi)
        {
            var t = down[0];
            if (Vector2.Distance(t.Position, t.StartPosition) > slop) s.PastSlop = true;
            if (s.PastSlop)
            {
                s.Dragging = true;
                s.Drag = t.Delta;
            }
            else if (!s.LongPressed && t.Duration >= o.LongPressSeconds)
            {
                s.LongPressed = true;
                s.LongPress = t.Position;
            }
        }
        foreach (var t in touches)
        {
            if (t.Phase != TouchPhase.Ended || s.Multi || down.Count > 0) continue;
            var travel = t.Position - t.StartPosition;
            if (!s.PastSlop && !s.LongPressed && t.Duration <= o.TapSeconds)
            {
                var count = s.LastTap is var (time, at, n) && now - time <= o.MultiTapSeconds && Vector2.Distance(at, t.Position) <= slop * 2 ? n + 1 : 1;
                (s.Tap, s.TapCount, s.LastTap) = (t.Position, count, (now, t.Position, count));
            }
            else if (travel.Length() >= o.SwipeDistance * unit && t.Duration <= o.SwipeSeconds)
            {
                var direction = MathF.Abs(travel.X) >= MathF.Abs(travel.Y)
                    ? travel.X > 0 ? SwipeDirection.Right : SwipeDirection.Left
                    : travel.Y > 0 ? SwipeDirection.Down : SwipeDirection.Up;
                s.Swipe = new Swipe(t.StartPosition, t.Position, direction, travel.Length() / MathF.Max(t.Duration, 1e-3f));
            }
        }
        // Every finger up: the next touch starts a new gesture.
        if (down.Count == 0) (s.Multi, s.LongPressed, s.PastSlop) = (false, false, false);
    }
}
