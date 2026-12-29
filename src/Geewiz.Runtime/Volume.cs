using System.Numerics;

namespace Geewiz;

/// <summary>How bright scene light is squeezed into what a screen can show.</summary>
public enum Tonemapping
{
    /// <summary>No curve: light brighter than white just clips.</summary>
    None,
    /// <summary>A gentle curve that keeps colours as they are and rolls off the highlights.</summary>
    Neutral,
    /// <summary>The filmic curve films and most games use: rich contrast, highlights fade towards white.</summary>
    ACES,
    /// <summary>
    /// Filmic in the manner of AgX: about 16.5 stops of light (middle grey kept where it is) through a gentle S-curve, each colour first bent a little towards
    /// grey, so bright saturated light (a sunset, a lamp) runs smoothly to white instead of turning another hue. Natural outdoor light, long highlight roll-off.
    /// </summary>
    AgX,
    /// <summary>Khronos PBR Neutral: colours as authored up to the highlights, which are compressed and desaturated towards white. For true material colours.</summary>
    PbrNeutral,
}

public enum ExposureMode
{
    /// <summary>A set exposure.</summary>
    Fixed,
    /// <summary>Like an eye or a camera: adapts to how bright the view is, over time.</summary>
    Automatic,
    /// <summary>Expose a percentile range of log luminance in a weighted region of the HDR frame.</summary>
    Histogram,
}

public enum Antialiasing
{
    None,
    /// <summary>Fast approximate anti-aliasing: smooths jagged edges after the frame is drawn.</summary>
    FXAA,
    /// <summary>Accumulate jittered samples using camera motion and scene depth.</summary>
    TAA,
}

/// <summary>One effect's settings on a <see cref="Volume"/>; they only count while <see cref="Active"/>.</summary>
public abstract class VolumeOverride
{
    public bool Active { get; set; }
}

public sealed class ExposureOverride : VolumeOverride
{
    public ExposureMode Mode { get; set; } = ExposureMode.Fixed;

    /// <summary>Stops brighter (+) or darker (−): +1 doubles the light. With Automatic, added on top of what it settles on.</summary>
    public float Compensation { get; set; }

    /// <summary>Automatic: the darkest and brightest it will adapt to, in stops.</summary>
    public float Minimum { get; set; } = -3f;
    public float Maximum { get; set; } = 3f;

    /// <summary>Automatic: how quickly it adapts (higher is faster).</summary>
    public float Speed { get; set; } = 2f;
    public float DarkeningSpeed { get; set; } = 4f;
    public float LowPercentile { get; set; } = 10;
    public float HighPercentile { get; set; } = 80;
    public float MeterCenterX { get; set; } = .5f;
    public float MeterCenterY { get; set; } = .6f;
    public float MeterRadius { get; set; } = .32f;
}

public sealed class TonemappingOverride : VolumeOverride
{
    public Tonemapping Mode { get; set; } = Tonemapping.ACES;
}

/// <summary>A soft glow around bright things: lights, the sun, emissive surfaces, sharp highlights.</summary>
public sealed class BloomOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.2f;

    /// <summary>Only light brighter than this glows (1 is white).</summary>
    public float Threshold { get; set; } = 1f;

    /// <summary>How far the glow spreads, 0..1.</summary>
    public float Scatter { get; set; } = 0.7f;

    public Vector4 Tint { get; set; } = Vector4.One;
}

/// <summary>
/// Long streaks across the picture from bright things, as wide-screen (anamorphic) film lenses make: headlights at night, neon, the sun. Unlike a light's own <see cref="Light.LensFlare"/>,
/// anything bright enough has one.
/// </summary>
public sealed class StreaksOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.5f;

    /// <summary>Only light brighter than this streaks (1 is white, as the picture comes out).</summary>
    public float Threshold { get; set; } = 2f;

    /// <summary>How far across the picture they reach, 0..1.</summary>
    public float Length { get; set; } = 0.8f;

    /// <summary>Blue is the usual one.</summary>
    public Vector4 Tint { get; set; } = new(0.45f, 0.65f, 1f, 1f);
}

public sealed class ColorAdjustmentsOverride : VolumeOverride
{
    /// <summary>Stops brighter or darker, after everything else.</summary>
    public float PostExposure { get; set; }

    /// <summary>−100..100.</summary>
    public float Contrast { get; set; }

    /// <summary>−100 is black and white, 100 is vivid.</summary>
    public float Saturation { get; set; }

    /// <summary>Tints the whole picture.</summary>
    public Vector4 ColorFilter { get; set; } = Vector4.One;
}

public sealed class WhiteBalanceOverride : VolumeOverride
{
    /// <summary>−100 cooler (blue) .. 100 warmer (orange).</summary>
    public float Temperature { get; set; }

    /// <summary>−100 green .. 100 magenta.</summary>
    public float Tint { get; set; }
}

/// <summary>
/// The colourist's three wheels: lift tints and raises (or sinks) the shadows, gamma the midtones, gain the highlights. Each has a colour (white changes nothing) and
/// an amount (−1..1). Worked on the finished picture, after the tonemapper.
/// </summary>
public sealed class LiftGammaGainOverride : VolumeOverride
{
    public Vector4 LiftColor { get; set; } = Vector4.One;

    /// <summary>−1..1: sinks (−) or raises (+) the blacks.</summary>
    public float Lift { get; set; }

    public Vector4 GammaColor { get; set; } = Vector4.One;

    /// <summary>−1..1: darkens (−) or brightens (+) the midtones, leaving black and white where they are.</summary>
    public float Gamma { get; set; }

