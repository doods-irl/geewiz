using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Live previews for a Volume's effects, worked out with the same sums the renderer uses (<see cref="PostSettings"/>): a test card
/// run through the effects, the tonemapper's curve, the bloom's threshold, where the focus blur starts, how fog builds with distance.
/// The point lists are pure functions so they can be tested; the drawing methods put them on a <see cref="Gui.Canvas"/>.
/// </summary>
public static class VolumeDiagrams
{
    static readonly Vector4 Accent = InspectorDiagrams.Accent;
    static readonly Vector4 Line = InspectorDiagrams.Line;
    static readonly Vector4 Faint = InspectorDiagrams.Faint;
    static readonly Vector4 Warm = InspectorDiagrams.Warm;

    // ---------------------------------------------------------------- the test card

    public const int CardColumns = 12;
    public const int CardRows = 4;

    /// <summary>
    /// The light a test-card square is "drawn" with: row 0 is greys from dark to over-bright (a stop apart in steps), row 1 vivid
    /// colours, row 2 the same dimmer, row 3 pale tones.
    /// </summary>
    public static Vector3 CardLight(int row, int column)
    {
        if (row == 0) return new Vector3(MathF.Pow(2, -6 + 8f * column / (CardColumns - 1)));
        var hue = column / (float)CardColumns;
        return row switch
        {
            1 => Hsv(hue, 1f, 0.5f),
            2 => Hsv(hue, 1f, 0.15f),
            _ => Hsv(hue, 0.35f, 0.7f),
        };
    }

    static Vector3 Hsv(float hue, float saturation, float value)
    {
        var h = (hue % 1 + 1) % 1 * 6;
        var channel = (float offset) =>
        {
            var k = (offset + h) % 6;
            return value * (1 - saturation * Math.Clamp(MathF.Min(k, 4 - k), 0, 1));
        };
        return new Vector3(channel(5), channel(3), channel(1));
    }

    /// <summary>The card as the picture would show it: every square's colour after the effects (vignette by where the square is).</summary>
    public static Vector3[,] Card(PostSettings settings)
    {
        var card = new Vector3[CardRows, CardColumns];
        for (var row = 0; row < CardRows; row++)
            for (var column = 0; column < CardColumns; column++)
                card[row, column] = settings.Grade(CardLight(row, column), new Vector2((column + 0.5f) / CardColumns, (row + 0.5f) / CardRows));
        return card;
    }

    /// <summary>A test card, greys and colours, shown the way this Volume's effects make it look.</summary>
    public static void LookCard(Gui gui, PostSettings settings)
    {
        var size = gui.Canvas("##lookCard", 86);
        const float margin = 4;
        var card = Card(settings);
        var cell = new Vector2((size.X - 2 * margin) / CardColumns, (size.Y - 2 * margin) / CardRows);
        for (var row = 0; row < CardRows; row++)
            for (var column = 0; column < CardColumns; column++)
            {
                var c = card[row, column];
                var min = new Vector2(margin + column * cell.X, margin + row * cell.Y);
                gui.OverlayRect(min, min + cell + new Vector2(0.5f), new Vector4(c.X, c.Y, c.Z, 1));
            }
    }

    // ---------------------------------------------------------------- curves

    /// <summary>A box for a plot: the area inside the margins, mapping 0..1 on both axes (y up) to pixels.</summary>
    readonly record struct Plot(Vector2 Size, float Margin)
    {
        public Vector2 At(float x, float y) => new(Margin + (Size.X - 2 * Margin) * x, Size.Y - Margin - (Size.Y - 2 * Margin) * y);
    }

