using System.Numerics;
using System.Runtime.CompilerServices;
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

    /// <summary>A texture for the game's own camera (the Game view): the same as <see cref="CreateRenderTexture"/> unless another renderer (Vulkan) was asked to draw it.</summary>
    RenderTexture CreateGameTexture() => CreateRenderTexture();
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

    /// <summary>Shown with hard pixel edges when drawn larger than it is (each pixel a square: a pixelated look), rather than smoothly blended.</summary>
    public virtual bool Sharp { get; set; }

    public abstract void Dispose();
}

public interface IRenderContext
{
    /// <summary>Whether a cascade of the sun's shadow map still holds the picture drawn with this stamp (see <see cref="ShadowView.Stamps"/>).</summary>
    bool HoldsSunShadow(int face, long stamp) => false;

    /// <summary>Uses the scene depth buffer for effects. Only ink still needs a CPU solid list.</summary>
    bool UsesSceneDepth => false;

    /// <summary>Whether the backend can combine this grid with the sky and sun on the GPU.</summary>
    bool CanRelightProbes(ProbeData data) => false;

    /// <summary>Subpixel offset for temporal reconstruction on this render target, in pixels.</summary>
    Vector2 TemporalJitter(Guid camera) => Vector2.Zero;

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
    /// Draws many copies of a mesh in one call, each at its own world matrix (a uniform scale is assumed for lighting), with a surface <paramref name="shader"/>
    /// as <see cref="DrawMesh(Mesh, Matrix4x4, Shader, ReadOnlySpan{Vector4}, in RenderView, bool, ReadOnlySpan{string})"/> does. A context with no instancing draws them one by one.
    /// </summary>
    void DrawMeshInstanced(Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default)
    {
        foreach (var world in worlds) DrawMesh(mesh, world, shader, values, view, receiveShadows, textures);
    }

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

    /// <summary>Identity of the backing reflection textures, shared by views using the same device.</summary>
    object ReflectionCacheKey => this;

    /// <summary>
    /// Captures the surroundings of a point into a reflection cube: <paramref name="drawFace"/> is called six times
    /// with the view to draw (as light: <see cref="RenderView.Hdr"/>), once for each direction. Slot 0 is the sky's
    /// reflection; 1 to <see cref="ReflectionProbe.Maximum"/> are the scene's probes.
    /// </summary>
    void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace);

    /// <summary>
    /// Draws a water's mirror image: <paramref name="draw"/> draws the scene as seen in the water (a view flipped about its surface, as light) into a texture of its own, at half
    /// the target's size; nothing below <paramref name="clipHeight"/> is drawn. False (and nothing drawn) where this isn't supported.
    /// </summary>
    bool CapturePlanar(float clipHeight, Action draw) => false;

    /// <summary>Whether the following draws read the mirror image (the water it was made for).</summary>
    void UsePlanar(bool on) { }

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
    /// An object drawn this frame, named by <paramref name="key"/> (the same object from frame to frame, such as its renderer component), with its mesh and
    /// place: where it has moved since the last frame, for temporal anti-aliasing to follow it instead of smearing it. Optional: a context may ignore it.
    /// </summary>
    void DrawMotion(object key, Mesh mesh, Matrix4x4 world, in RenderView view) { }
    void DrawCrowdMotion(AnimatedCrowd crowd, Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, in RenderView view) { }

    /// <summary>Lays the scene's fog over the sky, as much as over a surface at the far edge of the view (after the sky, before meshes).</summary>
    void DrawSkyFog(in FogView fog, in RenderView view) { }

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

    /// <summary>Draws a line or trail, as <see cref="DrawParticles"/> does particles.</summary>
    void DrawRibbon(RibbonBatch batch, in RenderView view) { }
}

/// <summary>A baked grid of light probes for the shaders: the data (uploaded as a 3D texture when it changes), how much it replaces the sky's ambient, and how far in from its edge it is at full strength.</summary>
public sealed record ProbeGridView(ProbeData Data, float Strength, float Fade)
{
    public bool GpuRelight { get; init; }
}

/// <summary>The wind: where it blows towards (a unit vector along the ground), how hard it pushes, how fast it goes (metres per second) and how gusty it is.</summary>
public readonly record struct WindView(Vector3 Direction, float Strength, float Speed, float Gustiness);

/// <summary>
/// A solid thing drawn as many copies (trees, rocks), given to the passes that need the scene's depth and normals (fog, ambient occlusion, depth of field), which would otherwise
/// see straight through them. The matrices are in the world, as the copies are handed to the main pass (the passes draw them relative to the frame's render origin themselves); <paramref name="Mask"/> is as for <see cref="ShadowCaster.Mask"/>
/// (the leaves of cards are cut out of it).
/// </summary>
public readonly record struct InstancedSolid(Mesh Mesh, Matrix4x4[] Worlds, int Count, string? Mask = null);

/// <summary>Something that pushes plants aside: where it is (relative to the frame's render origin, like the geometry), how far it reaches and how hard it pushes.</summary>
public readonly record struct BenderView(Vector3 Position, float Radius, float Strength);

/// <summary>The camera is under water: the surface's world height, how much of each colour of light the water takes away per metre, and how strongly caustics show. Surfaces below the surface are dimmed and tinted by their depth and lit with the sun's focused lines.</summary>
public readonly record struct UnderwaterView(float Level, Vector3 Absorption, float Caustics);

/// <summary>
/// A scene's sky to draw: a gradient, a flat colour or a physical atmosphere; volumetric clouds; and the discs
/// of directional lights (suns, moons).
/// </summary>
public readonly record struct SkyView(bool Gradient, Vector3 Top, Vector3 Horizon, Vector3 Ground, Vector3 Flat, float Sharpness,
    SkyDisc[] Bodies, PhysicalSkyView? Physical = null, CloudView? Clouds = null)
{
    /// <summary>Planets and moons close or big enough to draw as lit spheres (nearest first). Everything smaller is a disc or a point in <see cref="Bodies"/>.</summary>
    public SkySphere[] Spheres { get; init; }

    /// <summary>The stars and the Milky Way behind everything, when the scene is anchored in the Universe (null otherwise).</summary>
    public StarField? Stars { get; init; }

    /// <summary>Seconds, for what moves by itself in space: a star's boiling face, twinkling, an aurora.</summary>
    public float Time { get; init; }

    /// <summary>Whether planets or stars are drawn at all (they have a shader of their own).</summary>
    public bool HasUniverse => Spheres is { Length: > 0 } || Stars is { Strength: > 0 };

    /// <summary>How many of the first <see cref="Bodies"/> are the scene's directional lights.</summary>
    public int LightBodies { get; init; }

    /// <summary>
    /// The sky without the lights' own discs (their glow stays). For the picture reflections are read from: surfaces already get each light's highlight directly, with its
    /// shadow, so a disc in that picture would show the sun a second time, through whatever stands in front of it.
    /// </summary>
    public SkyView WithoutLightDiscs()
    {
        var lights = LightBodies;
        return this with { Bodies = Bodies.Select((body, i) => i < lights ? body with { DiscColor = Vector3.Zero } : body).ToArray() };
    }

    /// <summary>The viewer floats in space: there is no ground, so nothing is hidden below a horizon and there is no sky of air.</summary>
    public bool Space { get; init; }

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
            physical = new PhysicalSkyView(atmosphere, atmosphere.Apparent(sun), lighting.SunLight * atmosphere.SkyScale,
                MathF.Pow(2, Math.Clamp(environment.Exposure, -10, 10)), environment.SkyViewLut);
        }
        var bodies = scene.Active<ILightSource>()
            .Where(l => l.Enabled && l.Kind == LightType.Directional && l.ShowInSky)
            .Take(MaxBodies).Select(l => SkyDisc.From(l, atmosphere)).ToList();
        var lights = bodies.Count;
        if (scene.Universe.UseUniverse && Lighting.DirectionalLights(scene).FirstOrDefault() is { ShowInSky: true } && lights > 0)
        {
            // The scene's main light is the Universe's star, which is drawn below at its true size: a second disc of the light's own would stick out behind it and show round a moon that eclipses it.
            bodies[0] = bodies[0] with { DiscColor = Vector3.Zero, FlareColor = bodies[0].FlareColor * UniverseSky.SunVisible(scene) };
        }
        SkySphere[] spheres = [];
        StarField? stars = null;
        var space = false;
        if (scene.Universe.UseUniverse)
        {
            space = scene.Universe.Mode == UniverseAnchorMode.Space;
            spheres = UniverseSpheres.Build(scene, space ? null : atmosphere);
            bodies.AddRange(UniverseDiscs.Bodies(scene, atmosphere, spheres).Take(MaxBodies - bodies.Count));
        }
        stars = StarField.For(scene, time);
        // In space there is no air: the background is black (stars and bodies are drawn over it).
        if (space)
            return new SkyView(true, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 1, bodies.ToArray()) { Output = output, Spheres = spheres, Stars = stars, Space = true, LightBodies = lights, Time = time };
        return new SkyView(environment.Sky == SkyMode.Gradient, Rgb(environment.SkyTop), Rgb(environment.SkyHorizon), Rgb(environment.SkyGround),
            Rgb(environment.SkyColor), Math.Clamp(environment.HorizonSharpness, 0.1f, 20f), bodies.ToArray(), physical,
            CloudView.From(environment, lighting, time, GraphicsSettings.Current)) { Output = output, Spheres = spheres, Stars = stars, LightBodies = lights, Time = time };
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
public readonly record struct SkyDisc(Vector3 Direction, Vector3 DiscColor, float CosRadius, float LimbDarkening, float Flattening,
    Vector3 FlareColor, float FlareCos, float FlareFalloff)
{
    public static SkyDisc From(ILightSource light, Atmosphere? atmosphere)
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
            // On the sky's own scale (a physical sky is dimmer than the display constant), so the disc and its glow keep their place against it.
            var scale = Vector3.Dot(atmosphere.SkyScale, new Vector3(0.2126f, 0.7152f, 0.0722f));
            if (atmosphere.PhysicalSkyLight)
            {
                // As bright as the sun is: its light spread over its own small patch of sky. Against a white card it lights head on that is π over the disc's solid
                // angle (about 46,000 for our sun), on the sky's scale. Bloom keeps it from flooding the frame (it caps what it takes from one pixel).
                var half = float.DegreesToRadians(Math.Clamp(light.AngularDiameter, 0.05f, 60f) / 2);
                disc *= air * atmosphere.SkyScale / (MathF.Tau * (1 - MathF.Cos(half)));
            }
            else disc *= air * scale * 0.6f;
            flare *= air * scale * 0.15f;
        }
        else disc *= 2.5f;
        var radius = float.DegreesToRadians(Math.Clamp(light.AngularDiameter, 0.05f, 60f) / 2);
        var flareRadius = float.DegreesToRadians(Math.Clamp(light.FlareSize, 0.1f, 180f));
        return new SkyDisc(towards, disc, MathF.Cos(radius), Math.Clamp(light.LimbDarkening, 0, 1), flattening,
            flare, MathF.Cos(flareRadius), Math.Clamp(light.FlareFalloff, 0.5f, 64f));
    }
}