    public Vector4 GainColor { get; set; } = Vector4.One;

    /// <summary>−1..1: dims (−) or brightens (+) the highlights: −1 halves them, +1 doubles them.</summary>
    public float Gain { get; set; }
}

/// <summary>
/// A grade made in another program (a photo editor or a colour grading tool), as a lookup table: an image of N squares of N × N side by side (256 × 16 or 1024 × 32)
/// that says what every colour becomes. Grade a screenshot that has a neutral table pasted in, save the graded table, and the game looks like the screenshot.
/// </summary>
public sealed class ColorLookupOverride : VolumeOverride
{
    /// <summary>The table's image, by project path (e.g. "Assets/Textures/LUTs/Warm.png").</summary>
    public string? Texture { get; set; }

    /// <summary>0..1: how much of the table's grade is used.</summary>
    public float Contribution { get; set; } = 1f;
}

/// <summary>Darkens the corners of the picture.</summary>
public sealed class VignetteOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.3f;
    public float Smoothness { get; set; } = 0.4f;
    public Vector4 Color { get; set; } = new(0, 0, 0, 1);
}

public sealed class FilmGrainOverride : VolumeOverride
{
    public float Intensity { get; set; } = 0.2f;
}

/// <summary>Darkens creases, corners and where things meet, as real ambient light does.</summary>
public sealed class AmbientOcclusionOverride : VolumeOverride
{
    /// <summary>Apply visibility inside surface shading using the previous frame's depth-tested contact history.</summary>
    public bool IndirectOnly { get; set; }
    public bool HorizonSampling { get; set; }
    public float Intensity { get; set; } = 1f;

    /// <summary>How far away things can darken a spot, in metres.</summary>
    public float Radius { get; set; } = 0.6f;
}

/// <summary>
/// Lightens edges and darkens creases, as the cavity shading of a modelling program's viewport does: shapes read clearly without textures, and corners look worn and grimy.
/// Worked out from the picture's depth, so it follows any shape, but only as seen from the camera.
/// </summary>
public sealed class CavityOverride : VolumeOverride
{
    /// <summary>How much lighter edges get.</summary>
    public float Ridge { get; set; } = 0.5f;
    /// <summary>How much darker creases get.</summary>
    public float Valley { get; set; } = 0.6f;
    /// <summary>How wide the lines are, in pixels of a picture 1080 high.</summary>
    public float Width { get; set; } = 1.5f;
    /// <summary>How far from the camera it reaches, in metres, fading out over the last part.</summary>
    public float Distance { get; set; } = 80;
}

/// <summary>
/// Blurs what's nearer or farther than the focus, like a camera lens: a portrait with a soft background, a close-up where only
/// one thing is sharp. Scripts can move the focus at run time (<c>FocusDistance</c>) to pull focus between things.
/// </summary>
public sealed class DepthOfFieldOverride : VolumeOverride
{
    /// <summary>How far from the camera things are sharpest, in metres.</summary>
    public float FocusDistance { get; set; } = 10f;

    /// <summary>How much depth around the focus stays sharp, in metres: small for a shallow, cinematic look.</summary>
    public float FocusRange { get; set; } = 2f;

    /// <summary>How blurry the most out-of-focus things get, as a share of the picture's height (0.02 is a soft blur, 0.05 is very blurry).</summary>
    public float BlurSize { get; set; } = 0.02f;
}

/// <summary>
/// Air you can see: fog that fills the space in front of the camera and is lit by the sun (with shafts of light where objects
/// cast shadows) and by point and spot lights (glowing halos). Unlike the environment's fog, which fades surfaces into a colour,
/// this is light scattering through the air itself.
/// </summary>
public sealed class VolumetricFogOverride : VolumeOverride
{
    /// <summary>How thick the air is: the share of light lost per metre (0.01 is a light haze, 0.05 is fog, 0.1 is thick).</summary>
    public float Density { get; set; } = 0.012f;

    /// <summary>-1..1: how light bends as it scatters. Above 0 it favours going on the way it was heading, so looking towards a light glows (0.6 is typical).</summary>
    public float Anisotropy { get; set; } = 0.6f;

    /// <summary>Brightness of the lit fog (the lights' own brightness times this).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>The fog stops this far from the camera, in metres (beyond it, things are seen through clear air).</summary>
    public float MaxDistance { get; set; } = 120f;

    /// <summary>
    /// 0..1: the share of the fog's density that carries on past <see cref="MaxDistance"/> as a smooth tail: the same height falloff, worked out in one sum (no stepping, so it costs nothing and
    /// reaches the horizon), lit by the sun and sky without shadows. Local mist is thick (a visibility of tens of metres) and far haze is thin, so this is small: 0.1 gives a tenth of the
    /// density, hazing distant land and sea and gathering at the horizon where the fog ends in the sky. 0 stops the fog at the maximum distance.
    /// </summary>
    public float Distant { get; set; }

    /// <summary>Height (world Y) below which the fog is at full density.</summary>
    public float BaseHeight { get; set; }

    /// <summary>How fast it thins above the base height, per metre (0: the same at every height; 0.2: gone in a few metres).</summary>
    public float HeightFalloff { get; set; }

    /// <summary>How much the ambient (sky) light lights the fog: fog in shade is dim without it.</summary>
    public float Ambient { get; set; } = 0.4f;

    /// <summary>Colours the fog.</summary>
    public Vector4 Tint { get; set; } = Vector4.One;

    /// <summary>Point, spot, area and mesh lights light the fog too (halos around lamps).</summary>
    public bool LocalLights { get; set; } = true;
}

