namespace Geewiz.Editor;

/// <summary>
/// What a view shows instead of the finished picture, to see why something looks as it does. The material views show one property of every surface as it is
/// (no fog, no post-processing); the lighting views show the light falling on things.
/// </summary>
public enum DebugView
{
    /// <summary>The finished picture.</summary>
    Lit = 0,
    /// <summary>Each surface's own colour, without light.</summary>
    Albedo = 1,
    /// <summary>Every surface the same light grey, lit as usual: the light on its own.</summary>
    LightingOnly = 2,
    /// <summary>The light arriving at each surface (sun, sky, lamps), before the surface's colour.</summary>
    DiffuseLight = 3,
    /// <summary>Only the shine: highlights and reflections.</summary>
    Specular = 4,
    /// <summary>Which way each surface faces, as colour (red +X, green +Y, blue +Z), normal maps included.</summary>
    Normals = 5,
    /// <summary>How smooth each surface is: black rough, white polished.</summary>
    Smoothness = 6,
    /// <summary>How metallic: black not, white bare metal.</summary>
    Metallic = 7,
    /// <summary>The sun's shadow (clouds' included): white lit, black shadowed.</summary>
    Shadows = 8,
    /// <summary>The sky's light arriving from all round (the ambient), without the sun or lamps.</summary>
    Ambient = 9,
    /// <summary>A checkerboard laid out by each surface's texture coordinates: stretching, seams and scale.</summary>
    UVChecker = 10,
    /// <summary>How many surfaces are drawn over each pixel: bright where many are drawn and hidden again.</summary>
    Overdraw = 11,
    /// <summary>How many point, spot, area and mesh lights reach each pixel: blue one, green two, yellow three, red four or more.</summary>
    LightCount = 12,
}

public static class DebugViews
{
    /// <summary>What the view being drawn now shows (set by the view around its drawing; the finished picture otherwise).</summary>
    [ThreadStatic] public static DebugView Current;

    /// <summary>Shows a property as it is: no fog, post-processing or sky colour in the way.</summary>
    public static bool ShowsData(DebugView view) => view is not (DebugView.Lit or DebugView.LightingOnly or DebugView.DiffuseLight or DebugView.Specular);

    public static readonly string[] Names =
    [
        "Lit", "Albedo", "Lighting Only", "Diffuse Light", "Specular", "Normals", "Smoothness", "Metallic", "Shadows", "Ambient", "UV Checker", "Overdraw", "Light Count",
    ];

    /// <summary>Draws with a view for the length of a using block.</summary>
    public static Scope Use(DebugView view) => new(view);

    public readonly struct Scope : IDisposable
    {
        readonly DebugView _was;
        public Scope(DebugView view) => (_was, Current) = (Current, view);
        public void Dispose() => Current = _was;
    }
}
