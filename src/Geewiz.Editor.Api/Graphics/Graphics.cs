using System.Numerics;
using System.Runtime.InteropServices;

namespace Geewiz.Editor;

/// <summary>A vertex with a colour, for <see cref="IRenderContext.DrawLines"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ColoredVertex(Vector3 Position, Vector4 Color);

/// <summary>
/// GPU drawing for viewports. Deliberately small for now: clear, and coloured lines in 3D.
/// </summary>
public interface IGraphics
{
    /// <summary>Physical pixels per logical pixel (2 on Retina). Size render textures with it to stay sharp.</summary>
    float PixelDensity { get; }

    /// <summary>
    /// An offscreen image to render into and show with <see cref="Gui.Viewport"/>. Released when disposed,
    /// or automatically when the extension that created it unloads.
    /// </summary>
    RenderTexture CreateRenderTexture();
}

public abstract class RenderTexture : IDisposable
{
    public abstract int Width { get; }
    public abstract int Height { get; }

    /// <summary>
    /// Resizes the texture to <paramref name="width"/>×<paramref name="height"/> pixels if needed, then runs
    /// <paramref name="draw"/> with it as the render target.
    /// </summary>
    public abstract void Render(int width, int height, Action<IRenderContext> draw);

    public abstract void Dispose();
}

public interface IRenderContext
{
    int Width { get; }
    int Height { get; }

    /// <summary>Clears colour (RGBA, 0..1) and depth.</summary>
    void Clear(Vector4 color);

    /// <summary>
    /// Draws line segments: vertices 0-1, 2-3, ... Transformed by <paramref name="viewProjection"/>
    /// (System.Numerics conventions, e.g. <c>view * projection</c>). Depth-tested; alpha-blended.
    /// </summary>
    void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection);

    /// <summary>
    /// Like <see cref="DrawLines(ReadOnlySpan{ColoredVertex}, Matrix4x4)"/>, drawn over everything instead when <paramref name="depthTest"/> is false.
    /// A context that can't do that draws them depth-tested.
    /// </summary>
    void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection, bool depthTest) => DrawLines(vertices, viewProjection);

    /// <summary>
    /// Draws a mesh at <paramref name="world"/> in a flat <paramref name="color"/>, lit by <paramref name="lighting"/>.
    /// Back faces are culled, so meshes need counter-clockwise front faces (all built-in primitives do).
    /// </summary>
    void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting);

    /// <summary>
    /// Draws a mesh with a surface <paramref name="shader"/>. <paramref name="values"/> holds one value per
    /// shader property, in the shader's order (a float uses X). A shader the GPU rejects draws in magenta,
    /// with the error in <see cref="Shader.CompileError"/>.
    /// </summary>
    /// <param name="textures">For each of the shader's properties in order: the image for texture ones (null: its fallback colour).</param>
    void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default);

    /// <summary>
    /// Renders the shadow casters' depth as seen by the light into the shadow map that following
    /// <see cref="DrawMesh(Mesh, Matrix4x4, Shader, ReadOnlySpan{Vector4}, in RenderView, bool)"/> calls with
    /// <paramref name="shadow"/> in their <see cref="RenderView"/> sample.
    /// </summary>
    void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters);

    /// <summary>
    /// Renders shadow maps for point, spot, area and mesh lights (index i is <see cref="LocalLight.ShadowIndex"/> i),
    /// replacing the last ones: all-around maps from each light's centre, up to <see cref="Lighting.MaxLocalShadows"/>.
    /// </summary>
    void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters);

    /// <summary>
    /// Ink lines over what's been drawn: <paramref name="objects"/> are the scene's solid meshes; those with
    /// <see cref="OutlineObject.Strength"/> above 0 get lines, the rest only hide lines behind them.
    /// </summary>
    void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects);

    /// <summary>
    /// Finishes a frame drawn with <see cref="RenderView.Hdr"/>: turns its light into the picture (ambient
    /// occlusion, exposure, bloom, colour grading, tonemapping, vignette, grain, anti-aliasing). Draw anything
    /// that shouldn't be affected (gizmos, grids) after it. <paramref name="solids"/> are the scene's solid
    /// meshes, for ambient occlusion.
    /// </summary>
    void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids);

    /// <summary>
    /// Captures the surroundings of a point into a reflection cube: <paramref name="drawFace"/> is called six times
    /// with the view to draw (as light: <see cref="RenderView.Hdr"/>), once for each direction. Slot 0 is the sky's
    /// reflection; 1 to <see cref="ReflectionProbe.Maximum"/> are the scene's probes.
    /// </summary>
    void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace);

    /// <summary>Which reflections the meshes drawn next show: the sky's, or a probe's blended over it.</summary>
    void UseProbe(in ProbeUse probe);

    /// <summary>
    /// Before drawing a frame with <see cref="RenderView.Reflections"/>: draws the solid meshes' normals and depth, so
    /// glossy surfaces can find what's on screen to reflect (they read last frame's picture).
    /// </summary>
    void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings);

    /// <summary>Fills the background with a sky (call right after <see cref="Clear"/>, before meshes).</summary>
    void DrawSky(in SkyView sky, Matrix4x4 viewProjection);

    /// <summary>
    /// Forgets what earlier frames left behind (the last picture screen-space reflections read, adapted exposure), for when a
    /// different scene starts. Returns false where nothing is kept between frames.
    /// </summary>
    bool ResetHistory() => false;

    /// <summary>
    /// Draws one particle system's particles as camera-facing (or stretched) squares: depth-tested against what's drawn,
    /// not hiding anything behind them. Call after the meshes, so they blend over them. Does nothing where there's no GPU.
    /// </summary>
    void DrawParticles(ParticleBatch batch, in RenderView view) { }
}

