using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Small drawings that sit in an Inspector and show what a setting does, drawn on a <see cref="Gui.Canvas"/> so they
/// follow the values live: a spot light's cone, the slope and step a character climbs, a joint's turning range,
/// a collider's shape. The shapes are computed by pure functions, so they can be tested without a screen.
/// </summary>
public static class InspectorDiagrams
{
    internal static readonly Vector4 Line = new(0.55f, 0.58f, 0.65f, 1f);
    internal static readonly Vector4 Faint = new(0.55f, 0.58f, 0.65f, 0.35f);
    internal static readonly Vector4 Accent = new(0.45f, 0.72f, 1f, 1f);
    internal static readonly Vector4 Fill = new(0.45f, 0.72f, 1f, 0.22f);
    internal static readonly Vector4 Warm = new(1f, 0.82f, 0.4f, 1f);

    // ---------------------------------------------------------------- spot light cone

    // ---------------------------------------------------------------- character: slope and step

    /// <summary>The ramp's far end: a slope of <paramref name="degrees"/> rising to the right from <paramref name="start"/>.</summary>
    public static Vector2 SlopeEnd(Vector2 start, float degrees, float run) =>
        start + new Vector2(run, -MathF.Tan(Maths.Radians(Math.Clamp(degrees, 0, 89))) * run);

    /// <summary>
    /// A character on level ground, the steepest ramp it can walk up, and a step as tall as it can climb, all at the
    /// same scale: so "0.35" and "45°" can be judged against the capsule instead of guessed.
    /// </summary>
    public static void Walkable(Gui gui, float height, float radius, float slopeLimit, float stepHeight)
    {
        const float canvasHeight = 96;
        var size = gui.Canvas("##walkable", canvasHeight);
        var scale = (canvasHeight - 24) / MathF.Max(height, 0.5f); // pixels per metre; the capsule fills the box height
        var ground = canvasHeight - 8f;

        gui.OverlayLine(new Vector2(4, ground), new Vector2(size.X - 4, ground), Line, 1.5f);

        // Character on the left.
        var x = 34f;
        var r = radius * scale;
        var top = ground - height * scale;
        gui.OverlayCircle(new Vector2(x, top + r), r, Accent, thickness: 1.5f);
        gui.OverlayCircle(new Vector2(x, ground - r), r, Accent, thickness: 1.5f);
        gui.OverlayLine(new Vector2(x - r, top + r), new Vector2(x - r, ground - r), Accent, 1.5f);
        gui.OverlayLine(new Vector2(x + r, top + r), new Vector2(x + r, ground - r), Accent, 1.5f);

        // The step: a block of the climbable height beside it, then the steepest ramp beyond it.
        var stepX = x + r + 10;
        var stepTop = ground - stepHeight * scale;
        gui.OverlayRect(new Vector2(stepX, stepTop), new Vector2(stepX + 14, ground), Fill);
        gui.OverlayLine(new Vector2(stepX, stepTop), new Vector2(stepX + 14, stepTop), Warm, 1.5f);
        gui.OverlayText(new Vector2(stepX - 2, MathF.Max(2, stepTop - 14)), $"{stepHeight:0.##} m", Warm);

        var rampStart = new Vector2(stepX + 34, ground);
        var run = MathF.Min(size.X - rampStart.X - 8, 110);
        if (run > 10)
        {
            var end = SlopeEnd(rampStart, slopeLimit, run);
            // A steep ramp would leave the box; shorten it to fit the height.
            if (end.Y < 6) end = rampStart + (end - rampStart) * ((rampStart.Y - 6) / (rampStart.Y - end.Y));
            gui.OverlayTriangle(rampStart, new Vector2(end.X, rampStart.Y), end, Fill);
            gui.OverlayLine(rampStart, end, Warm, 1.5f);
            gui.OverlayText(rampStart + new Vector2(10, -16), $"{slopeLimit:0}°", Warm);
        }
    }

    // ---------------------------------------------------------------- joints: turning range