/// <summary>
/// Glossy surfaces reflect what's on screen around them (the floor shows the things standing on it). Where the
/// screen has no answer (off-screen, or hidden behind something), reflection probes and the sky fill in.
/// </summary>
public sealed class ScreenSpaceReflectionsOverride : VolumeOverride
{
    /// <summary>0..1: how strongly they replace the probes' reflections.</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>How far a reflection can reach, in metres.</summary>
    public float MaxDistance { get; set; } = 25f;
}

/// <summary>
/// Beams of sunlight streaming past whatever stands in front of the sun: trees, buildings, the edges of clouds. Seen when looking towards the sun; they fade as it leaves the picture.
/// </summary>
public sealed class LightShaftsOverride : VolumeOverride
{
    /// <summary>How bright the beams are.</summary>
    public float Intensity { get; set; } = 0.6f;

    /// <summary>0..1: how far across the picture they reach from the sun.</summary>
    public float Length { get; set; } = 0.75f;

    /// <summary>Tints the beams (white: the sun's own colour).</summary>
    public Vector4 Tint { get; set; } = Vector4.One;
}

/// <summary>
/// Light and shadow at close range, worked out from what the camera sees: light bounced off nearby surfaces (a red wall tints the floor by it, a sunlit path lights the
/// underside of a bench) and small contact shadows where things meet (a cup on a table, grass at a wall's foot) that the shadow maps are too coarse for. It adds to the
/// light probes' bounce where they are too far apart to see such detail. What is off the screen can't bounce light into it.
/// </summary>
public sealed class ScreenLightingOverride : VolumeOverride
{
    /// <summary>How strongly the light bounced off nearby surfaces counts (0: none; 1: as it is).</summary>
    public float Bounce { get; set; } = 1f;

    /// <summary>How far away (metres) a surface can be and still bounce light onto a point.</summary>
    public float Radius { get; set; } = 3f;

    /// <summary>Small shadows where things touch, cast by the sun.</summary>
    public bool ContactShadows { get; set; } = true;

    /// <summary>How long contact shadows reach, in metres.</summary>
    public float ContactLength { get; set; } = 0.6f;
}

/// <summary>
/// Post-processing for the camera, like HDRP's volumes. A global volume applies everywhere; a local one applies
/// while the camera is inside its box, fading in over <see cref="BlendDistance"/> outside it. Each effect counts
/// only if its override is active. With several volumes, higher <see cref="Priority"/> wins, blended by
/// <see cref="Weight"/> and how far inside the camera is.
/// </summary>
public sealed class Volume : Component
{
    public bool IsGlobal { get; set; } = true;

    /// <summary>Local volumes: the box's size, in the object's own space (it moves, turns and scales with the object).</summary>
    public Vector3 Size { get; set; } = new(10, 10, 10);

    /// <summary>Local volumes: metres outside the box over which it fades in.</summary>
    public float BlendDistance { get; set; } = 2f;

    /// <summary>Higher priority volumes are applied over lower ones.</summary>
    public float Priority { get; set; }

    /// <summary>0..1: how strongly it applies.</summary>
    public float Weight { get; set; } = 1f;

    public ExposureOverride Exposure { get; set; } = new();
    public TonemappingOverride Tonemapping { get; set; } = new();
    public BloomOverride Bloom { get; set; } = new();
    public StreaksOverride Streaks { get; set; } = new();
    public ColorAdjustmentsOverride ColorAdjustments { get; set; } = new();
    public WhiteBalanceOverride WhiteBalance { get; set; } = new();
    public LiftGammaGainOverride LiftGammaGain { get; set; } = new();
    public ColorLookupOverride ColorLookup { get; set; } = new();
    public VignetteOverride Vignette { get; set; } = new();
    public FilmGrainOverride FilmGrain { get; set; } = new();
    public AmbientOcclusionOverride AmbientOcclusion { get; set; } = new();
    public CavityOverride Cavity { get; set; } = new();
    public ScreenSpaceReflectionsOverride ScreenSpaceReflections { get; set; } = new();
    public VolumetricFogOverride VolumetricFog { get; set; } = new();
    public DepthOfFieldOverride DepthOfField { get; set; } = new();
    public LightShaftsOverride LightShafts { get; set; } = new();
    public ScreenLightingOverride ScreenLighting { get; set; } = new();

    /// <summary>How much the volume applies for a camera at <paramref name="position"/>: 0 none, 1 fully (before <see cref="Weight"/>).</summary>
    public float InfluenceAt(Vector3 position)
    {
        if (IsGlobal) return 1;
        if (Entity is not { } entity || !Matrix4x4.Invert(entity.Transform.WorldMatrix(), out var inverse)) return 0;
        Matrix4x4.Decompose(entity.Transform.WorldMatrix(), out var scale, out _, out _);
        var local = Vector3.Transform(position, inverse);
        // How far outside the box, per axis, back in world metres.
        var outside = Vector3.Max(Vector3.Abs(local) - Vector3.Abs(Size) / 2, Vector3.Zero) * Vector3.Abs(scale);
        var distance = outside.Length();
        return BlendDistance <= 1e-4f ? (distance <= 0 ? 1 : 0) : Math.Clamp(1 - distance / BlendDistance, 0, 1);
    }
}