/// <summary>
/// A scene's sky to draw: a gradient, a flat colour or a physical atmosphere; volumetric clouds; and the discs
/// of directional lights (suns, moons).
/// </summary>
public readonly record struct SkyView(bool Gradient, Vector3 Top, Vector3 Horizon, Vector3 Ground, Vector3 Flat, float Sharpness,
    CelestialBody[] Bodies, PhysicalSkyView? Physical = null, CloudView? Clouds = null)
{
    /// <summary>
    /// A scene's sky. Each enabled directional light with Show In Sky draws a disc where its light comes from;
    /// the main one also lights the atmosphere and clouds.
    /// </summary>
    /// <summary>What the sky pass writes: finished colours, or light for post-processing to finish.</summary>
    public SkyOutput Output { get; init; }

    public static SkyView From(Scene scene, Lighting lighting, float time = 0, SkyOutput output = SkyOutput.Display)
    {
        var environment = scene.Environment;
        static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
        var sun = -Vector3.Normalize(lighting.Direction);
        PhysicalSkyView? physical = null;
        Atmosphere? atmosphere = null;
        if (environment.Sky == SkyMode.Physical)
        {
            atmosphere = Atmosphere.From(environment);
            physical = new PhysicalSkyView(atmosphere, atmosphere.Apparent(sun), lighting.SunLight * Atmosphere.SkyBrightness,
                MathF.Pow(2, Math.Clamp(environment.Exposure, -10, 10)));
        }
        var bodies = scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Light>())
            .Where(l => l.Enabled && l.Kind == LightType.Directional && l.ShowInSky)
            .Take(MaxBodies).Select(l => CelestialBody.From(l, atmosphere)).ToList();
        if (scene.Universe.UseUniverse)
            bodies.AddRange(UniverseSky.Bodies(scene, atmosphere).Take(MaxBodies - bodies.Count));
        return new SkyView(environment.Sky == SkyMode.Gradient, Rgb(environment.SkyTop), Rgb(environment.SkyHorizon), Rgb(environment.SkyGround),
            Rgb(environment.SkyColor), Math.Clamp(environment.HorizonSharpness, 0.1f, 20f), bodies.ToArray(), physical,
            CloudView.From(environment, lighting, time, GraphicsSettings.Current)) { Output = output };
    }

    /// <summary>Suns and moons drawn at once.</summary>
    public const int MaxBodies = 4;
}

/// <summary>
/// Display: finished colours (no post-processing). Linear: the same picture as light, for a frame without a
/// tonemapper. Raw: the sky's light itself, for the frame's tonemapper to shape with everything else.
/// </summary>
public enum SkyOutput { Display, Linear, Raw }

/// <summary>
/// A directional light's disc in the sky. Colours are in the sky's units (the physical sky's light before
/// exposure, or display colours for the others), already dimmed by the air in front of it.
/// </summary>
/// <param name="Direction">Towards the disc (lifted by refraction in a physical sky).</param>
/// <param name="CosRadius">Cosine of the disc's radius.</param>
/// <param name="LimbDarkening">How much darker its edge is, 0..1.</param>
/// <param name="Flattening">Its height ÷ width (refraction squashes it near the horizon).</param>
/// <param name="FlareCos">Cosine of how far its glow reaches.</param>
public readonly record struct CelestialBody(Vector3 Direction, Vector3 DiscColor, float CosRadius, float LimbDarkening, float Flattening,
    Vector3 FlareColor, float FlareCos, float FlareFalloff)
{
    public static CelestialBody From(Light light, Atmosphere? atmosphere)
    {
        var towards = -light.Entity!.Transform.Forward();
        var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * MathF.Max(0, light.Intensity);
        var disc = color * new Vector3(light.SurfaceTint.X, light.SurfaceTint.Y, light.SurfaceTint.Z) * MathF.Max(0, light.SurfaceBrightness);
        var flare = color * new Vector3(light.FlareTint.X, light.FlareTint.Y, light.FlareTint.Z) * MathF.Max(0, light.FlareStrength);
        var flattening = 1f;
        if (atmosphere is not null)
        {
            // Seen through the air: dimmed and reddened low down, lifted and squashed by refraction.
            var air = atmosphere.SunTransmittance(atmosphere.Apparent(towards));
            if (atmosphere.Refraction) flattening = Atmosphere.SunFlattening(towards);
            towards = atmosphere.Apparent(towards);
            disc *= air * Atmosphere.SkyBrightness * 0.6f;
            flare *= air * Atmosphere.SkyBrightness * 0.15f;
        }
        else disc *= 2.5f;
        var radius = float.DegreesToRadians(Math.Clamp(light.AngularDiameter, 0.05f, 60f) / 2);
        var flareRadius = float.DegreesToRadians(Math.Clamp(light.FlareSize, 0.1f, 180f));
        return new CelestialBody(towards, disc, MathF.Cos(radius), Math.Clamp(light.LimbDarkening, 0, 1), flattening,
            flare, MathF.Cos(flareRadius), Math.Clamp(light.FlareFalloff, 0.5f, 64f));
    }
}

/// <summary>Projects the real-scale Universe catalogue into a surface scene's local east/up/north sky.</summary>
public static class UniverseSky
{
    static readonly UniverseModel Solar = SolarSystem.Create();

    public static Vector3? DirectionToSun(Scene scene) => DirectionTo(scene, Solar.Find("sun"));

    public static IEnumerable<CelestialBody> Bodies(Scene scene, Atmosphere? atmosphere = null)
    {
        var anchor = Solar.Find(scene.Universe.Body) ?? Solar.Find("earth")!;
        var observer = scene.Universe.Position(Solar);
        var star = Solar["sun"];
        return Solar.Bodies.Where(b => b != anchor && b.Kind != CelestialKind.Rings)
            .Select(body => (Body: body, View: CelestialObservation.From(body, observer, star, scene.Universe.JulianDate)))
            .Where(x => x.View.DistanceKm > x.Body.RadiusKm && x.View.AngularDiameterDegrees >= .002)
            .OrderByDescending(x => x.View.AngularDiameterDegrees)
            .Select(x => Disc(scene, x.Body, x.View, atmosphere));
    }

    static CelestialBody Disc(Scene scene, global::Geewiz.CelestialBody body, CelestialObservation view, Atmosphere? atmosphere)
    {
        var direction = LocalDirection(scene, view.Direction);
        var baseColor = Colour(body) * (float)(body.Kind == CelestialKind.Star ? 1 : .12 + .88 * view.IlluminatedFraction);
        var disc = baseColor * (body.Kind == CelestialKind.Star ? Atmosphere.SkyBrightness * .6f : 1.8f);
        var flare = body.Kind == CelestialKind.Star ? baseColor * Atmosphere.SkyBrightness * .12f : Vector3.Zero;
        var flattening = 1f;
        if (atmosphere is not null)
        {
            var air = atmosphere.SunTransmittance(atmosphere.Apparent(direction));
            if (atmosphere.Refraction) flattening = Atmosphere.SunFlattening(direction);
            direction = atmosphere.Apparent(direction);
            disc *= air;
            flare *= air;
        }
        var radius = float.DegreesToRadians((float)Math.Clamp(view.AngularDiameterDegrees, .002, 60) / 2);
        return new CelestialBody(direction, disc, MathF.Cos(radius), body.Kind == CelestialKind.Star ? .6f : .15f, flattening,
            flare, MathF.Cos(float.DegreesToRadians(body.Kind == CelestialKind.Star ? 8 : .1f)), 4);
    }