/// <summary>
/// A planet, moon or star close enough (or big enough) in the sky to draw as a real lit sphere: its phase, terminator, surface, atmosphere, rings and shadows come
/// from the geometry, not from a texture of a disc. Directions are the scene's sky axes (x east, y up, −z north on a surface).
/// </summary>
/// <param name="RadiusRatio">The body's radius divided by its distance: the sphere's size on the sky, kept as a ratio because the numbers (billions of km) don't fit a float otherwise.</param>
/// <param name="Style">See <see cref="BodyLook"/>.</param>
/// <param name="Params">Surface: feature scale, contrast, polar cap start, cloud cover.</param>
/// <param name="Atmosphere">Colour of the glow of its air and its height as a share of the radius.</param>
/// <param name="Light">Radiance of the lit surface, the Sun's angular radius seen from here (radians), and the ring's inner and outer radius in planet radii (0: no rings).</param>
/// <param name="Shine">Direction to the parent planet, and how much light it reflects onto the dark side (earthshine).</param>
/// <param name="Occluder0">Another body that can shade this one (an eclipse): its centre's offset in km from this body's, and its radius in km. Radius 0: none.</param>
public readonly record struct SkySphere(Vector3 Direction, float RadiusRatio, float RadiusKm, float DistanceKm, int Style, Vector3 Axis, Vector3 Prime, Vector3 Sun,
    Vector3 ColorA, Vector3 ColorB, Vector4 Params, Vector4 Atmosphere, Vector4 Light, Vector4 Shine, Vector4 Occluder0, Vector4 Occluder1)
{
    /// <summary>The most ring bands a planet can have in the sky pass.</summary>
    public const int MaxRingBands = 8;

    /// <summary>The ring bands, in planet radii: inner edge, outer edge, opacity (x, y, z; w unused). Unused entries have no opacity.</summary>
    public Vector4[] RingBands { get; init; } = new Vector4[MaxRingBands];

    /// <summary>What colour each band reflects.</summary>
    public Vector3[] RingColors { get; init; } = new Vector3[MaxRingBands];

    /// <summary>The surface's seed, relief, sea level and city lights (see <see cref="BodyLook"/>).</summary>
    public Vector4 More { get; init; } = new(1, 1, .5f, 0);

    /// <summary>Its storms, craters and aurora.</summary>
    public Vector4 Extra { get; init; } = new(.5f, .5f, 0, 0);

    /// <summary>The colour of its bare ground, where it has a simulated surface.</summary>
    public Vector3 ColorC { get; init; }

    /// <summary>The simulated surface it is drawn from, or null when it is painted from noise.</summary>
    public PlanetSurface? Surface { get; init; }

    /// <summary>The colour of the light that reaches the viewer from it: its star's, through any air the viewer looks out of.</summary>
    public Vector3 Tint { get; init; } = Vector3.One;

    /// <summary>The viewer stands on this planet: only its rings are drawn (the planet is the ground), as an arch across the sky.</summary>
    public bool RingsOnly { get; init; }
}

/// <summary>The stars and Milky Way: fixed on the celestial sphere (ICRF), turned into the scene's sky by the Universe.</summary>
/// <param name="IcrfX">Where the ICRF x axis points in the sky (so a sky direction can be turned back into a direction among the stars).</param>
/// <param name="Look">How the stars are generated.</param>
public readonly record struct StarField(float Strength, Vector3 IcrfX, Vector3 IcrfY, Vector3 IcrfZ, Starfield? Look = null)
{
    /// <summary>A scene's stars: always there in the Universe, and in any other scene that asks for them as a backdrop.</summary>
    public static StarField? For(Scene scene, float time = 0)
    {
        var stars = scene.Universe.Stars;
        if (!scene.Universe.UseUniverse && !stars.Backdrop || stars.Brightness <= 0) return null;
        // The sky's own turn (how it is set, and how fast it drifts), then where the Universe says the celestial sphere is; without the Universe, straight up is its north.
        var turn = Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(stars.Turn + stars.TurnSpeed * time), float.DegreesToRadians(stars.Tilt), 0);
        Vector3 Axis(Vector3 v)
        {
            v = Vector3.Transform(v, turn);
            return scene.Universe.UseUniverse ? UniverseSky.LocalDirection(scene, Vector3d.From(v)) : v;
        }
        return new StarField(stars.Brightness, Axis(Vector3.UnitX), Axis(Vector3.UnitY), Axis(Vector3.UnitZ), stars);
    }
}

/// <summary>Chooses and describes the bodies drawn as spheres (see <see cref="SkySphere"/>).</summary>
public static class UniverseSpheres
{
    public const int Max = UniverseShaderCode.MaxSpheres;

    /// <summary>The smallest a body is drawn as a sphere, radius in degrees (about 3 pixels across): smaller ones are discs and points.</summary>
    const float MinimumRadiusDegrees = .07f;

    /// <summary>The Sun stays a glowing disc until it is big (seen from Mercury it is 1.2°).</summary>
    const float SunMinimumRadiusDegrees = 1f;

    /// <summary>In space, with no air to glow round it, it is drawn with its corona from much further.</summary>
    const float SunMinimumInSpaceDegrees = .08f;

    public static bool DrawnAsSphere(CelestialBody body, CelestialObservation view, bool space = false) =>
        view.AngularDiameterDegrees / 2 >= (body.Kind == CelestialKind.Star ? space ? SunMinimumInSpaceDegrees : SunMinimumRadiusDegrees : MinimumRadiusDegrees);

    public static SkySphere[] Build(Scene scene, Atmosphere? atmosphere)
    {
        var universe = UniverseSky.ModelFor(scene);
        var jd = scene.Universe.JulianDate;
        var snapshot = UniverseSky.Snapshot(universe, jd);
        var observer = scene.Universe.Position(universe);
        var sun = universe.Star;
        var sunPosition = snapshot.Position(sun);
        var standing = UniverseSky.StandingOn(scene);
        var space = scene.Universe.Mode == UniverseAnchorMode.Space;

        var chosen = universe.Bodies.Where(b => b != standing && b.Kind != CelestialKind.Rings)
            .Select(b => (Body: b, View: CelestialObservation.From(b, snapshot.Position(b), observer, sun, sunPosition)))
            .Where(x => x.View.DistanceKm > x.Body.RadiusKm * 1.0001 && DrawnAsSphere(x.Body, x.View, space))
            .OrderBy(x => x.View.DistanceKm).Take(Max - 1).ToList();
        // The planet you stand on has no sphere to draw, but its rings arch over you.
        if (standing is not null && standing.Children.Any(c => c.Kind == CelestialKind.Rings && c.RingBands.Count > 0))
            chosen.Insert(0, (standing, CelestialObservation.From(standing, snapshot.Position(standing), observer, sun, sunPosition)));

        var spheres = new List<SkySphere>();
        foreach (var (body, view) in chosen)
        {
            var position = snapshot.Position(body);
            var toSun = sunPosition - position;
            var sunDistance = Math.Max(toSun.Length, 1);
            var frame = body.FrameAt(jd);
            var direction = UniverseSky.LocalDirection(scene, view.Direction);
            var tint = body.Kind == CelestialKind.Star ? Vector3.One : StarLight(sun);
            if (atmosphere is not null)
            {
                // Seen through our air: lifted by refraction and reddened near the horizon (a moonrise is orange).
                var air = atmosphere.SunTransmittance(atmosphere.Apparent(direction));
                direction = atmosphere.Apparent(direction);
                tint *= air;
            }
            var star = body.Kind == CelestialKind.Star;
            var au = sunDistance / Astro.AstronomicalUnit;
            // The light a surface gives back. True sunlight falls with the square of the distance; that is compressed (a fifth power) so that Neptune isn't black on a screen.
            var radiance = star ? 1.35f * Math.Clamp(MathF.Sqrt(3 / MathF.Max((float)view.AngularDiameterDegrees / 2, .01f)), 1, 5) : 1.65f * MathF.Pow((float)(sun.LuminositySuns / (au * au)), .2f);

            var shine = Vector4.Zero;
            if (body.Kind == CelestialKind.Moon && body.Parent is { } parent && parent.Kind != CelestialKind.Star)
            {
                var toParent = snapshot.Position(parent) - position;
                var parentLit = (1 + Vector3d.Dot((sunPosition - snapshot.Position(parent)).Normalized, (position - snapshot.Position(parent)).Normalized)) / 2;
                var strength = .09f * (float)parentLit * (float)(parent.BondAlbedo / .3);
                var shineDirection = UniverseSky.LocalDirection(scene, toParent);
                shine = new Vector4(shineDirection, strength);
            }

            var occluders = universe.Bodies
                .Where(o => o != body && o != sun && o.Kind != CelestialKind.Rings && o.RadiusKm > 0)
                .Select(o =>
                {
                    var offset = snapshot.Position(o) - position;
                    var towards = Vector3d.Dot(offset, toSun.Normalized);          // how far towards the Sun it is
                    var miss = (offset - toSun.Normalized * towards).Length;       // how far from the line to the Sun
                    var reach = o.RadiusKm + body.RadiusKm + offset.Length * .01;  // its shadow (with some penumbra) could fall on us
                    return (Body: o, Offset: offset, Score: towards > 0 && miss < reach ? o.RadiusKm / Math.Max(offset.Length, 1) : 0);
                })
                .Where(o => o.Score > 0).OrderByDescending(o => o.Score).Take(2).ToList();
            Vector4 Occluder(int i) => i < occluders.Count
                ? new Vector4(UniverseSky.LocalVector(scene, occluders[i].Offset), (float)occluders[i].Body.RadiusKm)
                : Vector4.Zero;

            var sphere = Of(body, direction, (float)(body.RadiusKm / view.DistanceKm), UniverseSky.LocalDirection(scene, frame.Z), UniverseSky.LocalDirection(scene, frame.X), UniverseSky.LocalDirection(scene, toSun), radiance, tint);
            spheres.Add(sphere with
            {
                DistanceKm = (float)view.DistanceKm, Light = sphere.Light with { Y = (float)Math.Asin(Math.Min(sun.RadiusKm / sunDistance, 1)) },
                Extra = star && !scene.Universe.StarSurface && !(space && scene.Universe.Focus == sun.Id) ? sphere.Extra with { W = 1 + (float)snapshot.StarVisible(sun, observer, standing) } : sphere.Extra,       // over 1: a glare, less of it in an eclipse
                Shine = shine, Occluder0 = Occluder(0), Occluder1 = Occluder(1), RingsOnly = body == standing,
            });
        }
        return [.. spheres];
    }