/// <summary>
/// The post-processing a camera ends up with, after blending every <see cref="Volume"/> that reaches it. The
/// defaults do nothing: the picture is shown as drawn.
/// </summary>
/// <summary>One of a camera's screen shaders, ready to run: the shader and its properties' values (and images, for texture properties), in the shader's order.</summary>
public sealed record ScreenPass(Shader Shader, Vector4[] Values, string?[] Textures)
{
    /// <summary>A camera's screen shaders that are on, are screen shaders and read without errors.</summary>
    public static ScreenPass[] For(Camera? camera)
    {
        if (camera is null || camera.ScreenShaders.Count == 0) return [];
        var passes = new List<ScreenPass>();
        foreach (var layer in camera.ScreenShaders)
        {
            if (!layer.Enabled || Shaders.Find(layer.Shader) is not { IsScreen: true, Error: null } shader) continue;
            passes.Add(new ScreenPass(shader, [.. shader.Properties.Select(layer.Value)],
                [.. shader.Properties.Select(p => p.Kind == ShaderPropertyKind.Texture ? layer.Textures.GetValueOrDefault(p.Name) : null)]));
        }
        return [.. passes];
    }
}

public sealed class PostSettings
{
    public ExposureMode ExposureMode = ExposureMode.Fixed;
    public float ExposureDarkeningSpeed = 4, LowPercentile = 10, HighPercentile = 80;
    public float MeterCenterX = .5f, MeterCenterY = .6f, MeterRadius = .32f;
    public float ExposureCompensation, ExposureMinimum = -3, ExposureMaximum = 3, ExposureSpeed = 2;
    public Tonemapping Tonemapping = Tonemapping.None;
    public float BloomIntensity, BloomThreshold = 1, BloomScatter = 0.7f;
    public Vector4 BloomTint = Vector4.One;
    public float StreakIntensity, StreakThreshold = 2, StreakLength = 0.8f;
    public Vector4 StreakTint = new(0.45f, 0.65f, 1f, 1f);
    public float PostExposure, Contrast, Saturation;
    public Vector4 ColorFilter = Vector4.One;
    public float Temperature, Tint;
    public float VignetteIntensity, VignetteSmoothness = 0.4f;
    public Vector4 VignetteColor = new(0, 0, 0, 1);
    public float GrainIntensity;
    public bool IndirectOcclusion, HorizonSampling, ShowBentNormals;
    public float AmbientOcclusion, AmbientOcclusionRadius = 0.6f;
    public float CavityRidge, CavityValley, CavityWidth = 1.5f, CavityDistance = 80;
    public bool HasCavity => CavityRidge > 0 || CavityValley > 0;
    public float Reflections, ReflectionDistance = 25f;
    /// <summary>The fog volumes near the camera (<see cref="FogVolume"/>), drawn by the volumetric fog pass (even when the scene's own fog is off).</summary>
    public FogVolumeView[] FogVolumes = [];

    /// <summary>The beams and dots of the scene's lasers (<see cref="LightType.Laser"/>), drawn over the fog they shine through.</summary>
    public LaserFrame Lasers = LaserFrame.None;

    public float FogDensity, FogAnisotropy = 0.6f, FogIntensity = 1f, FogMaxDistance = 120f, FogBaseHeight, FogHeightFalloff, FogAmbient = 0.4f, FogDistant;
    public float FocusDistance = 10f, FocusRange = 2f, BlurSize;
    public Vector4 FogTint = Vector4.One;
    public bool FogLocalLights = true;
    public Antialiasing Antialiasing = Antialiasing.None;

    /// <summary>Sunbeams: how bright, how far they reach (0..1 of the way across the picture) and their tint.</summary>
    public float ShaftIntensity, ShaftLength = 0.75f;

    /// <summary>Close-range light from what the camera sees (<see cref="ScreenLightingOverride"/>): bounce strength and reach, contact shadows' strength (0..1) and length.</summary>
    public float ScreenBounce, ScreenBounceRadius = 3, ContactShadows, ContactLength = 0.6f;
    public Vector4 ShaftTint = Vector4.One;

    /// <summary>Lift, gamma and gain: colours (white: no change) and amounts (−1..1).</summary>
    public Vector4 LiftColor = Vector4.One, GammaColor = Vector4.One, GainColor = Vector4.One;
    public float Lift, Gamma, Gain;

    /// <summary>
    /// Up to two colour lookup tables (project paths) and how much of each: the second is applied after the first. Two, so that walking from one volume's table into
    /// another's fades from one grade to the other.
    /// </summary>
    public string? LookupA, LookupB;
    public float LookupAWeight, LookupBWeight;

    /// <summary>Dirt, drops and frost on the camera's lens (null: a clean lens).</summary>
    public LensOverlay? Overlay;

    /// <summary>How the camera's lens bends the picture (null: it doesn't). The view's projection must be the camera's own, which is wide enough for it.</summary>
    public LensBend? Bend;

    /// <summary>The lights the lens makes flares of.</summary>
    public FlareSource[] Flares = [];

    /// <summary>Air that bends what is seen through it.</summary>
    public Distortion.Shown[] Distortions = [];

    /// <summary>The camera's lens, when it is a physical one: it then sets the exposure (the volume's exposure compensation still counts) and, if asked, the depth of field.</summary>
    public LensSettings? Lens;

    /// <summary>The camera's picture profile, LUT and grade (null: none).</summary>
    public CameraGrade? CameraGrade;

    /// <summary>The camera's screen shaders (<see cref="Camera.ScreenShaders"/>), run in order over the finished picture: each with its values for the shader's properties.</summary>
    public ScreenPass[] ScreenShaders = [];

    public bool ShowExposure, ShowOcclusion;

    /// <summary>Show what temporal anti-aliasing kept of last frame (the TAA history debug view) instead of the picture.</summary>
    public bool ShowHistory;