    static Vector3? DirectionTo(Scene scene, global::Geewiz.CelestialBody? body)
    {
        if (!scene.Universe.UseUniverse || body is null) return null;
        var observer = scene.Universe.Position(Solar);
        return LocalDirection(scene, (body.Position(scene.Universe.JulianDate) - observer).Normalized);
    }

    static Vector3 LocalDirection(Scene scene, Vector3d icrf)
    {
        var anchor = Solar.Find(scene.Universe.Body) ?? Solar["earth"];
        if (scene.Universe.Mode == UniverseAnchorMode.Space)
            return Vector3.Normalize(new Vector3((float)icrf.X, (float)icrf.Z, (float)-icrf.Y));
        var local = anchor.FrameAt(scene.Universe.JulianDate).ToLocal(icrf);
        var lat = scene.Universe.Latitude * Astro.DegToRad;
        var lon = scene.Universe.Longitude * Astro.DegToRad;
        var east = new Vector3d(-Math.Sin(lon), Math.Cos(lon), 0);
        var up = new Vector3d(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
        var north = new Vector3d(-Math.Sin(lat) * Math.Cos(lon), -Math.Sin(lat) * Math.Sin(lon), Math.Cos(lat));
        var result = new Vector3((float)Vector3d.Dot(local, east), (float)Vector3d.Dot(local, up), (float)-Vector3d.Dot(local, north));
        return result.LengthSquared() > 0 ? Vector3.Normalize(result) : Vector3.UnitY;
    }

    static Vector3 Colour(global::Geewiz.CelestialBody body) => body.Id switch
    {
        "sun" => new(1f, .97f, .88f), "mercury" => new(.55f, .52f, .48f), "venus" => new(1f, .78f, .45f),
        "earth" => new(.25f, .5f, 1f), "mars" => new(1f, .35f, .16f), "jupiter" => new(.9f, .7f, .52f),
        "saturn" => new(1f, .83f, .55f), "uranus" => new(.48f, .92f, 1f), "neptune" => new(.25f, .42f, 1f),
        _ => new(.78f, .8f, .84f)
    };
}

/// <summary>A physically simulated sky to draw: the atmosphere, where the main light's sun appears, and how bright it all is.</summary>
/// <param name="SunIlluminance">The sunlight above the atmosphere (the light's colour × intensity × <see cref="Atmosphere.SkyBrightness"/>).</param>
/// <param name="Exposure">Multiplies the sky's light before it's turned into display colours.</param>
public sealed record PhysicalSkyView(Atmosphere Atmosphere, Vector3 SunDirection, Vector3 SunIlluminance, float Exposure);

/// <summary>
/// Volumetric clouds for one frame: the layer's shape (shared with surface shaders for cloud shadows) and how
/// it's lit. Light colours are in the sky's units.
/// </summary>
/// <param name="Wind">How far the wind has carried the clouds, metres (x, z).</param>
/// <param name="ShadowStrength">How dark their shadows on the scene are (0: none).</param>
/// <param name="SunDirection">Towards the main light.</param>
/// <param name="Steps">Samples through the clouds per pixel.</param>
public readonly record struct CloudView(float Coverage, float Density, float Base, float Thickness, float Size, float Detail, Vector2 Wind,
    float ShadowStrength, float SilverLining, Vector3 SunDirection, Vector3 SunColor, Vector3 Ambient, int Steps)
{
    /// <summary>A scene's clouds at a time (seconds, for the wind), or null when it has none.</summary>
    public static CloudView? From(EnvironmentSettings environment, Lighting lighting, float time, GraphicsSettings settings)
    {
        if (!environment.Clouds) return null;
        var sun = -Vector3.Normalize(lighting.Direction);
        var heading = float.DegreesToRadians(environment.WindDirection);
        var wind = -new Vector2(MathF.Sin(heading), -MathF.Cos(heading)) * environment.WindSpeed * time; // the pattern moves with the wind
        var bottom = MathF.Max(environment.CloudBase, 1);
        var thickness = MathF.Max(environment.CloudThickness, 10);
        Vector3 sunColor, ambient;
        if (environment.Sky == SkyMode.Physical)
        {
            // Lit by sunlight that has crossed the air down to the clouds, and by the sky around them.
            var atmosphere = Atmosphere.From(environment);
            var apparent = atmosphere.Apparent(sun);
            var light = lighting.SunLight * Atmosphere.SkyBrightness;
            sunColor = light * atmosphere.SunTransmittance(apparent, (bottom + thickness * 0.5f) / 1000f) * 1.2f;
            ambient = atmosphere.Radiance(Vector3.UnitY, apparent, bottom / 1000f) * light * 1.6f + atmosphere.NightLight;
        }
        else
        {
            sunColor = lighting.Color * 12f;
            ambient = Vector3.Lerp(new Vector3(environment.SkyTop.X, environment.SkyTop.Y, environment.SkyTop.Z),
                new Vector3(environment.SkyHorizon.X, environment.SkyHorizon.Y, environment.SkyHorizon.Z), 0.5f) * 1.15f;
        }
        return new CloudView(Math.Clamp(environment.CloudCoverage, 0, 1), MathF.Max(0, environment.CloudDensity), bottom, thickness,
            MathF.Max(environment.CloudSize, 50), Math.Clamp(environment.CloudDetail, 0, 1), wind,
            environment.CloudShadows ? Math.Clamp(environment.CloudShadowStrength, 0, 1) : 0, Math.Clamp(environment.CloudSilverLining, 0, 0.9f),
            sun, sunColor, ambient, settings.CloudSteps);
    }

    /// <summary>
    /// How much of the main light gets through the clouds to a point (1: none blocked), with the same sums as
    /// the shaders' cloud shadows: four samples up through the layer towards the sun.
    /// </summary>
    public float ShadowAt(Vector3 point)
    {
        if (ShadowStrength <= 0 || SunDirection.Y <= 0.01f) return 1;
        var depth = 0f;
        for (var i = 0; i < 4; i++)
        {
            var height = Base + Thickness * (i + 0.5f) / 4;
            var at = point + SunDirection * ((height - point.Y) / SunDirection.Y);
            depth += DensityAt(new Vector2(at.X, at.Z), height, withDetail: false);
        }
        depth *= CloudShaderCode.ExtinctionPerMetre * Thickness / 4 / SunDirection.Y * 0.6f;
        return float.Lerp(1, MathF.Exp(-depth), ShadowStrength);
    }

    /// <summary>The cloud density at a point: the CPU twin of the shaders' <c>CloudDensityAt</c> (nearest-texel lookups).</summary>
    public float DensityAt(Vector2 xz, float height, bool withDetail = true)
    {
        var f = (height - Base) / Thickness;
        if (f is <= 0 or >= 1) return 0;
        var moved = xz + Wind;
        var weather = Lookup(new Vector3(moved.X / (Size * 5), moved.Y / (Size * 5), 0.37f)).Weather; // GLSL: vec3(xz / size, 0.37)
        var coverage = Math.Clamp(Coverage + (weather - 0.5f) * 0.8f, 0, 1);
        static float Smooth(float a, float b, float x) { var t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
        var profile = Smooth(0, 0.1f, f) * Smooth(1, 0.45f, f);
        if (profile <= 1 - coverage) return 0;
        var q = new Vector3(moved.X, height * 1.6f, moved.Y) / Size;
        var d = Lookup(q).Shape * profile - (1 - coverage);
        if (d <= 0) return 0;
        d /= MathF.Max(coverage, 0.05f);
        if (!withDetail) return d * Density;
        var detail = Lookup(q * 2.3f + new Vector3(0.31f, 0.17f, 0.73f)).Detail;
        d -= detail * Detail * 0.4f * (1 - d);
        return MathF.Max(d, 0) * Density;
    }

    static (float Shape, float Weather, float Detail) Lookup(Vector3 uvw)
    {
        var n = CloudNoise.Size;
        int Index(float v) => ((int)MathF.Floor(v * n) % n + n) % n;
        var i = ((Index(uvw.Z) * n + Index(uvw.Y)) * n + Index(uvw.X)) * 4;
        var t = CloudNoise.Texture;
        return (t[i] / 255f, t[i + 1] / 255f, t[i + 2] / 255f);
    }
}

/// <summary>Fog for <see cref="RenderView"/>: things fade into <see cref="Color"/> with distance from the camera.</summary>
/// <param name="Extinction">Atmosphere fog: how much each colour fades per metre (blue first, so distance turns things blue).</param>
/// <param name="SunColor">Atmosphere fog: the colour looking towards the sun (<see cref="Color"/> is looking away).</param>
/// <param name="SunDirection">Atmosphere fog: towards the sun.</param>
public readonly record struct FogView(FogMode Mode, Vector3 Color, float Start, float End, float Density,
    Vector3 Extinction = default, Vector3 SunColor = default, Vector3 SunDirection = default)
{
    /// <summary>A scene's fog, or null when it has none. With a physical sky, fog matching the sky takes its horizon colour.</summary>
    public static FogView? From(EnvironmentSettings environment, Lighting? lighting = null, bool rawSky = false)
    {
        if (environment.Fog == FogMode.Off) return null;
        var color = environment.EffectiveFogColor();
        var (towards, extinction, sun) = (color, new Vector3(MathF.Max(0, environment.FogDensity)), Vector3.UnitY);
        if (environment.Sky == SkyMode.Physical && lighting is { } l)
        {
            var atmosphere = Atmosphere.From(environment);
            sun = atmosphere.Apparent(-l.Direction);
            var (away, toward) = atmosphere.HorizonColors(-l.Direction, l.SunLight, MathF.Pow(2, Math.Clamp(environment.Exposure, -10, 10)), rawSky);
            if (environment.FogMatchesSky || environment.Fog == FogMode.Atmosphere) (color, towards) = (away, toward);
            extinction = atmosphere.GroundExtinctionPerMetre(environment.AtmosphereFogScale);
        }
        return new FogView(environment.Fog, color, MathF.Max(0, environment.FogStart),
            MathF.Max(environment.FogStart + 0.01f, environment.FogEnd), MathF.Max(0, environment.FogDensity), extinction, towards, sun);
    }

    /// <summary>How much fog at a distance: 0 none, 1 completely (the same sums the shaders do).</summary>
    public float Amount(float distance) => Mode switch
    {
        FogMode.Linear => Math.Clamp((distance - Start) / (End - Start), 0, 1),
        FogMode.Exponential => 1 - MathF.Exp(-Density * distance),
        FogMode.ExponentialSquared => 1 - MathF.Exp(-MathF.Pow(Density * distance, 2)),
        FogMode.Atmosphere => 1 - MathF.Exp(-(Extinction.X + Extinction.Y + Extinction.Z) / 3 * distance),
        _ => 0,
    };
}

/// <summary>The reflections a mesh shows: a probe's (slot 1 and up; 0: none), by <paramref name="Weight"/> over the sky's.</summary>
/// <param name="Sky">The sky's reflection cube has been captured (else a few colours stand in for it).</param>
/// <param name="BoxProjection">Line reflections up with the probe's box, as if it were the room's walls.</param>
public readonly record struct ProbeUse(bool Sky, int Slot = 0, float Weight = 0, Vector3 Position = default, Vector3 BoxMin = default, Vector3 BoxMax = default,
    bool BoxProjection = false, float Intensity = 1);

/// <summary>A solid mesh for <see cref="IRenderContext.DrawOutlines"/>, with its ink settings (Strength 0: no ink, it just hides lines).</summary>
/// <param name="Id">Tells objects apart (1..255), so a line between two objects is told from one within an object.</param>
public readonly record struct OutlineObject(Mesh Mesh, Matrix4x4 World, Vector4 Color, float Width, float Strength, float CreaseAngle,
    float DepthSensitivity, bool InnerLines, bool ThinWithDistance, int Id);

/// <summary>A mesh that blocks light, for <see cref="IRenderContext.RenderShadowMap"/>.</summary>
public readonly record struct ShadowCaster(Mesh Mesh, Matrix4x4 World);

/// <summary>One shadow detail level: the box the light sees for one slice of the camera's view.</summary>
/// <param name="End">Where the slice ends: metres in front of the camera.</param>
/// <param name="TexelWorldSize">Metres per shadow-map pixel (surfaces are pushed out by about this, against acne).</param>
/// <param name="Bias">Depth bias, in shadow-map depth units.</param>
public readonly record struct ShadowCascade(Matrix4x4 LightViewProjection, float End, float TexelWorldSize, float Bias);

/// <summary>
/// A directional light's shadow: up to four cascades (detail levels by distance, all the same resolution, near
/// ones covering less ground) and how shadows look.
/// </summary>
/// <param name="Blend">How much of each cascade (0..0.5) fades into the next.</param>
/// <param name="FadeStart">Metres from the camera where shadows start fading out; gone at the last cascade's end.</param>
/// <param name="Taps">Soft shadow samples across (2, 4 or 6); far cascades use fewer.</param>
public readonly record struct ShadowView(ShadowCascade[] Cascades, int Resolution, float Strength, bool Soft, float Blend = 0.2f, float FadeStart = float.MaxValue, int Taps = 4)
{
    /// <summary>The nearest cascade's box.</summary>
    public Matrix4x4 LightViewProjection => Cascades[0].LightViewProjection;

    /// <summary>
    /// Cascades for a camera: its view from <paramref name="ends"/>[i − 1] to <paramref name="ends"/>[i] metres
    /// (the first from its near plane) is wrapped in a sphere, and the light's box is fitted around it, snapped to
    /// whole texels. The sphere's size doesn't change as the camera turns, so shadow edges stay still.
    /// </summary>
    /// <param name="reach">How far behind each box (towards the light) casters still count, in metres.</param>
    public static ShadowCascade[] FitCascades(Vector3 lightDirection, Matrix4x4 cameraViewProjection, IReadOnlyList<float> ends, int resolution, float bias, float reach = 50f)
    {
        var camera = RenderView.CameraPositionOf(cameraViewProjection);
        var forward = RenderView.ForwardOf(cameraViewProjection);
        Matrix4x4.Invert(cameraViewProjection, out var inverse);
        // The four corner rays of the view, as (near point, far point) and their depths along the view.
        var rays = new (Vector3 Near, Vector3 Far)[4];
        var i = 0;
        foreach (var (x, y) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var n = Vector4.Transform(new Vector4(x, y, 0, 1), inverse);
            var f = Vector4.Transform(new Vector4(x, y, 1, 1), inverse);
            rays[i++] = (new Vector3(n.X, n.Y, n.Z) / n.W, new Vector3(f.X, f.Y, f.Z) / f.W);
        }
        float DepthOf(Vector3 p) => Vector3.Dot(p - camera, forward);
        Vector3 At((Vector3 Near, Vector3 Far) ray, float depth)
        {
            var (dn, df) = (DepthOf(ray.Near), DepthOf(ray.Far));
            return ray.Near + (ray.Far - ray.Near) * ((depth - dn) / MathF.Max(df - dn, 1e-5f));
        }

        var nearPlane = DepthOf(rays[0].Near);
        var cascades = new ShadowCascade[ends.Count];
        var start = nearPlane;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var c = 0; c < ends.Count; c++)
        {
            var end = MathF.Max(ends[c], start + 0.01f);
            for (var r = 0; r < 4; r++) (corners[r], corners[r + 4]) = (At(rays[r], start), At(rays[r], end));
            var center = Vector3.Zero;
            foreach (var p in corners) center += p / 8;
            var radius = 0f;
            foreach (var p in corners) radius = MathF.Max(radius, Vector3.Distance(p, center));
            radius = MathF.Ceiling(radius * 16) / 16; // steady against float noise as the camera moves

            var matrix = FitSphere(lightDirection, center, radius, resolution, reach);
            var texel = radius * 2 / resolution;
            var depthRange = radius * 2 + reach;
            cascades[c] = new ShadowCascade(matrix, end, texel, bias / depthRange * 0.5f + 0.00005f);
            start = end;
        }
        return cascades;
    }

    /// <summary>A light box around a sphere, its centre snapped to whole texels so edges don't shimmer.</summary>
    public static Matrix4x4 FitSphere(Vector3 lightDirection, Vector3 center, float radius, int resolution, float reach)
    {
        lightDirection = Vector3.Normalize(lightDirection);
        var size = MathF.Max(radius * 2, 0.01f);
        var up = MathF.Abs(lightDirection.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, lightDirection, up);
        var texel = size / resolution;
        var local = Vector3.Transform(center, view);
        local = new Vector3(MathF.Round(local.X / texel) * texel, MathF.Round(local.Y / texel) * texel, local.Z);
        Matrix4x4.Invert(view, out var inverse);
        center = Vector3.Transform(local, inverse);

        var back = radius + reach; // casters up to `reach` beyond the sphere, towards the light, still cast
        var eye = center - lightDirection * back;
        var lightView = Matrix4x4.CreateLookAt(eye, center, up);
        return lightView * Matrix4x4.CreateOrthographic(size, size, 0.01f, back + radius);
    }

    /// <summary>
    /// The box a directional light needs to cover <paramref name="distance"/> metres of what the camera sees:
    /// centred ahead of the camera, along the light, snapped to whole shadow-map texels so edges don't shimmer
    /// as the camera moves.
    /// </summary>
    public static Matrix4x4 Fit(Vector3 lightDirection, Vector3 cameraPosition, Vector3 cameraForward, float distance, int resolution)
    {
        lightDirection = Vector3.Normalize(lightDirection);
        var size = MathF.Max(distance, 1f);
        var center = cameraPosition + Vector3.Normalize(cameraForward) * size * 0.45f;
        var up = MathF.Abs(lightDirection.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;

        var view = Matrix4x4.CreateLookAt(Vector3.Zero, lightDirection, up);
        var texel = size / resolution;
        var local = Vector3.Transform(center, view);
        local = new Vector3(MathF.Round(local.X / texel) * texel, MathF.Round(local.Y / texel) * texel, local.Z);
        Matrix4x4.Invert(view, out var inverse);
        center = Vector3.Transform(local, inverse);

        var depth = size * 2;
        var eye = center - lightDirection * depth;
        var lightView = Matrix4x4.CreateLookAt(eye, center, up);
        var projection = Matrix4x4.CreateOrthographic(size, size, 0.05f, depth * 2);
        return lightView * projection;
    }
}

/// <summary>What every mesh drawn in one view shares.</summary>
/// <param name="Time">Seconds, for animated shaders.</param>
/// <param name="Shadow">The main light's shadow, if it casts one (render it first with <see cref="IRenderContext.RenderShadowMap"/>).</param>
/// <param name="Fog">The scene's fog, if any.</param>
/// <param name="Clouds">The scene's clouds, if any (surfaces get their shadows).</param>
/// <param name="Reflections">Screen-space reflections: how strongly glossy surfaces show last frame's on-screen reflections (0: off).</param>
/// <param name="Hdr">Draw light itself (linear, brighter than white allowed) for <see cref="IRenderContext.PostProcess"/> to finish, not finished colours.</param>
/// <param name="Origin">
/// The point the frame's geometry is drawn relative to (see <see cref="OriginFor"/>): world matrices are rebased by it on their way to the GPU, and the
/// shadow cascades are fitted in this space, so nothing is transformed at its full distance from the world's centre.
/// </param>
/// <param name="RelativeViewProjection">
/// The view-projection for positions relative to <paramref name="Origin"/>, built without ever adding the camera's world position in (exact at any distance).
/// When null it is worked out from <paramref name="ViewProjection"/>, which is as precise as that matrix was.
/// </param>
public readonly record struct RenderView(Matrix4x4 ViewProjection, Vector3 CameraPosition, Lighting Lighting, float Time, ShadowView? Shadow = null, FogView? Fog = null, CloudView? Clouds = null, bool Hdr = false, float Reflections = 0,
    Vector3 Origin = default, Matrix4x4? RelativeViewProjection = null)
{
    /// <summary>How far apart the render origin's snapped positions are, metres: big enough that it rarely moves, small enough that nothing near the camera is far from it.</summary>
    public const float OriginStep = 256f;

    /// <summary>The render origin for a camera at <paramref name="eye"/>: the eye snapped to a coarse grid, so the origin holds still while the camera moves (shadow maps stay steady) and every rebasing sum is exact.</summary>
    public static Vector3 OriginFor(Vector3 eye) =>
        new(MathF.Round(eye.X / OriginStep) * OriginStep, MathF.Round(eye.Y / OriginStep) * OriginStep, MathF.Round(eye.Z / OriginStep) * OriginStep);

    /// <summary>The view-projection for positions relative to <see cref="Origin"/>.</summary>
    public Matrix4x4 RelativeVP => RelativeViewProjection ?? Matrix4x4.CreateTranslation(Origin) * ViewProjection;

    /// <summary>A world matrix with its position taken relative to <see cref="Origin"/> (a small, exact sum: positions and the origin are both multiples of the same coarse units).</summary>
    public Matrix4x4 Rebase(Matrix4x4 world)
    {
        world.M41 -= Origin.X;
        world.M42 -= Origin.Y;
        world.M43 -= Origin.Z;
        return world;
    }

    /// <summary>The direction the view looks, from its view-projection matrix.</summary>
    public static Vector3 ForwardOf(Matrix4x4 viewProjection)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return -Vector3.UnitZ;
        var near = Vector4.Transform(new Vector4(0, 0, 0.1f, 1), inverse);
        var far = Vector4.Transform(new Vector4(0, 0, 0.9f, 1), inverse);
        var direction = new Vector3(far.X, far.Y, far.Z) / far.W - new Vector3(near.X, near.Y, near.Z) / near.W;
        return direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : -Vector3.UnitZ;
    }

    /// <summary>The camera position hidden in a view-projection matrix (far away behind the view for orthographic ones).</summary>
    public static Vector3 CameraPositionOf(Matrix4x4 viewProjection)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return Vector3.Zero;
        // The eye is the one point a perspective projection sends to w = 0.
        var eye = Vector4.Transform(new Vector4(0, 0, 1, 0), inverse);
        if (MathF.Abs(eye.W) > 1e-6f) return new Vector3(eye.X, eye.Y, eye.Z) / eye.W;
        var near = Vector4.Transform(new Vector4(0, 0, -1, 1), inverse);
        var far = Vector4.Transform(new Vector4(0, 0, 1, 1), inverse);
        var n = new Vector3(near.X, near.Y, near.Z) / near.W;
        var f = new Vector3(far.X, far.Y, far.Z) / far.W;
        return n - Vector3.Normalize(f - n) * 1000f;
    }
}