    /// <summary>How blurred things are (0..1 of the blur size) at distances from 0 to <see cref="FocusReach"/>.</summary>
    public static Vector2[] FocusPoints(float focus, float range, Vector2 size, float margin = 10, int steps = 80)
    {
        var plot = new Plot(size, margin);
        var reach = FocusReach(focus, range);
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++) points[i] = plot.At(i / (float)steps, PostSettings.FocusBlur(reach * i / steps, focus, range));
        return points;
    }

    /// <summary>How far the focus plot reaches along the distance axis (metres).</summary>
    public static float FocusReach(float focus, float range) => MathF.Max(focus * 2, focus + range * 2 + 1);

    public static void FocusPlot(Gui gui, float focus, float range)
    {
        var size = gui.Canvas("##focus", 84);
        var plot = new Plot(size, 10);
        var reach = FocusReach(focus, range);
        var points = FocusPoints(focus, range, size);
        var lo = plot.At(Math.Clamp((focus - range) / reach, 0, 1), 1);
        var hi = plot.At(Math.Clamp((focus + range) / reach, 0, 1), 0);
        gui.OverlayRect(new Vector2(lo.X, plot.At(0, 1).Y), new Vector2(MathF.Max(hi.X, lo.X + 1), plot.At(0, 0).Y), new Vector4(0.45f, 0.72f, 1f, 0.16f)); // what stays sharp
        gui.OverlayLine(plot.At(0, 0), plot.At(1, 0), Faint, 1f);
        gui.OverlayPolyline(points, Accent, thickness: 2f);
        var at = plot.At(Math.Clamp(focus / reach, 0, 1), 0).X;
        gui.OverlayLine(new Vector2(at, plot.At(0, 1).Y), new Vector2(at, plot.At(0, 0).Y), Warm, 1f);
        gui.OverlayText(new Vector2(MathF.Min(at + 4, size.X - 120), 6), $"sharp at {focus:0.#} m", Warm);
        gui.OverlayText(new Vector2(size.X - 80, size.Y - 24), $"{reach:0} m", Line);
        gui.OverlayText(new Vector2(12, 6), "blur", Line);
    }

    /// <summary>Lift, gamma and gain as curves, one a channel: input brightness (0..1, the finished picture's) across, output up.</summary>
    public static (Vector2[] Red, Vector2[] Green, Vector2[] Blue) ToneCurvePoints(PostSettings settings, Vector2 size, float margin = 10, int steps = 48)
    {
        var plot = new Plot(size, margin);
        var terms = settings.LiftGammaGainTerms;
        var (r, g, b) = (new Vector2[steps + 1], new Vector2[steps + 1], new Vector2[steps + 1]);
        for (var i = 0; i <= steps; i++)
        {
            var x = i / (float)steps;
            var y = Vector3.Clamp(LensEffects.ApplyLiftGammaGain(new Vector3(x), terms), Vector3.Zero, Vector3.One);
            (r[i], g[i], b[i]) = (plot.At(x, y.X), plot.At(x, y.Y), plot.At(x, y.Z));
        }
        return (r, g, b);
    }

    public static void ToneCurve(Gui gui, PostSettings settings)
    {
        var size = gui.Canvas("##toneCurve", 90);
        var plot = new Plot(size, 10);
        gui.OverlayLine(plot.At(0, 0), plot.At(1, 1), Faint, 1f);       // no change
        var (r, g, b) = ToneCurvePoints(settings, size);
        gui.OverlayPolyline(r, new Vector4(1f, 0.35f, 0.3f, 0.9f), thickness: 1.5f);
        gui.OverlayPolyline(g, new Vector4(0.35f, 0.9f, 0.4f, 0.9f), thickness: 1.5f);
        gui.OverlayPolyline(b, new Vector4(0.4f, 0.6f, 1f, 0.9f), thickness: 1.5f);
        gui.OverlayText(new Vector2(12, 6), "out", Line);
        gui.OverlayText(new Vector2(size.X - 30, size.Y - 24), "in", Line);
    }

    /// <summary>How much of the picture is fog at distances from 0 to the fog's maximum distance.</summary>
    public static Vector2[] FogPoints(PostSettings settings, Vector2 size, float margin = 10, int steps = 64)
    {
        var plot = new Plot(size, margin);
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++) points[i] = plot.At(i / (float)steps, settings.FogCover(settings.FogMaxDistance * i / steps, settings.FogBaseHeight));
        return points;
    }

    /// <summary>Metres until half the view is fog (looking level at the fog's full density), or null for none within <see cref="PostSettings.FogMaxDistance"/>.</summary>
    public static float? FogHalfway(PostSettings settings) =>
        settings.FogDensity > 1e-6f && MathF.Log(2) / settings.FogDensity <= settings.FogMaxDistance ? MathF.Log(2) / settings.FogDensity : null;

    public static void FogPlot(Gui gui, PostSettings settings)
    {
        var size = gui.Canvas("##fog", 80);
        var plot = new Plot(size, 10);
        var points = FogPoints(settings, size);
        gui.OverlayLine(plot.At(0, 0), plot.At(1, 0), Faint, 1f);
        gui.OverlayPolygon([plot.At(0, 0), .. points, plot.At(1, 0)], new Vector4(1, 1, 1, 0.10f));
        gui.OverlayPolyline(points, Accent, thickness: 2f);
        gui.OverlayText(new Vector2(12, 6), "fog", Line);
        gui.OverlayText(new Vector2(size.X - 70, size.Y - 24), $"{settings.FogMaxDistance:0} m", Line);
        if (FogHalfway(settings) is { } half)
        {
            var x = plot.At(half / settings.FogMaxDistance, 0).X;
            gui.OverlayLine(new Vector2(x, plot.At(0, 1).Y), new Vector2(x, plot.At(0, 0).Y), Warm, 1f);
            gui.OverlayText(new Vector2(MathF.Min(x + 4, size.X - 100), 22), $"half fog at {half:0.#} m", Warm);
        }
    }
}