    /// <summary>Nothing to do: the frame can be drawn straight to the screen, as without post-processing.</summary>
    public bool IsNeutral => !ShowExposure && !ShowOcclusion &&
        Lens is null && ExposureMode == ExposureMode.Fixed && ExposureCompensation == 0 && Tonemapping == Tonemapping.None && BloomIntensity <= 0 && StreakIntensity <= 0
        && PostExposure == 0 && Contrast == 0 && Saturation == 0 && ColorFilter == Vector4.One && Temperature == 0 && Tint == 0
        && VignetteIntensity <= 0 && GrainIntensity <= 0 && AmbientOcclusion <= 0 && !HasCavity && Reflections <= 0 && FogDensity <= 0 && BlurSize <= 0 && Antialiasing == Antialiasing.None
        && CameraGrade is null && !HasLiftGammaGain && LookupAWeight <= 0 && LookupBWeight <= 0 && Overlay is null && Flares.Length == 0 && Distortions.Length == 0 && ShaftIntensity <= 0 && ScreenShaders.Length == 0 && ScreenBounce <= 0 && ContactShadows <= 0 && FogVolumes.Length == 0 && Lasers.IsEmpty;

    /// <summary>Lift, gamma or gain changes something.</summary>
    public bool HasLiftGammaGain => Lift != 0 || Gamma != 0 || Gain != 0 || LiftColor != Vector4.One || GammaColor != Vector4.One || GainColor != Vector4.One;

    /// <summary>What the shader is given for lift, gamma and gain.</summary>
    public (Vector3 Lift, Vector3 Gamma, Vector3 Gain) LiftGammaGainTerms => LensEffects.LiftGammaGain(LiftColor, Lift, GammaColor, Gamma, GainColor, Gain);

    /// <summary>The sky and lights are drawn as raw light for the tonemapper to shape (rather than shaping the sky on its own).</summary>
    public bool TonemapsSky => Tonemapping != Tonemapping.None;

    /// <summary>White balance as a multiplier per colour: warmer adds red and takes blue; tint trades green for magenta.</summary>
    public Vector3 WhiteBalance
    {
        get
        {
            var (t, g) = (Math.Clamp(Temperature, -100, 100) / 100f, Math.Clamp(Tint, -100, 100) / 100f);
            return new Vector3(1 + 0.25f * t + 0.1f * g, 1 - 0.15f * g, 1 - 0.25f * t + 0.1f * g);
        }
    }

    /// <summary>
    /// Exposes for editing rather than for a shot: a scene that is exposed at all is metered from what this view shows, bright enough to work in, whatever its camera's lens
    /// is set to (and without that lens's depth of field and grain). <paramref name="stops"/> brightens or darkens it from there.
    /// </summary>
    public void ForEditing(float stops)
    {
        Bend = null;                               // straight lines, as this view's own projection draws them
        Overlay = null;                            // nothing on the lens of a view to work in
        ScreenShaders = [];                        // and none of the game camera's screen shaders: the scene as it is
        if (Lens is null && Tonemapping == Tonemapping.None && ExposureMode == ExposureMode.Fixed)
        {
            ExposureCompensation += stops;         // colours drawn as they are: only what the user asks for
            return;
        }
        // (The blades stay, so a light's flare looks as it will in the game.)
        Lens = new LensSettings(8, 1 / 125f, 100, 24, 24, Auto: true, MinEv: -6, MaxEv: 21, Speed: 3, Compensation: 1 + stops, DepthOfField: false, FocusDistance: 10)
        {
            Blades = Lens is { } lens ? lens.Blades : 6, BladeRotation = Lens?.BladeRotation ?? 0,
        };
        ExposureMode = ExposureMode.Fixed;
        (ExposureCompensation, PostExposure, BlurSize, GrainIntensity) = (0, 0, 0, 0);
        if (Tonemapping == Tonemapping.None) Tonemapping = Tonemapping.ACES;
    }

    /// <summary>Blends the scene's volumes for a camera at <paramref name="cameraPosition"/>, lowest priority first.</summary>
    public static PostSettings Blend(Scene scene, Vector3 cameraPosition, Antialiasing antialiasing = Antialiasing.None)
        => Blend(scene,cameraPosition,antialiasing,Guid.Empty);

    /// <summary>Resolve all lens effects from the camera rendering this view,
    /// including the selected camera preview. Unbound views use the main camera.</summary>
    public static PostSettings Blend(Scene scene, Vector3 cameraPosition, Antialiasing antialiasing, Guid cameraId)
    {
        var camera=(cameraId==Guid.Empty ? null : scene.Find(cameraId)?.Get<Camera>()) ?? Camera.MainIn(scene);
        var result = new PostSettings
        {
            Antialiasing = antialiasing, Lens = camera?.Lens, Overlay = camera?.Overlay, Bend = cameraId == Guid.Empty ? null : camera?.Bend,
            CameraGrade = camera?.Grade,
            Flares = LensEffects.Flares(scene),
            Distortions = Distortion.Near(scene, cameraPosition),
            ScreenShaders = ScreenPass.For(camera),
            FogVolumes = FogVolume.Near(scene, cameraPosition),
            Lasers = Laser.Frame(scene, cameraPosition, Water.Clock),
        };
        var volumes = scene.Active<Volume>().Where(v => v.Enabled)
            .OrderBy(v => v.Priority).ToList();
        foreach (var volume in volumes)
        {
            var k = Math.Clamp(volume.Weight, 0, 1) * volume.InfluenceAt(cameraPosition);
            if (k <= 0) continue;
            result.Apply(volume, k);
        }
        if (result.Lens is { } lens)
        {
            // A real lens: its aperture decides how much is out of focus (the volume's depth of field is replaced), and a high ISO is grainy.
            if (lens.DepthOfField) { result.FocusDistance = MathF.Max(lens.FocusDistance, 0.1f); result.BlurSize = 0.06f; result.FocusRange = 0; }
            if (result.Tonemapping == Tonemapping.None) result.Tonemapping = Tonemapping.ACES;   // a camera's film curve: the frame is light, and it is exposed and tonemapped like a photograph
            result.GrainIntensity = MathF.Max(result.GrainIntensity, Math.Clamp(MathF.Log2(MathF.Max(lens.Iso, 100f) / 100f) * 0.035f - 0.02f, 0, 0.35f));
        }
        return result;
    }

