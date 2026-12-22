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
    GeometricNormals = 13,
    VertexNormals = 14,
    Roughness = 15,
    LinearDepth = 16,
    Solar = 17,
    Irradiance = 18,
    DirectSpecular = 19,
    IndirectSpecular = 20,
    TerrainVisibility = 21,
    CloudTransmission = 22,
    Cascades = 23,
    AirTransmission = 24,
    AirScattering = 25,
    SurfaceLuminance = 26,
    HighlightRange = 27,
    FoliageTransmission = 28,
    MaterialOcclusion = 29,
    Wetness = 30,
    /// <summary>A colour for each surface shader: which material draws where.</summary>
    MaterialId = 31,
    /// <summary>The mip level a 1024-pixel texture would be read at (blue: magnified; green 0 to red 10): where detail is finer than the screen can show.</summary>
    MipLevel = 32,
    /// <summary>How much of the sky's light reaches the surface (after occlusion, canopy and screen-space bounce) against an open surface facing the same way.</summary>
    SkyVisibility = 33,
    GeometryLod = 34,
    Exposure = 35,
    ScreenOcclusion = 36,
    LandscapeBounce = 37,
    BentNormals = 38,
    /// <summary>What temporal anti-aliasing did with last frame's picture: green reused, yellow clamped to what is here now, red thrown away (uncovered or off screen), blue none yet.</summary>
    TemporalHistory = 39,
    /// <summary>Cloud optical depth: red along the way to the sun, blue between the camera and the surface (3 reads full: 95% of the light gone).</summary>
    CloudDepth = 40,
    /// <summary>The light probes' own share, in stops against the open sky's light: warm where they add (+2 full), blue where they take away (−4 full), black without probes.</summary>
    ProbeLight = 41,
    /// <summary>For tools, not for looking at: distance in RG and the sun's shadow in B (see tools/PathTrace).</summary>
    CaptureRange = 42,
    /// <summary>For tools: the distance from the eye in 1/4096 m, over the three colours' 24 bits (0: sky).</summary>
    CaptureFineRange = 43,
    /// <summary>For tools: whether light comes through it (a leaf, a blade), its smoothness and its metal, in the three colours.</summary>
    CaptureKind = 44,
}

public static class DebugViews
{
    /// <summary>What the view being drawn now shows (set by the view around its drawing; the finished picture otherwise).</summary>
    [ThreadStatic] public static DebugView Current;

    /// <summary>For tools that add up many captures: 0 to 1, how far the pattern that dissolves one level of detail into the next is moved along, so that over many captures it averages out.</summary>
    [ThreadStatic] public static float Slide;

    /// <summary>Shows a property as it is: no fog, post-processing or sky colour in the way.</summary>
    public static bool ShowsData(DebugView view) => view is not (DebugView.Lit or DebugView.LightingOnly or DebugView.DiffuseLight or DebugView.Specular or DebugView.Exposure or DebugView.ScreenOcclusion or DebugView.BentNormals or DebugView.TemporalHistory);

    // (the captures for tools at the end of the enum have no name: they aren't for a menu)
    public static readonly string[] Names =
    [
        "Lit", "Albedo", "Lighting Only", "Diffuse Light", "Specular", "Normals", "Smoothness", "Metallic", "Shadows", "Ambient", "UV Checker", "Overdraw", "Light Count",
        "Geometric normals", "Vertex normals", "Roughness", "Depth (0–10 km)", "Direct sun", "Indirect diffuse", "Direct specular", "Indirect specular", "Terrain visibility", "Cloud transmission", "Shadow cascades", "Air transmission", "Air in-scattering", "Surface HDR (log)", "Above unit white", "Foliage transmission", "Material occlusion", "Surface wetness", "Material ID", "Texture mip level", "Sky visibility", "Geometry LOD", "Exposure (stops)", "Screen occlusion", "Landscape bounce", "Bent normals", "TAA history", "Cloud optical depth", "Probe light"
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