/// <summary>A point or spot light, for shaders.</summary>
/// <param name="Color">Colour × intensity.</param>
/// <param name="Direction">Spot lights: where the cone points. Zero for point lights.</param>
/// <param name="CosOuter">Spot lights: cosine of half the cone angle (light fades to nothing there).</param>
/// <param name="CosInner">Spot lights: cosine where the fade starts.</param>
public readonly record struct LocalLight(Vector3 Position, Vector3 Color, float Range, Vector3 Direction, float CosOuter, float CosInner)
{
    /// <summary>The light's shape, for lighting from its nearest point: a point, a rectangle, a sphere, a box or a capsule.</summary>
    public LightShape Shape { get; init; }

    /// <summary>The shape's orientation (unit vectors) and half-size along each: rectangle in X/Y facing −Z, capsule along Y (X is its radius).</summary>
    public Vector3 AxisX { get; init; } = Vector3.UnitX;
    public Vector3 AxisY { get; init; } = Vector3.UnitY;
    public Vector3 AxisZ { get; init; } = Vector3.UnitZ;
    public Vector3 Extents { get; init; }

    /// <summary>Rectangles light both sides (mesh lights) rather than just the front (area lights).</summary>
    public bool TwoSided { get; init; }

    /// <summary>Which of the up-to-4 local shadow maps it casts into, or −1.</summary>
    public int ShadowIndex { get; init; } = -1;
    public float ShadowStrength { get; init; }

    /// <summary>How wide the light is, for soft shadows (0: hard).</summary>
    public float ShadowSoftness { get; init; }
    public float ShadowBias { get; init; }
    public int ShadowResolution { get; init; } = 512;

    /// <summary>The light's own object, which doesn't block its light.</summary>
    public Guid Entity { get; init; }
}