    /// <summary>What one volume alone does, at full strength wherever you stand: for previews of its effects.</summary>
    public static PostSettings FromVolume(Volume volume)
    {
        var result = new PostSettings();
        result.Apply(volume, 1);
        return result;
    }

    /// <summary>Blends one volume's active effects in with strength <paramref name="k"/> (0..1).</summary>
    void Apply(Volume volume, float k)
    {
        var result = this;
        {
            static float Mix(float a, float b, float t) => a + (b - a) * t;
            if (volume.Exposure is { Active: true } exposure)
            {
                result.ExposureMode = exposure.Mode; // switches (modes and curves don't blend), like HDRP's
                result.ExposureCompensation = Mix(result.ExposureCompensation, exposure.Compensation, k);
                result.ExposureMinimum = Mix(result.ExposureMinimum, exposure.Minimum, k);
                result.ExposureMaximum = Mix(result.ExposureMaximum, exposure.Maximum, k);
                result.ExposureSpeed = Mix(result.ExposureSpeed, exposure.Speed, k);
                result.ExposureDarkeningSpeed = Mix(result.ExposureDarkeningSpeed, exposure.DarkeningSpeed, k);
                result.LowPercentile = Mix(result.LowPercentile, exposure.LowPercentile, k);
                result.HighPercentile = Mix(result.HighPercentile, exposure.HighPercentile, k);
                result.MeterCenterX = Mix(result.MeterCenterX, exposure.MeterCenterX, k);
                result.MeterCenterY = Mix(result.MeterCenterY, exposure.MeterCenterY, k);
                result.MeterRadius = Mix(result.MeterRadius, exposure.MeterRadius, k);
            }
            if (volume.Tonemapping is { Active: true } tonemapping) result.Tonemapping = tonemapping.Mode;
            if (volume.Bloom is { Active: true } bloom)
            {
                result.BloomIntensity = Mix(result.BloomIntensity, MathF.Max(0, bloom.Intensity), k);
                result.BloomThreshold = Mix(result.BloomThreshold, MathF.Max(0, bloom.Threshold), k);
                result.BloomScatter = Mix(result.BloomScatter, Math.Clamp(bloom.Scatter, 0, 1), k);
                result.BloomTint = Vector4.Lerp(result.BloomTint, bloom.Tint, k);
            }
            if (volume.ColorAdjustments is { Active: true } color)
            {
                result.PostExposure = Mix(result.PostExposure, color.PostExposure, k);
                result.Contrast = Mix(result.Contrast, color.Contrast, k);
                result.Saturation = Mix(result.Saturation, color.Saturation, k);
                result.ColorFilter = Vector4.Lerp(result.ColorFilter, color.ColorFilter, k);
            }
            if (volume.WhiteBalance is { Active: true } balance)
            {
                result.Temperature = Mix(result.Temperature, balance.Temperature, k);
                result.Tint = Mix(result.Tint, balance.Tint, k);
            }
            if (volume.LiftGammaGain is { Active: true } lgg)
            {
                result.LiftColor = Vector4.Lerp(result.LiftColor, lgg.LiftColor, k);
                result.GammaColor = Vector4.Lerp(result.GammaColor, lgg.GammaColor, k);
                result.GainColor = Vector4.Lerp(result.GainColor, lgg.GainColor, k);
                result.Lift = Mix(result.Lift, Math.Clamp(lgg.Lift, -1, 1), k);
                result.Gamma = Mix(result.Gamma, Math.Clamp(lgg.Gamma, -1, 1), k);
                result.Gain = Mix(result.Gain, Math.Clamp(lgg.Gain, -1, 1), k);
            }
            if (volume.ColorLookup is { Active: true, Texture: { Length: > 0 } table } lookup) result.BlendLookup(table, Math.Clamp(lookup.Contribution, 0, 1), k);
            if (volume.Vignette is { Active: true } vignette)
            {
                result.VignetteIntensity = Mix(result.VignetteIntensity, Math.Clamp(vignette.Intensity, 0, 1), k);
                result.VignetteSmoothness = Mix(result.VignetteSmoothness, Math.Clamp(vignette.Smoothness, 0.01f, 1), k);
                result.VignetteColor = Vector4.Lerp(result.VignetteColor, vignette.Color, k);
            }
            if (volume.FilmGrain is { Active: true } grain) result.GrainIntensity = Mix(result.GrainIntensity, Math.Clamp(grain.Intensity, 0, 1), k);
            if (volume.Streaks is { Active: true } streaks)
            {
                result.StreakIntensity = Mix(result.StreakIntensity, MathF.Max(0, streaks.Intensity), k);
                result.StreakThreshold = Mix(result.StreakThreshold, MathF.Max(0, streaks.Threshold), k);
                result.StreakLength = Mix(result.StreakLength, Math.Clamp(streaks.Length, 0, 1), k);
                result.StreakTint = Vector4.Lerp(result.StreakTint, streaks.Tint, k);
            }
            if (volume.Cavity is { Active: true } cavity)
            {
                result.CavityRidge = Mix(result.CavityRidge, Math.Clamp(cavity.Ridge, 0, 4), k);
                result.CavityValley = Mix(result.CavityValley, Math.Clamp(cavity.Valley, 0, 4), k);
                result.CavityWidth = Mix(result.CavityWidth, Math.Clamp(cavity.Width, 1, 10), k);
                result.CavityDistance = Mix(result.CavityDistance, Math.Clamp(cavity.Distance, 1, 1000), k);
            }
            if (volume.AmbientOcclusion is { Active: true } occlusion)
            {
                result.IndirectOcclusion = occlusion.IndirectOnly;
                result.HorizonSampling = occlusion.HorizonSampling;
                result.AmbientOcclusion = Mix(result.AmbientOcclusion, Math.Clamp(occlusion.Intensity, 0, 4), k);
                result.AmbientOcclusionRadius = Mix(result.AmbientOcclusionRadius, Math.Clamp(occlusion.Radius, 0.05f, 5), k);
            }
            if (volume.ScreenSpaceReflections is { Active: true } reflections)
            {
                result.Reflections = Mix(result.Reflections, Math.Clamp(reflections.Intensity, 0, 1), k);
                result.ReflectionDistance = Mix(result.ReflectionDistance, Math.Clamp(reflections.MaxDistance, 1, 500), k);
            }
            if (volume.DepthOfField is { Active: true } focus)
            {
                result.FocusDistance = Mix(result.FocusDistance, MathF.Max(focus.FocusDistance, 0.1f), k);
                result.FocusRange = Mix(result.FocusRange, MathF.Max(focus.FocusRange, 0), k);
                result.BlurSize = Mix(result.BlurSize, Math.Clamp(focus.BlurSize, 0, 0.2f), k);
            }
            if (volume.ScreenLighting is { Active: true } screen)
            {
                result.ScreenBounce = Mix(result.ScreenBounce, MathF.Max(0, screen.Bounce), k);
                result.ScreenBounceRadius = Mix(result.ScreenBounceRadius, Math.Clamp(screen.Radius, 0.25f, 20), k);
                result.ContactShadows = Mix(result.ContactShadows, screen.ContactShadows ? 1 : 0, k);
                result.ContactLength = Mix(result.ContactLength, Math.Clamp(screen.ContactLength, 0.05f, 5), k);
            }
            if (volume.LightShafts is { Active: true } shafts)
            {
                result.ShaftIntensity = Mix(result.ShaftIntensity, MathF.Max(0, shafts.Intensity), k);
                result.ShaftLength = Mix(result.ShaftLength, Math.Clamp(shafts.Length, 0, 1), k);
                result.ShaftTint = Vector4.Lerp(result.ShaftTint, shafts.Tint, k);
            }
            if (volume.VolumetricFog is { Active: true } fog)
            {
                result.FogDensity = Mix(result.FogDensity, Math.Clamp(fog.Density, 0, 2), k);
                result.FogAnisotropy = Mix(result.FogAnisotropy, Math.Clamp(fog.Anisotropy, -0.95f, 0.95f), k);
                result.FogIntensity = Mix(result.FogIntensity, MathF.Max(0, fog.Intensity), k);
                result.FogMaxDistance = Mix(result.FogMaxDistance, Math.Clamp(fog.MaxDistance, 1, 2000), k);
                result.FogDistant = Mix(result.FogDistant, Math.Clamp(fog.Distant, 0, 1), k);
                result.FogBaseHeight = Mix(result.FogBaseHeight, fog.BaseHeight, k);
                result.FogHeightFalloff = Mix(result.FogHeightFalloff, Math.Clamp(fog.HeightFalloff, 0, 5), k);
                result.FogAmbient = Mix(result.FogAmbient, Math.Clamp(fog.Ambient, 0, 4), k);
                result.FogTint = Vector4.Lerp(result.FogTint, fog.Tint, k);
                result.FogLocalLights = fog.LocalLights;
            }
        }
    }