    /// <summary>Points on an arc from <paramref name="from"/> to <paramref name="to"/> degrees (counter-clockwise from the right), screen y down.</summary>
    public static Vector2[] Arc(Vector2 center, float radius, float from, float to, int steps = 24)
    {
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var a = Maths.Radians(from + (to - from) * i / steps);
            points[i] = center + new Vector2(MathF.Cos(a), -MathF.Sin(a)) * radius;
        }
        return points;
    }

    /// <summary>A pie slice from <paramref name="from"/> to <paramref name="to"/> degrees, in convex pieces (a polygon fill needs them).</summary>
    public static void Wedge(Gui gui, Vector2 center, float radius, float from, float to, Vector4 color)
    {
        for (var start = from; start < to - 1e-3f; start += 180)
        {
            var end = MathF.Min(start + 180, to);
            gui.OverlayPolygon([center, .. Arc(center, radius, start, end, 24)], color);
        }
    }

    /// <summary>A hinge's allowed turn: the swing between the lower and upper limit around where it starts (the line at 0°).</summary>
    public static void HingeRange(Gui gui, float lower, float upper, bool limited)
    {
        var size = gui.Canvas("##hinge", 84);
        var center = new Vector2(size.X / 2, 44);
        const float radius = 32;
        gui.OverlayCircle(center, radius, Faint, thickness: 1f);
        gui.OverlayLine(center, center + new Vector2(radius + 8, 0), Line, 1f); // where it starts
        if (!limited)
        {
            gui.OverlayText(center + new Vector2(-30, -6), "free", Line);
            return;
        }
        var (a, b) = (MathF.Min(lower, upper), MathF.Max(lower, upper));
        // The swept wedge: a fan of triangles from the pivot.
        var arc = Arc(center, radius, a, b);
        Wedge(gui, center, radius, a, b, Fill);
        gui.OverlayPolyline(arc, Accent, thickness: 2f);
        gui.OverlayLine(center, arc[0], Accent, 1.5f);
        gui.OverlayLine(center, arc[^1], Accent, 1.5f);
        gui.OverlayText(new Vector2(6, 6), $"{lower:0}° to {upper:0}°", Line);
    }

    // ---------------------------------------------------------------- drag

    // ---------------------------------------------------------------- camera

    /// <summary>The focal length (mm) of a full-frame camera (24 mm tall sensor) that sees <paramref name="verticalFov"/> degrees top to bottom.</summary>
    public static float FocalLength(float verticalFov) => 12f / MathF.Tan(Maths.Radians(Math.Clamp(verticalFov, 1, 179) / 2));

    /// <summary>The angle seen left to right for a picture <paramref name="aspect"/> times wider than tall.</summary>
    public static float HorizontalFov(float verticalFov, float aspect) =>
        2 * Maths.Degrees(MathF.Atan(MathF.Tan(Maths.Radians(Math.Clamp(verticalFov, 1, 179) / 2)) * aspect));

    // ---------------------------------------------------------------- audio rolloff

    /// <summary>
    /// The volume at distances from 0 to <paramref name="max"/> as points in a box of <paramref name="size"/> (1 at the top, 0 at the
    /// bottom, left to right), using the same maths the sound uses.
    /// </summary>
    public static Vector2[] RolloffPoints(AudioRolloff rolloff, float min, float max, Curve? curve, Vector2 size, float margin = 10, int steps = 64)
    {
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var distance = max * i / steps;
            var volume = AudioSystem.Attenuation(rolloff, distance, min, max, curve);
            points[i] = new Vector2(margin + (size.X - 2 * margin) * i / steps, size.Y - margin - (size.Y - 2 * margin) * Math.Clamp(volume, 0, 1));
        }
        return points;
    }

    /// <summary>How loud a sound is at each distance: the curve of the chosen rolloff, with the minimum distance marked.</summary>
    public static void RolloffGraph(Gui gui, AudioRolloff rolloff, float min, float max, Curve? curve, float? listenerDistance = null)
    {
        var size = gui.Canvas("##rolloff", 84);
        const float margin = 10;
        var points = RolloffPoints(rolloff, min, max, curve, size, margin);
        gui.OverlayLine(new Vector2(margin, size.Y - margin), new Vector2(size.X - margin, size.Y - margin), Faint, 1f);
        gui.OverlayPolygon([new Vector2(points[0].X, size.Y - margin), .. points, new Vector2(points[^1].X, size.Y - margin)], new Vector4(0.45f, 0.72f, 1f, 0.12f));
        gui.OverlayPolyline(points, Accent, thickness: 2f);
        if (rolloff != AudioRolloff.Custom && max > 0)
        {
            var x = margin + (size.X - 2 * margin) * Math.Clamp(min / max, 0, 1);
            gui.OverlayLine(new Vector2(x, margin), new Vector2(x, size.Y - margin), Warm, 1f);
            gui.OverlayText(new Vector2(MathF.Min(x + 4, size.X - 60), margin - 2), $"{min:0.#} m", Warm);
        }
        gui.OverlayText(new Vector2(size.X - 48, size.Y - margin - 14), $"{max:0.#} m", Line);
        if (listenerDistance is { } listener && max > 0)
        {
            // Where the listener is on the curve.
            var gain = Math.Clamp(AudioSystem.Attenuation(rolloff, listener, min, max, curve), 0, 1);
            var x = margin + (size.X - 2 * margin) * Math.Clamp(listener / max, 0, 1);
            var y = size.Y - margin - (size.Y - 2 * margin) * gain;
            gui.OverlayLine(new Vector2(x, margin), new Vector2(x, size.Y - margin), new Vector4(1, 1, 1, 0.35f), 1f);
            gui.OverlayCircle(new Vector2(x, y), 4f, new Vector4(1, 1, 1, 1), filled: true);
        }
    }

    // ---------------------------------------------------------------- collider shape

}