public enum LightShape { Point, Rectangle, Sphere, Box, Capsule }

/// <summary>An extra directional light (a second sun, a moon): its direction of travel and its colour × intensity.</summary>
public readonly record struct DirectionalLight(Vector3 Direction, Vector3 Color);

/// <summary>
/// The main directional light plus ambient fill, up to <see cref="MaxExtraSuns"/> more directional lights (they add light without shadows),
/// and up to <see cref="MaxLocalLights"/> point and spot lights.
/// </summary>
/// <param name="Direction">The way the light travels (e.g. downward for a sun overhead). Normalized when used.</param>
public readonly record struct Lighting(Vector3 Direction, Vector3 Color, Vector3 Ambient)
{
    public const int MaxLocalLights = 8;

    /// <summary>Directional lights besides the main one that light things at once (so four in all).</summary>
    public const int MaxExtraSuns = Shaders.MaxExtraSuns;

    /// <summary>
    /// The directional lights after the main one, in scene order: each adds its light from its direction, with no shadow and no tint from the sky
    /// (a moon, a second sun, a coloured fill). Only the first <see cref="MaxExtraSuns"/> are used.
    /// </summary>
    public DirectionalLight[] Suns { get; init; } = [];

    public LocalLight[] Locals { get; init; } = [];

    /// <summary>Ambient light on surfaces facing down; <see cref="Ambient"/> is for those facing up. Unset: a darker <see cref="Ambient"/>.</summary>
    public Vector3? AmbientBelow { get; init; }

    /// <summary>Soft light from above and to the side, for views with no light in the scene.</summary>
    public static Lighting Default => new(new Vector3(-0.35f, -0.85f, -0.4f), new Vector3(0.9f), new Vector3(0.28f, 0.29f, 0.32f));

    /// <summary>
    /// A scene's lights: its first active directional light (or <see cref="Default"/> if it has no lights at all,
    /// so there's always something to see by) and its first point and spot lights.
    /// </summary>
    /// <param name="rawSky">The frame has its own tonemapper, so reflections of a physical sky are its light itself.</param>
    public static Lighting From(Scene? scene, bool rawSky = false)
    {
        var lights = scene?.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Light>()).Where(l => l.Enabled).ToList() ?? [];
        var (ambientSky, ambientGround) = scene?.Environment.AmbientLight() ?? (Default.Ambient, Default.Ambient * 0.4f);
        if (lights.Count == 0 && (scene is null || UniverseSky.DirectionToSun(scene) is null))
        {
            var unlit = Default with { Ambient = ambientSky, AmbientBelow = ambientGround, SunLight = Default.Color };
            return scene is null ? unlit : unlit.WithReflections(scene.Environment, rawSky);
        }

        static Vector3 Rgb(Light l) => new Vector3(l.Color.X, l.Color.Y, l.Color.Z) * l.Intensity;
        var directionals = lights.Where(l => l.Kind == LightType.Directional).ToList();
        var sun = directionals.FirstOrDefault();
        var suns = directionals.Skip(1).Take(MaxExtraSuns).Select(l => new DirectionalLight(l.Entity!.Transform.Forward(), Rgb(l))).ToArray();
        var shadowIndex = 0;
        var locals = lights.Where(l => l.Kind != LightType.Directional).Take(MaxLocalLights)
            .Select(l => Local(l, l.Shadows != ShadowMode.None && shadowIndex < MaxLocalShadows ? shadowIndex++ : -1))
            .ToArray();
        if (sun is null)
        {
            var virtualDirection = UniverseSky.DirectionToSun(scene!) is { } towards ? -towards : -Vector3.UnitY;
            var sunlight = UniverseSky.DirectionToSun(scene!) is null ? Vector3.Zero : new Vector3(1f, .97f, .9f) * 1.15f;
            var virtualColor = sunlight;
            var virtualEnvironment = scene!.Environment;
            if (virtualEnvironment.Sky == SkyMode.Physical)
            {
                var atmosphere = Atmosphere.From(virtualEnvironment);
                virtualColor *= atmosphere.SunTint(-virtualDirection);
                if (virtualEnvironment.Ambient == AmbientMode.Sky)
                {
                    var (sky, ground) = atmosphere.AmbientLight(-virtualDirection, sunlight);
                    (ambientSky, ambientGround) = (sky * virtualEnvironment.AmbientIntensity, ground * virtualEnvironment.AmbientIntensity);
                }
            }
            return new Lighting(virtualDirection, virtualColor, ambientSky) { Locals = locals, AmbientBelow = ambientGround, SunLight = sunlight }.WithReflections(virtualEnvironment, rawSky);
        }

        var direction = sun.Entity!.Transform.Forward();
        var sunLight = Rgb(sun);
        var color = sunLight;
        var environment = scene!.Environment;
        if (environment.Sky == SkyMode.Physical)
        {
            // The physical sky colours the sunlight (gold, then red, low in the sky) and the ambient light.
            var atmosphere = Atmosphere.From(environment);
            color = sunLight * atmosphere.SunTint(-direction);
            if (environment.Ambient == AmbientMode.Sky)
            {
                var (sky, ground) = atmosphere.AmbientLight(-direction, sunLight);
                var intensity = MathF.Max(0, environment.AmbientIntensity);
                (ambientSky, ambientGround) = (sky * intensity, ground * intensity);
            }
        }
        return new Lighting(direction, color, ambientSky) { Locals = locals, Suns = suns, AmbientBelow = ambientGround, SunLight = sunLight }
            .WithReflections(environment, rawSky);
    }

    /// <summary>The surroundings shiny surfaces reflect (linear): straight up, at the horizon, and the ground.</summary>
    public Vector3 SkyTop { get; init; } = new(0.25f, 0.35f, 0.6f);
    public Vector3 SkyHorizon { get; init; } = new(0.5f, 0.6f, 0.75f);
    public Vector3 SkyGround { get; init; } = new(0.09f, 0.085f, 0.08f);

    Lighting WithReflections(EnvironmentSettings environment, bool rawSky)
    {
        static Vector3 Rgb(Vector4 c) => Atmosphere.Linear(new Vector3(c.X, c.Y, c.Z));
        switch (environment.Sky)
        {
            case SkyMode.Gradient:
                return this with { SkyTop = Rgb(environment.SkyTop), SkyHorizon = Rgb(environment.SkyHorizon), SkyGround = Rgb(environment.SkyGround) };
            case SkyMode.Physical:
                var (top, horizon, ground) = Atmosphere.From(environment)
                    .ReflectionColors(-Direction, SunLight, MathF.Pow(2, Math.Clamp(environment.Exposure, -10, 10)), rawSky);
                return this with { SkyTop = top, SkyHorizon = horizon, SkyGround = ground };
            default:
                var flat = Rgb(environment.SkyColor);
                return this with { SkyTop = flat, SkyHorizon = flat, SkyGround = flat * 0.6f };
        }
    }

    /// <summary>The main light's colour × intensity before the atmosphere tints it (what reaches the top of the sky).</summary>
    public Vector3 SunLight { get; init; }

    /// <summary>Point, spot, area and mesh lights that can cast shadows at once.</summary>
    public const int MaxLocalShadows = 4;

    /// <summary>A point, spot, area or mesh light, for shaders: its colour, reach, shape and shadow.</summary>
    static LocalLight Local(Light light, int shadowIndex)
    {
        var entity = light.Entity!;
        var world = entity.Transform.WorldMatrix();
        Matrix4x4.Decompose(world, out var scale, out var rotation, out var position);
        scale = Vector3.Abs(scale);
        var (x, y, z) = (Vector3.Transform(Vector3.UnitX, rotation), Vector3.Transform(Vector3.UnitY, rotation), Vector3.Transform(Vector3.UnitZ, rotation));
        var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * light.Intensity;
        var range = MathF.Max(light.Range, 0.01f);
        var half = float.DegreesToRadians(Math.Clamp(light.SpotAngle, 1f, 179f) / 2);

        var local = light.Kind == LightType.Spot
            ? new LocalLight(position, color, range, entity.Transform.Forward(), MathF.Cos(half), MathF.Cos(half * 0.8f))
            : new LocalLight(position, color, range, Vector3.Zero, -1, -1);
        local = local with { AxisX = x, AxisY = y, AxisZ = z, Entity = entity.Id };
        float size;
        switch (light.Kind)
        {
            case LightType.Area:
                local = local with { Shape = LightShape.Rectangle, Extents = new Vector3(light.AreaSize.X * scale.X / 2, light.AreaSize.Y * scale.Y / 2, 0) };
                size = MathF.Max(light.AreaSize.X * scale.X, light.AreaSize.Y * scale.Y);
                break;
            case LightType.Mesh:
                local = MeshShape(local, entity.Get<MeshRenderer>()?.Shape ?? PrimitiveShape.Sphere, scale);
                size = 2 * MathF.Max(local.Extents.X, MathF.Max(local.Extents.Y, local.Extents.Z));
                break;
            default:
                size = MathF.Max(0, light.Radius) * 2;
                break;
        }
        if (shadowIndex < 0) return local;
        return local with
        {
            ShadowIndex = shadowIndex,
            ShadowStrength = Math.Clamp(light.ShadowStrength, 0, 1),
            ShadowSoftness = light.Shadows == ShadowMode.Soft ? MathF.Max(size, 0.25f) * Math.Clamp(light.ShadowBlur, 0, 10) : 0,
            ShadowBias = MathF.Max(0, light.ShadowBias),
            ShadowResolution = Math.Min((int)light.ShadowResolution, 1024),
        };
    }

    /// <summary>A mesh light's shape from its primitive and scale (planes and quads glow from both sides).</summary>
    static LocalLight MeshShape(LocalLight light, PrimitiveShape shape, Vector3 scale) => shape switch
    {
        PrimitiveShape.Cube => light with { Shape = LightShape.Box, Extents = scale * 0.5f },
        PrimitiveShape.Capsule or PrimitiveShape.Cylinder => light with
        {
            Shape = LightShape.Capsule,
            Extents = new Vector3(0.5f * MathF.Max(scale.X, scale.Z), MathF.Max(0, scale.Y - 0.5f * MathF.Max(scale.X, scale.Z)), 0),
        },
        // A plane lies in X/Z facing up: as a rectangle its "facing" axis is Y.
        PrimitiveShape.Plane => light with { Shape = LightShape.Rectangle, AxisY = light.AxisZ, AxisZ = light.AxisY, Extents = new Vector3(5 * scale.X, 5 * scale.Z, 0), TwoSided = true },
        PrimitiveShape.Quad => light with { Shape = LightShape.Rectangle, Extents = new Vector3(0.5f * scale.X, 0.5f * scale.Y, 0), TwoSided = true },
        _ => light with { Shape = LightShape.Sphere, Extents = new Vector3(0.5f * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), 0, 0) },
    };

    /// <summary>
    /// Every active directional light in the scene, in scene order. The first is the main one (shadows, sky tint, fog); the next
    /// <see cref="MaxExtraSuns"/> light things too; any more are left out.
    /// </summary>
    public static IReadOnlyList<Light> DirectionalLights(Scene? scene) =>
        scene?.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Light>()).Where(l => l.Enabled && l.Kind == LightType.Directional).ToList() ?? [];

    /// <summary>The light that casts shadows: the first active directional light with shadows on, if any.</summary>
    public static Light? ShadowCaster(Scene? scene) =>
        scene?.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<Light>())
            .FirstOrDefault(l => l.Enabled && l.Kind == LightType.Directional) is { Shadows: not ShadowMode.None } light ? light : null;
}