    /// <summary>A body as a sphere of its own look and rings, wherever and however big it is wanted in the sky: what a map or a picture of a planet is made of.</summary>
    /// <param name="ratio">Its radius divided by its distance.</param>
    /// <param name="axis">Where its north pole points, and <paramref name="prime"/> where its prime meridian does.</param>
    /// <param name="light">Towards its star.</param>
    public static SkySphere Of(CelestialBody body, Vector3 direction, float ratio, Vector3 axis, Vector3 prime, Vector3 light, float radiance, Vector3 tint)
    {
        var look = BodyLook.For(body);
        var rings = body.Children.FirstOrDefault(c => c.Kind == CelestialKind.Rings);
        var bands = new Vector4[SkySphere.MaxRingBands];
        var colors = new Vector3[SkySphere.MaxRingBands];
        for (var b = 0; rings is not null && b < Math.Min(rings.RingBands.Count, SkySphere.MaxRingBands); b++)
        {
            var band = rings.RingBands[b];
            bands[b] = new Vector4((float)band.InnerRadii, (float)band.OuterRadii, band.Opacity, 0);
            colors[b] = band.Color;
        }
        var radius = (float)body.RadiusKm;
        return new SkySphere(direction, ratio, radius, radius / MathF.Max(ratio, 1e-12f), look.Style, axis, prime, light, look.ColorA, look.ColorB,
            new Vector4(look.Scale, look.Contrast, look.Cap, look.Clouds), new Vector4(look.AtmosphereColor, look.AtmosphereHeight),
            new Vector4(radiance, .005f, rings is null ? 0 : (float)(rings.InnerRadiusKm / body.RadiusKm), rings is null ? 0 : (float)(rings.RadiusKm / body.RadiusKm)), Vector4.Zero, Vector4.Zero, Vector4.Zero)
        {
            RingBands = bands, RingColors = colors, Tint = tint, More = new(look.SeedFor(body.Id), look.Relief, look.Sea, look.CityLights), Extra = new(look.Storms, look.Craters, look.Aurora, 0),
            ColorC = look.ColorC, Surface = PlanetSurfaces.For(body.Id, look, ratio),
        };
    }

    /// <summary>The colour of a star's light, never far from white: eyes and cameras settle on whatever light there is, so a red star's worlds look warm rather than red.</summary>
    public static Vector3 StarLight(CelestialBody star)
    {
        var kelvin = star.TemperatureKelvin > 0 ? star.TemperatureKelvin : 5772;
        if (kelvin is > 5400 and < 6200) return Vector3.One;
        var k = (float)Math.Clamp(kelvin, 1500, 20000) / 100;                 // the usual fit to a glowing body's colour
        var c = k <= 66 ? new Vector3(1, .39f * MathF.Log(k) - .632f, k <= 19 ? 0 : .543f * MathF.Log(k - 10) - 1.196f)
            : new Vector3(1.293f * MathF.Pow(k - 60, -.1332f), 1.13f * MathF.Pow(k - 60, -.0755f), 1);
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
        return Vector3.Lerp(Vector3.One, c / Vector3.Dot(c, new(.2126f, .7152f, .0722f)), .45f);
    }
}

/// <summary>Draws the real-scale Universe catalogue as sky discs in a scene's local sky (see <see cref="UniverseSky"/> for where things are).</summary>
public static class UniverseDiscs
{
    /// <summary>The smallest a body is drawn, radius in degrees: about a pixel. Smaller ones are drawn this size and dimmed by the area they would have had, so a planet is a point whose brightness is true.</summary>
    const float MinimumRadiusDegrees = .03f;

    /// <summary>The disc radiance of the full Moon (apparent magnitude −12.7, radius 0.26°) that the rest are measured against.</summary>
    const float FullMoonRadiance = 1.8f, FullMoonMagnitude = -12.7f, FullMoonRadiusDegrees = .26f;

    public static IEnumerable<SkyDisc> Bodies(Scene scene, Atmosphere? atmosphere = null, SkySphere[]? spheres = null)
    {
        var standing = UniverseSky.StandingOn(scene);
        var universe = UniverseSky.ModelFor(scene);
        var observer = scene.Universe.Position(universe);
        var snapshot = UniverseSky.Snapshot(universe, scene.Universe.JulianDate);
        var sun = universe.Star;
        var sunPosition = snapshot.Position(sun);
        var strength = UniverseSky.SunStrength(scene);
        return universe.Bodies.Where(b => b != standing && b.Kind != CelestialKind.Rings)
            .Select(body => (Body: body, View: CelestialObservation.From(body, snapshot.Position(body), observer, sun, sunPosition)))
            .Where(x => x.View.DistanceKm > x.Body.RadiusKm && x.View.ApparentMagnitude < 8 && !UniverseSpheres.DrawnAsSphere(x.Body, x.View, scene.Universe.Mode == UniverseAnchorMode.Space)) // the naked eye reaches 6
            .OrderBy(x => x.View.ApparentMagnitude)
            .Select(x => Disc(scene, x.Body, x.View, snapshot, strength, atmosphere));
    }

    static SkyDisc Disc(Scene scene, CelestialBody body, CelestialObservation view, UniverseSnapshot snapshot, float sunStrength, Atmosphere? atmosphere)
    {
        var direction = UniverseSky.LocalDirection(scene, view.Direction);
        var isStar = body.Kind == CelestialKind.Star;
        var trueRadius = MathF.Max((float)view.AngularDiameterDegrees / 2, 1e-4f);
        var radius = Math.Clamp(trueRadius, MinimumRadiusDegrees, 60f);
        var color = Colour(body);
        Vector3 disc, flare = Vector3.Zero;
        if (isStar)
        {
            // An eclipse takes its share of the glow. The disc keeps its brightness: what covers it is drawn in front of it, so a crescent of sun is as white as the whole.
            var visible = (float)snapshot.StarVisible(body, scene.Universe.Position(snapshot.Universe), UniverseSky.StandingOn(scene));
            disc = color * Atmosphere.SkyBrightness * .6f;
            flare = color * Atmosphere.SkyBrightness * .04f * visible; // only a thin glow: the physical sky already scatters its own aureole round the Sun
        }
        else
        {
            // Lit by the Sun, less if another body shades it (a lunar eclipse: the Moon in the Earth's shadow). Brightness follows the magnitude, so a
            // crescent is dimmer than a full Moon and a planet is a faint point, however small it is drawn.
            var lit = (float)snapshot.StarVisible(snapshot.Universe.Star, snapshot.Position(body), body);
            var relative = MathF.Pow(10, -.4f * ((float)view.ApparentMagnitude - FullMoonMagnitude));
            var area = (FullMoonRadiusDegrees * FullMoonRadiusDegrees) / (radius * radius);
            disc = color * Math.Clamp(FullMoonRadiance * relative * area * lit, 0, 60f);
        }
        if (atmosphere is not null)
        {
            var air = atmosphere.SunTransmittance(atmosphere.Apparent(direction));
            var flattening = atmosphere.Refraction ? Atmosphere.SunFlattening(direction) : 1f;
            direction = atmosphere.Apparent(direction);
            disc *= air;
            flare *= air;
            return Make(direction, disc, radius, isStar, flattening, flare);
        }
        return Make(direction, disc, radius, isStar, 1, flare);
    }

    static SkyDisc Make(Vector3 direction, Vector3 disc, float radiusDegrees, bool isStar, float flattening, Vector3 flare) =>
        new(direction, disc, MathF.Cos(float.DegreesToRadians(radiusDegrees)), isStar ? .6f : .15f, flattening,
            flare, MathF.Cos(float.DegreesToRadians(isStar ? 2.5f : .1f)), isStar ? 7 : 4);