    /// <summary>
    /// Blends a lookup table in with strength <paramref name="k"/>: the same table as one already there blends its amount; a different one goes after it, the earlier
    /// fading as it comes in (a third pushes out the oldest).
    /// </summary>
    void BlendLookup(string table, float contribution, float k)
    {
        static float Mix(float a, float b, float t) => a + (b - a) * t;
        if (LookupA is null || LookupA == table && LookupB is null)
        {
            (LookupA, LookupAWeight) = (table, Mix(LookupA is null ? 0 : LookupAWeight, contribution, k));
            return;
        }
        if (LookupA == table)
        {
            LookupAWeight = Mix(LookupAWeight, contribution, k);
            LookupBWeight *= 1 - k;
            return;
        }
        if (LookupB is null || LookupB == table)
        {
            LookupBWeight = Mix(LookupB is null ? 0 : LookupBWeight, contribution, k);
            LookupB = table;
            if (LookupA != table) LookupAWeight *= 1 - k;
            return;
        }
        (LookupA, LookupAWeight) = (LookupB, LookupBWeight * (1 - k));
        (LookupB, LookupBWeight) = (table, contribution * k);
    }

    // ---------------------------------------------------------------- the shaders' sums, for previews

    /// <summary>What the frame's final step makes of one colour of scene light: <paramref name="uv"/> is where on the picture (0..1) it is, for the vignette. Leaves out bloom, occlusion and grain.</summary>
    public Vector3 Grade(Vector3 light, Vector2 uv)
    {
        var c = Vector3.Max(light, Vector3.Zero) * MathF.Pow(2, Math.Clamp(ExposureCompensation, -16, 16));
        if (VignetteIntensity > 0)
        {
            var d = new Vector2(MathF.Abs(uv.X - 0.5f), MathF.Abs(uv.Y - 0.5f)) * VignetteIntensity * 3f;
            var keep = MathF.Pow(Math.Clamp(1 - Vector2.Dot(d, d), 0, 1), VignetteSmoothness * 5f);
            c *= Vector3.Lerp(new Vector3(VignetteColor.X, VignetteColor.Y, VignetteColor.Z), Vector3.One, keep);
        }
        c *= WhiteBalance * new Vector3(ColorFilter.X, ColorFilter.Y, ColorFilter.Z) * MathF.Pow(2, Math.Clamp(PostExposure, -16, 16));
        var contrast = MathF.Max(0.01f, 1 + Contrast / 100f);
        c = new Vector3(MathF.Pow(c.X / 0.18f, contrast), MathF.Pow(c.Y / 0.18f, contrast), MathF.Pow(c.Z / 0.18f, contrast)) * 0.18f;
        var grey = Vector3.Dot(c, new Vector3(0.2126f, 0.7152f, 0.0722f));
        c = Vector3.Max(Vector3.Lerp(new Vector3(grey), c, MathF.Max(0, 1 + Saturation / 100f)), Vector3.Zero);
        c = new Vector3(Tonemap(Tonemapping, c.X), Tonemap(Tonemapping, c.Y), Tonemap(Tonemapping, c.Z));
        if (HasLiftGammaGain) c = LensEffects.ApplyLiftGammaGain(Vector3.Clamp(c, Vector3.Zero, Vector3.One), LiftGammaGainTerms);
        const float gamma = 1 / 2.2f;
        return new Vector3(MathF.Pow(Math.Clamp(c.X, 0, 1), gamma), MathF.Pow(Math.Clamp(c.Y, 0, 1), gamma), MathF.Pow(Math.Clamp(c.Z, 0, 1), gamma));
    }

