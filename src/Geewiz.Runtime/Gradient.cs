using System.Numerics;

namespace Geewiz;

/// <summary>A colour at a place (0..1) on a <see cref="Gradient"/>. <see cref="Color"/> is RGBA, each 0..1.</summary>
public readonly record struct GradientStop(float Position, Vector4 Color);

/// <summary>
/// Colours (with transparency) along a 0..1 range, blended in a straight line between stops: a particle's colour over
/// its life, a health bar from red to green. <c>gradient.Evaluate(0.3f)</c> reads it; before the first stop and after
/// the last it holds their colours. As a script field it is editable in the Inspector: <c>Gradient heat = Gradient.Fade(Color.Red, Color.Blue);</c>
/// </summary>
public sealed class Gradient : IEquatable<Gradient>
{
    /// <summary>Stops in order of position (kept sorted).</summary>
    public List<GradientStop> Stops { get; set; } = [];

    public Gradient() { }

    public Gradient(IEnumerable<GradientStop> stops) => Stops = [.. stops.OrderBy(s => s.Position)];

    /// <summary>One colour everywhere.</summary>
    public static Gradient Solid(Vector4 color) => new([new(0, color), new(1, color)]);

    /// <summary>From <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static Gradient Fade(Vector4 from, Vector4 to) => new([new(0, from), new(1, to)]);

    /// <summary>A colour that fades to nothing (same colour, alpha 1 to 0).</summary>
    public static Gradient FadeOut(Vector4 color) => Fade(color, new Vector4(color.X, color.Y, color.Z, 0));

    /// <summary>Fire: bright yellow, orange, red, then transparent smoke.</summary>
    public static Gradient Fire() => new([new(0, new(1, 0.95f, 0.6f, 1)), new(0.25f, new(1, 0.6f, 0.15f, 1)), new(0.6f, new(0.7f, 0.15f, 0.05f, 0.7f)), new(1, new(0.2f, 0.2f, 0.2f, 0))]);

    /// <summary>Red through yellow to green.</summary>
    public static Gradient RedToGreen() => new([new(0, new(0.9f, 0.2f, 0.15f, 1)), new(0.5f, new(0.95f, 0.85f, 0.2f, 1)), new(1, new(0.3f, 0.8f, 0.3f, 1))]);

    public Gradient Clone() => new(Stops);

    public Vector4 Evaluate(float t)
    {
        var stops = Stops;
        if (stops.Count == 0) return Vector4.One;
        if (stops.Count == 1 || t <= stops[0].Position) return stops[0].Color;
        if (t >= stops[^1].Position) return stops[^1].Color;
        var i = 0;
        while (i + 2 < stops.Count && t >= stops[i + 1].Position) i++;
        var (a, b) = (stops[i], stops[i + 1]);
        var span = b.Position - a.Position;
        return span <= 1e-6f ? b.Color : Vector4.Lerp(a.Color, b.Color, (t - a.Position) / span);
    }

    /// <summary>Adds a stop at <paramref name="position"/> in the colour the gradient has there now. Returns its index.</summary>
    public int AddStop(float position) => AddStop(position, Evaluate(Math.Clamp(position, 0, 1)));

    public int AddStop(float position, Vector4 color)
    {
        position = Math.Clamp(position, 0, 1);
        var index = Stops.FindIndex(s => s.Position > position);
        if (index < 0) index = Stops.Count;
        Stops.Insert(index, new GradientStop(position, color));
        return index;
    }

    /// <summary>Moves a stop, keeping it between its neighbours.</summary>
    public void MoveStop(int index, float position)
    {
        var lo = index > 0 ? Stops[index - 1].Position + 0.001f : 0;
        var hi = index < Stops.Count - 1 ? Stops[index + 1].Position - 0.001f : 1;
        Stops[index] = Stops[index] with { Position = Math.Clamp(position, lo, MathF.Max(lo, hi)) };
    }

    public void SetColor(int index, Vector4 color) => Stops[index] = Stops[index] with { Color = color };

    /// <summary>Removes a stop unless that would leave fewer than two.</summary>
    public bool RemoveStop(int index)
    {
        if (Stops.Count <= 2 || index < 0 || index >= Stops.Count) return false;
        Stops.RemoveAt(index);
        return true;
    }

    public bool Equals(Gradient? other) => other is not null && Stops.SequenceEqual(other.Stops);
    public override bool Equals(object? obj) => Equals(obj as Gradient);
    public override int GetHashCode() => Stops.Aggregate(17, (h, s) => HashCode.Combine(h, s));
}