    static Vector3 Colour(CelestialBody body) => body.Id switch
    {
        "sun" => new(1f, .97f, .88f), "mercury" => new(.55f, .52f, .48f), "venus" => new(1f, .78f, .45f),
        "earth" => new(.25f, .5f, 1f), "mars" => new(1f, .35f, .16f), "jupiter" => new(.9f, .7f, .52f),
        "saturn" => new(1f, .83f, .55f), "uranus" => new(.48f, .92f, 1f), "neptune" => new(.25f, .42f, 1f),
        _ => Vector3.Min(BodyLook.For(body).ColorA * 1.25f, Vector3.One),   // a body of your own: its look's main colour
    };
}

/// <summary>A physically simulated sky to draw: the atmosphere, where the main light's sun appears, and how bright it all is.</summary>
/// <param name="SunIlluminance">The sunlight above the atmosphere (the light's colour × intensity × <see cref="Atmosphere.SkyBrightness"/>).</param>
/// <param name="Exposure">Multiplies the sky's light before it's turned into display colours.</param>
public sealed record PhysicalSkyView(Atmosphere Atmosphere, Vector3 SunDirection, Vector3 SunIlluminance, float Exposure, bool UseTable = false);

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
    /// <summary>Procedural weather's map, when there is some: the clouds are shaped by it.</summary>
    public StormField? Storms { get; init; }

    /// <summary>With a storm map: how much of the layer's depth fair-weather cloud reaches.</summary>
    public float Fair { get; init; }

    /// <summary>How much of the sky the thin layers cover: patchy sheets around 4 km, and the wisps of ice around 8 km.</summary>
    public float Middle { get; init; }
    public float High { get; init; }

    /// <summary>0: heaped cloud (cumulus); 1: flat layered sheets (stratus).</summary>
    public float Layering { get; init; }

    /// <summary>A scene's clouds at a time (seconds, for the wind), or null when it has none.</summary>
    public static CloudView? From(EnvironmentSettings environment, Lighting lighting, float time, GraphicsSettings settings)
    {
        if (!environment.Clouds) return null;
        var sun = -Vector3.Normalize(lighting.Direction);
        var heading = float.DegreesToRadians(environment.WindDirection);
        var wind = -new Vector2(MathF.Sin(heading), -MathF.Cos(heading)) * environment.WindSpeed * time; // the pattern moves with the wind
        if (environment.CloudDrift is { } carried) wind = carried;
        var bottom = MathF.Max(environment.CloudBase, 1);
        var thickness = MathF.Max(environment.CloudThickness, 10);
        Vector3 sunColor, ambient;
        if (environment.Sky == SkyMode.Physical)
        {
            // Lit by sunlight that has crossed the air down to the clouds, and by the sky around them.
            var atmosphere = Atmosphere.From(environment);
            var apparent = atmosphere.Apparent(sun);
            var light = lighting.SunLight * atmosphere.SkyScale;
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
            sun, sunColor, ambient, settings.CloudSteps) { Storms = environment.Storms, Fair = environment.CloudFair ?? 0.55f, Middle = Math.Clamp(environment.CloudMiddle, 0, 1), High = Math.Clamp(environment.CloudHigh, 0, 1), Layering = Math.Clamp(environment.CloudLayering, 0, 1) };
    }

    /// <summary>
    /// How much of the main light gets through the clouds to a point (1: none blocked), with the same sums as
    /// the shaders' cloud shadows: four samples up through the layer towards the sun.
    /// </summary>
    public float ShadowAt(Vector3 point)
    {
        if (ShadowStrength <= 0 || SunDirection.Y <= 0.01f) return 1;
        float bottom=Math.Max(point.Y,Base), thickness=Base+Thickness-bottom;
        if(thickness<=0) return 1;
        var depth = 0f;
        for (var i = 0; i < 4; i++)
        {
            float a=i*.25f, b=(i+1)*.25f;
            a*=.5f+.5f*a;
            b*=.5f+.5f*b;
            var height = bottom + thickness * .5f*(a+b);
            var at = point + SunDirection * ((height - point.Y) / SunDirection.Y);
            depth += (b-a)*DensityAt(new Vector2(at.X, at.Z), height, withDetail: false);
        }
        depth *= CloudShaderCode.ExtinctionPerMetre * thickness / SunDirection.Y * 0.6f;
        return float.Lerp(1, MathF.Exp(-depth), ShadowStrength);
    }

    /// <summary>
    /// How much the clouds over a point dim the sky's light there, 0 (open sky) to about 0.6 (a thick sheet or a storm cell overhead): the same sum the surface shaders
    /// use to darken their ambient light, for things that are lit by the sky too (fog, haze).
    /// </summary>
    public float SkyShadeAt(Vector3 point)
    {
        static float Smooth(float a, float b, float x) { var t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
        var cover = Coverage;
        var storm = 0f;
        if (Storms is not null)
        {
            var sky = Storms.Sample(new Vector2(point.X, point.Z));
            (cover, storm) = (sky.Cover, MathF.Max(sky.Tower, sky.Rain));
        }
        var below = 1 - Smooth(Base, Base + Thickness, point.Y);
        var sheet = Smooth(0.55f, 1, cover) * Math.Clamp(Density, 0, 1);
        return below * MathF.Max(0.55f * sheet, storm);
    }

    /// <summary>The cloud density at a point: the CPU twin of the shaders' <c>CloudDensityAt</c> (nearest-texel lookups).</summary>
    public float DensityAt(Vector2 xz, float height, bool withDetail = true)
    {
        var f = (height - Base) / Thickness;
        if (f is <= 0 or >= 1) return 0;
        var moved = xz + Wind;
        var patches = Lookup(new Vector3(moved.X / (Size * 4.3f), moved.Y / (Size * 4.3f), 0.37f));
        var lots = Lookup(new Vector3(moved.Y / (Size * 1.7f) + 0.31f, moved.X / (Size * 1.7f) + 0.77f, 0.81f));
        var patchy = Math.Clamp(1 + (patches.Weather - 0.5f) * 2.2f + (lots.Weather - 0.5f), 0, 2);
        var coverage = Coverage * patchy;
        var top = Math.Clamp(0.7f + (lots.Weather - 0.5f) * 1.6f, 0.35f, 1);
        var thick = 1f;
        static float Smooth(float a, float b, float x) { var t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
        if (Storms is not null)
        {
            var sky = Storms.Sample(xz);
            var tall = Math.Clamp(sky.Tower * 1.3f, 0, 1);
            coverage = sky.Cover * float.Lerp(patchy, 1, 0.3f);
            var turret = Lookup(new Vector3(moved.X / 3100, moved.Y / 3100, 0.55f)).Shape;
            top = float.Lerp(top * Fair, Math.Clamp(0.25f + turret * 1.5f, 0.35f, 1), tall);
            coverage += tall * tall * tall * Smooth(0.6f, 0.9f, f) * 0.25f;
            thick = 1 + sky.Rain * 1.5f;
        }
        coverage = Math.Clamp(coverage, 0, 1);
        if (f >= top || coverage <= 0) return 0;
        var q = new Vector3(moved.X, height, moved.Y) / Size;
        q += new Vector3(lots.Shape - 0.5f, 0, patches.Shape - 0.5f) * 0.7f;
        q.Y *= 1 + Layering * 1.5f;
        var shape = float.Lerp(Lookup(q).Shape, Lookup(q * 2.7f + new Vector3(0.13f, 0.47f, 0.71f)).Shape, float.Lerp(0.38f, 0.22f, Layering));
        var up = f / top;
        var d = shape - float.Lerp(0.68f, 0.18f, coverage) - up * up * float.Lerp(0.28f, 0.08f, Layering);
        if (d <= 0) return 0;
        var floor = Smooth(0, 70, height - Base);
        if (!withDetail) return Math.Clamp(d * 6, 0, 1) * floor * Density * thick;
        var drift = new Vector3(Wind.X, 0, Wind.Y) / Size;
        Vector3 near = q + drift * 0.1f, fine = q + drift * 0.2f;
        var detail = Lookup(near * 6.1f + new Vector3(0.31f, 0.17f, 0.73f)).Detail * 0.6f + Lookup(fine * 12.3f).Detail * 0.25f + Lookup(fine * 27).Detail * 0.15f;
        d -= float.Lerp(detail, 1 - detail, Math.Clamp(up * 2.5f, 0, 1) * (1 - Layering)) * Detail * float.Lerp(0.3f, 0.2f, Layering);
        return Math.Clamp(d * 6, 0, 1) * floor * Density * thick;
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
/// <param name="ScaleHeight">Atmosphere fog: how many metres above the world's zero the air thins to 37% (0: the same at every height). A camera on a mountain looks through less of it.</param>
public readonly record struct FogView(FogMode Mode, Vector3 Color, float Start, float End, float Density,
    Vector3 Extinction = default, Vector3 SunColor = default, Vector3 SunDirection = default, float ScaleHeight = 0)
{
    /// <summary>The height (world Y) the fog thins upwards from (0 for atmosphere fog, which thins from sea level).</summary>
    public float Floor { get; init; }

    /// <summary>Falloff fog: the amount at sixteen even steps from the start to the end.</summary>
    public float[]? Falloff { get; init; }
    public const int FalloffSteps = 16;

    float AtFalloff(float distance)
    {
        if (Falloff is not { } steps) return 0;
        var at = Math.Clamp((distance - Start) / (End - Start), 0, 1) * (steps.Length - 1);
        var i = Math.Min((int)at, steps.Length - 2);
        return steps[i] + (steps[i + 1] - steps[i]) * (at - i);
    }

    /// <summary>
    /// The fog as it looks under the clouds above the camera: the sky's light in it is dimmed and greyed where cloud covers the sky (as surfaces' ambient light is), and
    /// its glow towards the sun fades as far as the clouds block the sun. Fog under a dark sky is dark, not bright white.
    /// </summary>
    public FogView UnderClouds(CloudView? clouds, Vector3 camera)
    {
        if (clouds is not { } c) return this;
        var shade = c.SkyShadeAt(camera);
        var sun = c.ShadowStrength > 0 ? c.ShadowAt(camera) : Math.Clamp(1 - shade / 0.55f, 0, 1);   // (without cloud shadows: a full sheet hides the sun)
        var dimmed = Color * Vector3.Lerp(Vector3.One, new Vector3(0.48f, 0.54f, 0.63f), shade);
        return this with { Color = dimmed, SunColor = Vector3.Lerp(dimmed, SunColor * (1 - 0.45f * shade), Math.Clamp(sun, 0, 1)) };
    }

    /// <summary>
    /// How much of the air at the ground a ray between two heights passes through, on average, when the air thins with height as exp(−y/H): 1 for level rays near the ground, less
    /// above it. The distance is multiplied by this before the fog sums (the shaders do the same).
    /// </summary>
    public static float HeightFactor(float scaleHeight, float cameraY, float pointY)
    {
        if (scaleHeight <= 0) return 1;
        float a = MathF.Max(cameraY, 0) / scaleHeight, b = MathF.Max(pointY, 0) / scaleHeight;
        return MathF.Abs(b - a) < 1e-3f ? MathF.Exp(-a) : (MathF.Exp(-a) - MathF.Exp(-b)) / (b - a);
    }

    /// <summary>A scene's fog, or null when it has none. With a physical sky, fog matching the sky takes its horizon colour.</summary>
    public static FogView? From(EnvironmentSettings environment, Lighting? lighting = null, bool rawSky = false)
    {
        if (environment.Fog == FogMode.Off) return null;
        var color = environment.EffectiveFogColor();
        var (towards, extinction, sun, scaleHeight) = (color, new Vector3(MathF.Max(0, environment.FogDensity)), Vector3.UnitY, 0f);
        var floor = 0f;
        // Exponential fog with a height: the same thinning upwards as the atmosphere's (its scale height is a third of the height it reaches).
        if (environment.Fog is FogMode.Exponential or FogMode.ExponentialSquared && environment.FogHeight > 0) (scaleHeight, floor) = (environment.FogHeight / 3, environment.FogFloor);
        if (environment.Sky == SkyMode.Physical && lighting is { } l)
        {
            var atmosphere = Atmosphere.From(environment);
            if (environment.Fog == FogMode.Atmosphere) scaleHeight = atmosphere.FogScaleHeight();
            sun = atmosphere.Apparent(-l.Direction);
            var (away, toward) = atmosphere.HorizonColors(-l.Direction, l.SunLight, MathF.Pow(2, Math.Clamp(environment.Exposure, -10, 10)), rawSky);
            if (environment.FogMatchesSky || environment.Fog == FogMode.Atmosphere) (color, towards) = (away, toward);
            extinction = atmosphere.GroundExtinctionPerMetre(environment.AtmosphereFogScale);
        }
        return new FogView(environment.Fog, color, MathF.Max(0, environment.FogStart),
            MathF.Max(environment.FogStart + 0.01f, environment.FogEnd), MathF.Max(0, environment.FogDensity), extinction, towards, sun, scaleHeight)
        {
            Floor = floor,
            Falloff = environment.Fog == FogMode.Falloff ? [.. Enumerable.Range(0, FalloffSteps).Select(i => Math.Clamp(environment.FogFalloff.Evaluate(i / (FalloffSteps - 1f)), 0, 1))] : null,
        };
    }

    /// <summary>How much fog at a distance: 0 none, 1 completely (the same sums the shaders do). The heights (world Y) matter only to atmosphere fog with a scale height.</summary>
    public float Amount(float distance, float cameraY = 0, float pointY = 0) => Mode switch
    {
        FogMode.Linear => Math.Clamp((distance - Start) / (End - Start), 0, 1),
        FogMode.Falloff => AtFalloff(distance),
        FogMode.Exponential => 1 - MathF.Exp(-Density * distance * HeightFactor(ScaleHeight, cameraY - Floor, pointY - Floor)),
        FogMode.ExponentialSquared => 1 - MathF.Exp(-MathF.Pow(Density * distance * HeightFactor(ScaleHeight, cameraY - Floor, pointY - Floor), 2)),
        FogMode.Atmosphere => 1 - MathF.Exp(-(Extinction.X + Extinction.Y + Extinction.Z) / 3 * distance * HeightFactor(ScaleHeight, cameraY, pointY)),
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
/// <param name="Mesh">What blocks the light.</param>
/// <param name="World">Where it is, relative to the render origin (see <see cref="RenderView.Origin"/>).</param>
/// <param name="Instances">
/// For many copies of the mesh drawn at once: their matrices (also relative to the render origin; <paramref name="World"/> is then ignored), of which the first
/// <paramref name="InstanceCount"/> are used. Null: just the one at <paramref name="World"/>.
/// </param>
/// <param name="Mask">
/// A picture (a texture path or key) whose alpha cuts the shape out: leaves on a card. Where it is under half, no light is blocked. Its texture coordinates are read as the Leaves shader
/// reads them (U across, V the card's number plus 0.01 + 0.97 of how far along it is). Null: the whole mesh blocks light.
/// </param>
/// <param name="Faces">Which of the sun's cascades it is drawn into, a bit for each (−1: all). A tree is its whole mesh in the near ones and a <paramref name="Card"/> in the others.</param>
/// <param name="Card">Not the mesh but a tree's far card, turned to the sun: its outline and depth from there.</param>
public readonly record struct ShadowCaster(Mesh Mesh, Matrix4x4 World, Matrix4x4[]? Instances = null, int InstanceCount = 0, string? Mask = null, int Faces = -1, SunCard? Card = null);

/// <summary>The pictures of a tree from every side (see TreeImpostor), for casting its shadow: the keys of the one with its cover and the one with its depth, how many each way, and the middle and reach of the tree.</summary>
public sealed record SunCard(string Views, string Shape, float Grid, Vector4 Middle);

/// <summary>One shadow detail level: the box the light sees for one slice of the camera's view.</summary>
/// <param name="End">Where the slice ends: metres in front of the camera.</param>
/// <param name="TexelWorldSize">Metres per shadow-map pixel (surfaces are pushed out by about this, against acne).</param>
/// <param name="Bias">Depth bias, in shadow-map depth units.</param>
public readonly record struct ShadowCascade(Matrix4x4 LightViewProjection, float End, float TexelWorldSize, float Bias)
{
    /// <summary>The corners of the part of the camera's view this cascade is read for. What casts no shadow into it (seen along the light, it stands outside them) need not be drawn. Null: draw all the box holds.</summary>
    public Vector3[]? Slice { get; init; }

    /// <summary>The same corners without the room to spare that <see cref="Slice"/> may have.</summary>
    public Vector3[]? Seen { get; init; }

    /// <summary>Whether this cascade's picture, drawn a little while ago, still holds everything another one fitted since is read for.</summary>
    public bool Covers(in ShadowCascade now)
    {
        if (Slice is not { } drawn || now.Seen is not { } seen) return false;
        var outline = new ShadowSlice(drawn, LightViewProjection, 0);
        for (var i = 0; i < seen.Length; i++)
        {
            var p = Vector4.Transform(seen[i], LightViewProjection);
            if (!outline.Reaches(seen[i], 0) || i >= seen.Length / 2 && (MathF.Abs(p.X) > .995f || MathF.Abs(p.Y) > .995f) || p.Z is < 0 or > 1) return false;
        }
        return true;
    }
}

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

    /// <summary>The ground's own shadow from any distance (see <see cref="TerrainShadows"/>): a fine grid, then a coarse one. Null or empty without terrain.</summary>
    public TerrainShadowLevel[]? Terrain { get; init; }

    /// <summary>A number for each cascade's picture. One the shadow map already holds (see <see cref="IRenderContext.HoldsSunShadow"/>) is left as it is. Null: all are drawn.</summary>
    public long[]? Stamps { get; init; }

    /// <summary>A view straight down round the camera, drawn into a spare layer of the shadow map: what it cannot see is under cover and stays dry. Null in dry weather.</summary>
    public Matrix4x4? RainCover { get; init; }

    /// <summary>
    /// Cascades for a camera: its view from <paramref name="ends"/>[i − 1] to <paramref name="ends"/>[i] metres
    /// (the first from its near plane) is wrapped in a sphere, and the light's box is fitted around it, snapped to
    /// whole texels. The sphere's size doesn't change as the camera turns, so shadow edges stay still.
    /// </summary>
    /// <param name="reach">How far behind each box (towards the light) casters still count, in metres.</param>
    /// <param name="room">How much wider than the view needs, as a share, the cascades after the first are made whose texels are over <see cref="CoarseTexel"/>: so that one picture does for a few frames as the camera moves.</param>
    public static ShadowCascade[] FitCascades(Vector3 lightDirection, Matrix4x4 cameraViewProjection, IReadOnlyList<float> ends, int resolution, float bias, float reach = 50f, float room = 0)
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
        var (start, before) = (nearPlane, nearPlane);
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var c = 0; c < ends.Count; c++)
        {
            var end = MathF.Max(ends[c], start + 0.01f);
            for (var r = 0; r < 4; r++) (corners[r], corners[r + 4]) = (At(rays[r], start), At(rays[r], end));
            var center = Vector3.Zero;
            foreach (var p in corners) center += p / 8;
            var radius = 0f;
            foreach (var p in corners) radius = MathF.Max(radius, Vector3.Distance(p, center));
            var spare = c > 0 && radius * 2 / resolution > CoarseTexel ? 1 + room : 1;
            radius = MathF.Ceiling(radius * spare * 16) / 16; // steady against float noise as the camera moves

            var matrix = FitSphere(lightDirection, center, radius, resolution, reach);
            var texel = radius * 2 / resolution;
            var depthRange = radius * 2 + reach;
            // The last half of the slice before, at most, blends into this one (see Blend).
            var from = (start + before) / 2;
            Vector3[] slice = [At(rays[0], from), At(rays[1], from), At(rays[2], from), At(rays[3], from), corners[4], corners[5], corners[6], corners[7]];
            cascades[c] = new ShadowCascade(matrix, end, texel, bias / depthRange * 0.5f + 0.00005f) { Slice = spare > 1 ? Widened(slice, spare) : slice, Seen = slice };
            (before, start) = (start, end);
        }
        return cascades;
    }

    /// <summary>Metres to a texel from which a cascade shows trees as their cards rather than their leaves.</summary>
    public const float CoarseTexel = .065f;

    static Vector3[] Widened(Vector3[] corners, float by)
    {
        var middle = Vector3.Zero;
        foreach (var p in corners) middle += p / corners.Length;
        return [.. corners.Select(p => middle + (p - middle) * by)];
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
/// <param name="Probes">The scene's baked light probes, for surfaces inside their box to take their ambient light from (null: the sky's alone).</param>
/// <param name="Sheets">The see-through surfaces that fog should take for the first surface (water, as flat sheets): they write no depth of their own.</param>
/// <param name="Wind">The scene's wind, for shaders whose vertex block sways things (null: still air).</param>
/// <param name="Underwater">Set when the camera is under water (null: not).</param>
/// <param name="RelativeViewProjection">
/// The view-projection for positions relative to <paramref name="Origin"/>, built without ever adding the camera's world position in (exact at any distance).
/// When null it is worked out from <paramref name="ViewProjection"/>, which is as precise as that matrix was.
/// </param>
public readonly record struct RenderView(Matrix4x4 ViewProjection, Vector3 CameraPosition, Lighting Lighting, float Time, ShadowView? Shadow = null, FogView? Fog = null, CloudView? Clouds = null, bool Hdr = false, float Reflections = 0,
    Vector3 Origin = default, Matrix4x4? RelativeViewProjection = null, WindView? Wind = null, UnderwaterView? Underwater = null, BenderView[]? Benders = null, InstancedSolid[]? InstancedSolids = null, OutlineObject[]? Sheets = null, ProbeGridView? Probes = null)
{
    /// <summary>How far apart the render origin's snapped positions are, metres: big enough that it rarely moves, small enough that nothing near the camera is far from it.</summary>
    public const float OriginStep = 256f;

    /// <summary>How wet open surfaces are from the weather, 0 to 1.</summary>
    public float Wetness { get; init; }
    public CoastalWash? Coast { get; init; }
    public Texture? RunoffMap { get; init; }

    /// <summary>What is being drawn doesn't show decals (a Mesh Renderer with Receive Decals off).</summary>
    public bool NoDecals { get; init; }

    /// <summary>Where grass has been pressed down: a picture and the square of the world it covers (null: nowhere).</summary>
    public Texture? GrassTrail { get; init; }
    public Vector4 GrassTrailRect { get; init; }

    /// <summary>The distances the copies being drawn fade in across (x to y) and out across (z to w) as they change level of detail.</summary>
    public Vector4 LevelFade { get; init; }

    /// <summary>Zero for unclassified geometry, otherwise one plus the selected LOD. Only set in the LOD view.</summary>
    public int DebugLevel { get; init; }
    /// <summary>The scene's canopy map (see <see cref="TerrainLandscape.CanopyMap"/>) and where it lies: x, z of its middle and one over its width. Plants on the ground read it to take their sky light through the crowns above.</summary>
    public Texture? Canopy { get; init; }
    public Vector4 CanopyRect { get; init; }
    public Texture? AirPaths { get; init; }
    public Vector3 AirSun { get; init; }
    public Vector3 AirNight { get; init; }
    public Vector4 AirPhase { get; init; }
    public Texture? LandLight { get; init; }
    public Vector4 LandBounds { get; init; }
    public float LandStrength { get; init; }
    /// <summary>How much of the sky the trees' crowns hide (see <see cref="CanopySky"/>), where the map lies, and how much of it to use.</summary>
    public Texture? CanopySky { get; init; }
    public Vector4 CanopySkyBounds { get; init; }
    public float CanopySkyStrength { get; init; }
    public RenderView AtLevel(int level) => DebugViews.Current == DebugView.GeometryLod
        ? this with { DebugLevel = Math.Max(0, level) + 1 } : this;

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

    /// <summary>The picture it throws: its corner and size in <see cref="Lighting.Pictures"/> (size 0: none), how blurred it is (0 to 1), and how much light gets through it on the whole.</summary>
    public Vector4 Picture { get; init; }
    public float PictureBlur { get; init; }
    public Vector3 PictureShare { get; init; } = Vector3.One;

    /// <summary>For a spot light's picture: half the cone's width a metre away (0: a point light, whose picture goes all round).</summary>
    public float PictureReach => CosOuter > -0.5f ? MathF.Sqrt(MathF.Max(1 - CosOuter * CosOuter, 0)) / MathF.Max(CosOuter, 0.01f) : 0;

    /// <summary>Rectangles light both sides (mesh lights) rather than just the front (area lights).</summary>
    public bool TwoSided { get; init; }

    /// <summary>
    /// A glowing shape (a mesh light): its colour × intensity is how bright its surface is, and it lights a point by how much of the view from there it fills, so it
    /// falls off with distance and a big panel lights more than a small bulb; its highlights take its shape.
    /// </summary>
    public bool Glowing { get; init; }
    internal Vector4[]? EmitterRegions { get; init; }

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
/// and up to <see cref="MaxLocalLights"/> point, spot, area and mesh lights (drawn through <see cref="LightClusters"/>, so each pixel only pays for the ones that reach it).
/// </summary>
/// <param name="Direction">The way the light travels (e.g. downward for a sun overhead). Normalized when used.</param>
public readonly record struct Lighting(Vector3 Direction, Vector3 Color, Vector3 Ambient)
{
    public const int MaxLocalLights = Shaders.MaxLocalLights;

    /// <summary>Directional lights besides the main one that light things at once (so four in all).</summary>
    public const int MaxExtraSuns = Shaders.MaxExtraSuns;

    /// <summary>
    /// The directional lights after the main one, in scene order: each adds its light from its direction, with no shadow and no tint from the sky
    /// (a moon, a second sun, a coloured fill). Only the first <see cref="MaxExtraSuns"/> are used.
    /// </summary>
    public DirectionalLight[] Suns { get; init; } = [];

    /// <summary>The light of the brightest moon or planet in the Universe's sky, when there is any (see <see cref="UniverseSky.Moonlight"/>).</summary>
    public DirectionalLight? Moon { get; init; }

    static float Brightness(Vector3 light) => Vector3.Dot(light, new Vector3(.2126f, .7152f, .0722f));

    /// <summary>The moon gives more light than the sun does here: at night, or in an eclipse.</summary>
    public bool MoonLeads => Moon is { } moon && Brightness(moon.Color) > Brightness(Color);

    /// <summary>
    /// The same light with the brightest of the sun and moon as the main one, which has the shadows and the glint on water, and the other added to it. For lighting things; the sky is
    /// drawn from the light as it was.
    /// </summary>
    public Lighting ByTheBrightest()
    {
        if (Moon is not { } moon) return this;
        return MoonLeads
            ? this with { Direction = moon.Direction, Color = moon.Color, Suns = [.. Suns.Prepend(new DirectionalLight(Direction, Color)).Take(MaxExtraSuns)], Moon = null }
            : this with { Suns = [.. Suns.Prepend(moon).Take(MaxExtraSuns)], Moon = null };
    }

    /// <summary>The moonlight of a scene whose sun, at full strength, is <paramref name="full"/> and now gives <paramref name="now"/>: lost in the day.</summary>
    static DirectionalLight? MoonOf(Scene scene, Vector3 full, Vector3 now)
    {
        if (UniverseSky.Moonlight(scene) is not { } moon) return null;
        var color = Vector3.Lerp(new Vector3(.86f, .94f, 1.12f), BodyLook.For(moon.Body).ColorA, .25f) * (moon.Strength * Brightness(full) / (1 + 20 * Brightness(now)));
        if (scene.Universe.Mode == UniverseAnchorMode.Surface && scene.Environment.Sky == SkyMode.Physical) color *= Atmosphere.From(scene.Environment).SunTint(moon.Towards);
        return new DirectionalLight(-moon.Towards, color);
    }

    public LocalLight[] Locals { get; init; } = [];

    /// <summary>The marks on the scene's surfaces, laid on before they are lit (null: none).</summary>
    public DecalView? Decals { get; init; }

    /// <summary>The sheet of the pictures that lights throw (see <see cref="LocalLight.Picture"/>), or null when none does.</summary>
    public Texture? Pictures { get; init; }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, DecalSheet> PictureSheets = new();

    /// <summary>Puts the pictures of the lights that have one into the scene's sheet, and notes where they are.</summary>
    static Texture? PlacePictures(Scene scene, List<ILightSource> lights, LocalLight[] locals)
    {
        Dictionary<Guid, (Texture Picture, float Blur)>? shown = null;
        foreach (var light in lights)
            if (LightPictures.Of(light) is { } picture) (shown ??= [])[light.Entity!.Id] = (picture, Math.Clamp(light.PictureBlur, 0, 1));
        if (shown is null) return null;
        var sheet = PictureSheets.GetValue(scene, _ => new());
        lock (sheet)
        {
            sheet.Begin();
            foreach (var local in locals) if (local.Shape == LightShape.Point && shown.TryGetValue(local.Entity, out var look)) sheet.Place(look.Picture, false);   // (it may grow and move them)
            for (var i = 0; i < locals.Length; i++)
                if (locals[i].Shape == LightShape.Point && shown.TryGetValue(locals[i].Entity, out var look) && sheet.Place(look.Picture, false) is { } at)
                    locals[i] = locals[i] with { Picture = at, PictureBlur = look.Blur, PictureShare = LightPictures.Average(look.Picture) };
            return sheet.Picture;
        }
    }

    /// <summary>Ambient light on surfaces facing down; <see cref="Ambient"/> is for those facing up. Unset: a darker <see cref="Ambient"/>.</summary>
    public Vector3? AmbientBelow { get; init; }

    /// <summary>
    /// Ambient light by the way a surface faces: nine spherical-harmonic coefficients of the sky's light (see <see cref="SkyIrradiance"/>, already folded for the shader), or null for the flat
    /// <see cref="Ambient"/> (up) and <see cref="AmbientBelow"/> (down).
    /// </summary>
    public Vector3[]? AmbientSh { get; init; }

    /// <summary>
    /// The sky's whole directional ambient (not blended with the flat model; the same nine-term form as <see cref="AmbientSh"/>): the sky as it is now, which light probes are scaled by so that
    /// they follow the sun. Present whenever the scene has a lit sky (a flat-colour ambient gives only the first term).
    /// </summary>
    public Vector3[]? ProbeSkySh { get; init; }

    /// <summary>The ambient light on a surface facing <paramref name="normal"/>: from the sky's coefficients when there are some, else blended from up to down as the shaders do.</summary>
    public Vector3 AmbientFor(Vector3 normal)
    {
        if (AmbientSh is null) return Vector3.Lerp(AmbientBelow ?? Ambient * 0.4f, Ambient, normal.Y * 0.5f + 0.5f);
        return SkyIrradiance.EvaluateFolded(AmbientSh, Vector3.Normalize(normal));
    }

    /// <summary>
    /// The sky's light from a direction (linear, the units the ambient is in): the physical sky's scattering with the sun's colour and a little starlight, the gradient's colours, or the flat
    /// colour. Not the sun's own disc. <paramref name="sunTravel"/> is the way the sun's light goes; <paramref name="sunLight"/> its colour times intensity before the atmosphere tints it.
    /// </summary>
    public static Func<Vector3, Vector3> SkyRadiance(EnvironmentSettings e, Vector3 sunTravel, Vector3 sunLight)
    {
        static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
        switch (e.Sky)
        {
            case SkyMode.Physical:
                var atmosphere = Atmosphere.From(e);
                var sun = atmosphere.Apparent(-sunTravel);
                return d => atmosphere.Radiance(new Vector3(d.X, MathF.Abs(d.Y) < 0.02f ? (d.Y < 0 ? -0.02f : 0.02f) : d.Y, d.Z), sun) * atmosphere.SkyScale * sunLight + atmosphere.NightLight;
            case SkyMode.Gradient:
                Vector3 top = Rgb(e.SkyTop), horizon = Rgb(e.SkyHorizon), ground = Rgb(e.SkyGround);
                var sharp = MathF.Max(e.HorizonSharpness, 0.1f);
                return d => d.Y < 0 ? ground : Vector3.Lerp(horizon, top, MathF.Pow(d.Y, 1 / sharp));
            default:
                var flat = Rgb(e.SkyColor);
                return _ => flat;
        }
    }

    static readonly Dictionary<int, Vector3[]> ShCache = [];

    /// <summary>
    /// The sky's directional ambient for a scene, worked out once for these settings and this sun (about a hundred samples of the atmosphere): null when the ambient is a flat colour, directional
    /// ambient is off, or the sky is one flat colour.
    /// </summary>
    static readonly Dictionary<int, Vector3[]> FullShCache = [];

    /// <summary>
    /// The sky's whole directional ambient (no blend with the flat model), as shader-ready coefficients scaled so that straight up is <paramref name="up"/>: what a light probe is baked relative to
    /// and scaled by at run time, so that probes follow the sun. A flat-colour sky or ambient has only the first term.
    /// </summary>
    static Vector3[] SkyShFull(EnvironmentSettings e, Vector3 sunTravel, Vector3 sunLight, Vector3 up)
    {
        if (e.Ambient != AmbientMode.Sky || e.Sky == SkyMode.Color)
        {
            var constant = new Vector3[SkyIrradiance.Count];
            constant[0] = up;
            return constant;
        }
        var h = new HashCode();
        h.Add((int)e.Sky);
        h.Add(MathF.Round(sunTravel.X, 3)); h.Add(MathF.Round(sunTravel.Y, 3)); h.Add(MathF.Round(sunTravel.Z, 3));
        h.Add(sunLight); h.Add(up);
        if (e.Sky == SkyMode.Physical)
        {
            h.Add(e.PlanetRadius); h.Add(e.AtmosphereThickness); h.Add(e.AirDensity); h.Add(e.AirColor); h.Add(e.AirHeight); h.Add(e.Haze); h.Add(e.HazeHeight); h.Add(e.HazeForwardScattering);
            h.Add(e.Ozone); h.Add(e.OzoneAltitude); h.Add(e.OzoneThickness); h.Add(e.GroundColor); h.Add(e.MultipleScattering); h.Add(e.NightSky);
            h.Add(e.PhysicalSkyLight); h.Add(e.Clouds ? e.CloudCoverage : 0); h.Add(e.AmbientIntensity);
        }
        else { h.Add(e.SkyTop); h.Add(e.SkyHorizon); h.Add(e.SkyGround); h.Add(e.HorizonSharpness); }
        var key = h.ToHashCode();
        lock (FullShCache)
        {
            if (FullShCache.TryGetValue(key, out var cached)) return cached;
            Vector3[] coefficients;
            if (e.Sky == SkyMode.Physical) coefficients = Atmosphere.From(e).AmbientSh(-sunTravel, sunLight, up, e.Clouds ? e.CloudCoverage : 0, MathF.Max(0, e.AmbientIntensity));
            else
            {
                static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
                Vector3 top = Rgb(e.SkyTop), horizon = Rgb(e.SkyHorizon), ground = Rgb(e.SkyGround);
                var sharp = MathF.Max(e.HorizonSharpness, 0.1f);
                coefficients = SkyIrradiance.Project(d => d.Y < 0 ? ground : Vector3.Lerp(horizon, top, MathF.Pow(d.Y, 1 / sharp)), up);
            }
            if (FullShCache.Count > 16) FullShCache.Clear();
            return FullShCache[key] = SkyIrradiance.ForShader(coefficients);
        }
    }

    /// <summary>
    /// The sky's directional ambient for a scene, blended with the flat model by <see cref="EnvironmentSettings.DirectionalAmbient"/> (worked out once for these settings and this sun): null when the
    /// ambient is a flat colour, directional ambient is off, or the sky is one flat colour.
    /// </summary>
    static Vector3[]? SkyAmbientSh(EnvironmentSettings e, Vector3 sunTravel, Vector3 sunLight, Vector3 up, Vector3 below)
    {
        var strength = Math.Clamp(e.DirectionalAmbient, 0, 1);
        if (strength <= 0 || e.Ambient != AmbientMode.Sky || e.Sky == SkyMode.Color) return null;
        var full = SkyShFull(e, sunTravel, sunLight, up);
        var key = HashCode.Combine(RuntimeHelpers.GetHashCode(full), below, strength);
        lock (ShCache)
        {
            if (ShCache.TryGetValue(key, out var cached)) return cached;
            // The flat model is itself two of the nine terms (the middle between up and down, and half the difference times the height): blend from it.
            var blended = new Vector3[SkyIrradiance.Count];
            for (var i = 0; i < blended.Length; i++)
            {
                var flat = i == 0 ? (up + below) / 2 : i == 1 ? (up - below) / 2 : Vector3.Zero;
                blended[i] = Vector3.Lerp(flat, full[i], strength);
            }
            if (ShCache.Count > 16) ShCache.Clear();
            return ShCache[key] = blended;
        }
    }

    /// <summary>Soft light from above and to the side, for views with no light in the scene.</summary>
    public static Lighting Default => new(new Vector3(-0.35f, -0.85f, -0.4f), new Vector3(0.9f), new Vector3(0.28f, 0.29f, 0.32f));

    /// <summary>
    /// A scene's lights: its first active directional light (or <see cref="Default"/> if it has no lights at all,
    /// so there's always something to see by) and its first point and spot lights.
    /// </summary>
    /// <param name="rawSky">The frame has its own tonemapper, so reflections of a physical sky are its light itself.</param>
    /// <summary>How dark the scene is, from 0 (day) to 1 (night): from its ambient light and how high its main light is in the sky. For lights that come on at night.</summary>
    public static float Darkness(Vector3 ambient, Vector3 sunLight, Vector3 direction)
    {
        static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        var brightness = Luminance(ambient) + Luminance(sunLight) * Math.Clamp(-direction.Y, 0, 1);
        var t = Math.Clamp((brightness - 0.1f) / 0.4f, 0, 1);
        return 1 - t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The real lights' locals with the nearest of the scene's virtual lights (see <see cref="IVirtualLights"/>) added in the places that are left (up to <see cref="MaxLocalLights"/>): each is faded towards
    /// its own range and towards the nearest one left out (whichever fades it more), so none pops in or out as the camera moves, and ones that are for the night are scaled by <paramref name="dark"/>.
    /// </summary>
    static LocalLight[] WithVirtual(LocalLight[] reals, Scene scene, Vector3? camera, float dark)
    {
        var slots = MaxLocalLights - reals.Length;
        if (slots <= 0 || camera is not { } eye) return reals;
        var found = new List<(VirtualLight Light, float Distance)>();
        foreach (var source in scene.Active<IVirtualLights>())
            if (source.Enabled) source.Collect(eye, 400, found);
        var live = found.Where(f => !f.Light.NightOnly || dark > 0.02f).OrderBy(f => f.Distance).ToList();
        if (live.Count == 0) return reals;
        var reference = live.Count > slots ? live[slots].Distance : float.MaxValue;           // the nearest one that is left out
        static float Smooth(float t) { t = Math.Clamp((t - 0.7f) / 0.3f, 0, 1); return t * t * (3 - 2 * t); }
        var added = live.Take(slots).Select(f =>
        {
            var fade = MathF.Min(1 - Smooth(f.Distance / MathF.Max(f.Light.FadeDistance, 1e-3f)), reference == float.MaxValue ? 1 : 1 - Smooth(f.Distance / MathF.Max(reference, 1e-3f)));
            var scale = (f.Light.NightOnly ? dark : 1) * fade;
            return new LocalLight(f.Light.Position, f.Light.Color * scale, f.Light.Range, f.Light.Direction, f.Light.CosOuter, f.Light.CosInner);
        }).Where(l => l.Color.LengthSquared() > 1e-6f);
        return [.. reals, .. added];
    }

    public static Lighting From(Scene? scene, bool rawSky = false, Vector3? camera = null)
    {
        var lights = scene?.Active<ILightSource>().Where(l => l.Enabled).ToList() ?? [];
        var (ambientSky, ambientGround) = scene?.Environment.AmbientLight() ?? (Default.Ambient, Default.Ambient * 0.4f);
        if (lights.Count == 0 && (scene is null || UniverseSky.DirectionToSun(scene) is null))
        {
            var unlit = Default with { Ambient = ambientSky, AmbientBelow = ambientGround, SunLight = Default.Color };
            if (scene is not null) unlit = unlit with { Locals = WithVirtual([], scene, camera, Darkness(ambientSky, Default.Color, Default.Direction)) };
            return scene is null ? unlit : unlit.WithReflections(scene.Environment, rawSky);
        }

        static Vector3 Rgb(ILightSource l) => new Vector3(l.Color.X, l.Color.Y, l.Color.Z) * l.Intensity;
        var directionals = lights.Where(l => l.Kind == LightType.Directional).ToList();
        var sun = directionals.FirstOrDefault();
        var suns = directionals.Skip(1).Take(MaxExtraSuns).Select(l => new DirectionalLight(l.Entity!.Transform.Forward(), Rgb(l))).ToArray();
        // Shadow maps go to the first shadowed lights in scene order (as before, so they don't jump between lights as the camera moves); the lights
        // themselves, when there are more than fit, are the ones nearest the camera, nearest first.
        var shadowIndex = 0;
        var locals = lights.Where(l => l.Kind is not (LightType.Directional or LightType.Laser))
            .Select(l => Local(l, l.Shadows != ShadowMode.None && shadowIndex < MaxLocalShadows ? shadowIndex++ : -1))
            .Concat(lights.Where(l => l.Kind == LightType.Laser).Select(Spill).OfType<LocalLight>())
            .ToArray();
        if (camera is { } eye && locals.Length > MaxLocalLights)
            locals = [.. locals.OrderBy(l => MathF.Max(0, Vector3.Distance(l.Position, eye) - l.Range - l.Extents.Length())).ThenBy(l => Vector3.DistanceSquared(l.Position, eye)).Take(MaxLocalLights)];
        else if (locals.Length > MaxLocalLights) locals = locals[..MaxLocalLights];
        var pictures = PlacePictures(scene!, lights, locals);
        if (sun is null)
        {
            var virtualDirection = UniverseSky.DirectionToSun(scene!) is { } towards ? -towards : -Vector3.UnitY;
            var sunlight = UniverseSky.DirectionToSun(scene!) is null ? Vector3.Zero : new Vector3(1f, .97f, .9f) * 1.15f * UniverseSky.SunStrength(scene!);
            var virtualColor = sunlight;
            var virtualEnvironment = scene!.Environment;
            if (virtualEnvironment.Sky == SkyMode.Physical)
            {
                var atmosphere = Atmosphere.From(virtualEnvironment);
                virtualColor *= atmosphere.SunTint(-virtualDirection);
                if (virtualEnvironment.Ambient == AmbientMode.Sky)
                {
                    var (sky, ground) = atmosphere.AmbientLightUnderCloud(-virtualDirection, sunlight, virtualEnvironment.Clouds ? virtualEnvironment.CloudCoverage : 0);
                    (ambientSky, ambientGround) = (sky * virtualEnvironment.AmbientIntensity, ground * virtualEnvironment.AmbientIntensity);
                }
            }
            return new Lighting(virtualDirection, virtualColor, ambientSky) { Moon = MoonOf(scene, new Vector3(1.15f), virtualColor), Pictures = pictures, Locals = WithVirtual(locals, scene, camera, Darkness(ambientSky, sunlight, virtualDirection)), AmbientBelow = ambientGround, SunLight = sunlight, AmbientSh = SkyAmbientSh(virtualEnvironment, virtualDirection, sunlight, ambientSky, ambientGround), ProbeSkySh = SkyShFull(virtualEnvironment, virtualDirection, sunlight, ambientSky) }.WithReflections(virtualEnvironment, rawSky);
        }

        var direction = sun.Entity!.Transform.Forward();
        var fullSun = Rgb(sun);
        var sunLight = fullSun * UniverseSky.SunVisible(scene!);             // an eclipse takes its share, of the light on things and in the sky
        var color = sunLight;
        var environment = scene!.Environment;
        if (environment.Sky == SkyMode.Physical)
        {
            // The physical sky colours the sunlight (gold, then red, low in the sky) and the ambient light.
            var atmosphere = Atmosphere.From(environment);
            color = sunLight * atmosphere.SunTint(-direction);
            if (environment.Ambient == AmbientMode.Sky)
            {
                var (sky, ground) = atmosphere.AmbientLightUnderCloud(-direction, sunLight, environment.Clouds ? environment.CloudCoverage : 0);
                var intensity = MathF.Max(0, environment.AmbientIntensity);
                (ambientSky, ambientGround) = (sky * intensity, ground * intensity);
            }
        }
        return new Lighting(direction, color, ambientSky) { Moon = MoonOf(scene, fullSun, color), Pictures = pictures, Locals = WithVirtual(locals, scene, camera, Darkness(ambientSky, sunLight, direction)), Suns = suns, AmbientBelow = ambientGround, SunLight = sunLight, AmbientSh = SkyAmbientSh(environment, direction, sunLight, ambientSky, ambientGround), ProbeSkySh = SkyShFull(environment, direction, sunLight, ambientSky) }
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

    /// <summary>The light a laser's dot throws on what is around it: a small lamp just off the surface (null: it lands on nothing, or throws none).</summary>
    static LocalLight? Spill(ILightSource light)
    {
        if (light.DotSpill <= 0 || light.DotBrightness <= 0 || Laser.Shining(light, Water.Clock) <= 0 || Laser.Latest(light)?.Hit is not { } hit) return null;
        var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * light.Intensity * light.DotSpill * 0.6f;
        // (well off the surface, or it makes a bright spot of its own in the middle of a ring)
        return new LocalLight(hit.Point + hit.Normal * (0.45f + MathF.Min(light.DotSize, 1) * 0.5f), color, 3, Vector3.Zero, -1, -1) { Entity = light.Entity!.Id };
    }

    /// <summary>A point, spot, area or mesh light, for shaders: its colour, reach, shape and shadow.</summary>
    static LocalLight Local(ILightSource light, int shadowIndex)
    {
        var entity = light.Entity!;
        var renderer = light.Kind == LightType.Mesh ? entity.Get<MeshRenderer>() : null;
        var world = renderer?.DrawMatrix() ?? entity.Transform.WorldMatrix();
        Matrix4x4.Decompose(world, out var scale, out var rotation, out var position);
        var signedScale = scale;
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
                local = MeshShape(local, renderer, signedScale, rotation) with { Glowing = true };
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

    /// <summary>
    /// A primitive uses its analytic shape. Models use triangle regions for shading and an oriented box for range, shadows and animated fallback.
    /// </summary>
    static LocalLight MeshShape(LocalLight light, MeshRenderer? renderer, Vector3 scale, Quaternion rotation)
    {
        if (renderer is { Model.Length: > 0 } || renderer?.Entity?.Get<SplineMesh>() is { Enabled: true } || renderer?.Entity?.Get<Cloth>() is { Enabled: true } || renderer?.Entity?.Get<Rope>() is { Enabled: true } || renderer?.Entity?.Get<Ladder>() is { Enabled: true } || LevelBlock.MeshOf(renderer?.Entity) is not null)
        {
            var mesh = renderer!.Mesh();
            var bounds = mesh.Bounds;
            var middle = Vector3.Transform(bounds.Center * scale, rotation);
            return light with { Shape = LightShape.Box, Position = light.Position + middle, Extents = Vector3.Max(bounds.Size * Vector3.Abs(scale) * 0.5f, new Vector3(0.01f)),
                EmitterRegions = MeshEmitter.Samples(renderer, mesh, scale) };
        }
        return ShapeOf(light, renderer?.Shape ?? PrimitiveShape.Sphere, Vector3.Abs(scale));
    }

    static LocalLight ShapeOf(LocalLight light, PrimitiveShape shape, Vector3 scale) => shape switch
    {
        PrimitiveShape.Cube => light with { Shape = LightShape.Box, Extents = scale * 0.5f },
        PrimitiveShape.Cylinder => light with
        {
            Shape = LightShape.Capsule,
            // Z distinguishes a flat cap from a hemisphere in the shape shader.
            Extents = new Vector3(0.5f * MathF.Max(scale.X, scale.Z), scale.Y, 0.5f * MathF.Max(scale.X, scale.Z)),
        },
        PrimitiveShape.Capsule => light with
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
    public static IReadOnlyList<ILightSource> DirectionalLights(Scene? scene) =>
        scene?.Active<ILightSource>().Where(l => l.Enabled && l.Kind == LightType.Directional).ToList() ?? [];

    /// <summary>The light that casts shadows: the first active directional light with shadows on, if any.</summary>
    public static ILightSource? ShadowCaster(Scene? scene) =>
        scene?.Active<ILightSource>()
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
    Vector2 Origin = default) // the image's top-left in the editor window
{
    public float ScrollH { get; init; }
}