    /// <summary>The share of a pixel's light that feeds the bloom, for a pixel whose brightest colour is <paramref name="brightness"/> (the shader's soft knee).</summary>
    public static float BloomFeed(float brightness, float threshold)
    {
        var knee = threshold * 0.5f + 1e-4f;
        var soft = Math.Clamp(brightness - threshold + knee, 0, 2 * knee);
        soft = soft * soft / (4 * knee);
        return Math.Clamp(MathF.Max(soft, brightness - threshold) / MathF.Max(brightness, 1e-4f), 0, 1);
    }

    /// <summary>The blur (0..1 of <paramref name="blurSize"/>) a surface <paramref name="depth"/> metres away gets, as the depth-of-field pass works it out.</summary>
    public static float FocusBlur(float depth, float focusDistance, float focusRange)
    {
        var x = MathF.Max(MathF.Abs(depth - focusDistance) - focusRange, 0) / MathF.Max(focusDistance * 0.5f, 1);
        return 1 - MathF.Exp(-x * 2);
    }

    /// <summary>The share of the picture that is fog by <paramref name="distance"/> metres (looking level at <paramref name="height"/>), as the fog thickens along the way.</summary>
    public float FogCover(float distance, float height = 0)
    {
        var sigma = FogDensity * MathF.Exp(-MathF.Max(height - FogBaseHeight, 0) * FogHeightFalloff);
        return 1 - MathF.Exp(-sigma * MathF.Min(distance, FogMaxDistance));
    }

    /// <summary>The curve the frame's tonemapper applies to one channel of light (the shaders do the same sums).</summary>
    public static float Tonemap(Tonemapping mode, float x) => mode switch
    {
        Tonemapping.ACES => Math.Clamp(x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f), 0, 1),
        Tonemapping.Neutral => x <= 0.6f ? MathF.Max(x, 0) : 0.6f + 0.4f * (1 - MathF.Exp(-(x - 0.6f) / 0.4f)),
        Tonemapping.AgX => AgxCurve(x),
        Tonemapping.PbrNeutral => PbrNeutralGrey(x),
        _ => Math.Clamp(x, 0, 1),
    };

    // The AgX-style curve (the shader's, for grey light): log2 of the light over [-12.47, 4.03] stops, a logistic S-curve of steepness 9 centred so that
    // middle grey (0.18) comes out as 0.18, then back to linear.
    const float AgxLow = -12.47f, AgxRange = 16.5f, AgxSteepness = 9f, AgxMiddle = 0.63055f;

    static float AgxCurve(float x)
    {
        var t = Math.Clamp((MathF.Log2(MathF.Max(x, 1e-10f)) - AgxLow) / AgxRange, 0, 1);
        float Logistic(float v) => 1 / (1 + MathF.Exp(-AgxSteepness * (v - AgxMiddle)));
        var (a, b) = (Logistic(0), Logistic(1));
        return MathF.Pow(Math.Clamp((Logistic(t) - a) / (b - a), 0, 1), 2.2f);
    }

    // Khronos PBR Neutral (its specification's sums) for grey light: shadows' toe offset, then highlights compressed from 0.76 up.
    static float PbrNeutralGrey(float x)
    {
        x = MathF.Max(x, 0);
        x -= x < 0.08f ? x - 6.25f * x * x : 0.04f;
        const float start = 0.8f - 0.04f, d = 1 - start;
        return x < start ? x : 1 - d * d / (x + d - start);
    }
}