public static class Viewports
{
    /// <summary>The largest size with the given width/height <paramref name="aspect"/> that fits in <paramref name="area"/>.</summary>
    public static Vector2 Fit(Vector2 area, float aspect)
    {
        if (area.X <= 0 || area.Y <= 0 || aspect <= 0) return Vector2.Zero;
        return area.X / area.Y > aspect ? new Vector2(area.Y * aspect, area.Y) : new Vector2(area.X, area.X / aspect);
    }
}

/// <summary>Mouse input over a <see cref="Gui.Viewport"/> this frame.</summary>
/// <param name="Hovered">The mouse is over the viewport.</param>
/// <param name="Active">A mouse button was pressed on the viewport and is still held (a drag in progress).</param>
/// <param name="MousePosition">Relative to the viewport's top-left corner, in logical pixels.</param>
/// <param name="MouseDelta">Movement since last frame, in logical pixels.</param>
/// <param name="Scroll">Mouse-wheel / trackpad scroll this frame (positive = away from the user).</param>
public readonly record struct ViewportInput(
    bool Hovered, bool Active, Vector2 MousePosition, Vector2 MouseDelta,
    bool LeftDown, bool RightDown, bool MiddleDown, float Scroll, KeyModifiers Modifiers, bool Clicked,
    Vector2 Origin = default); // the image's top-left in the editor window
