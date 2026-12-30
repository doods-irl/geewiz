using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>What a view shows of a scene, for <see cref="SceneRenderer.Render"/>.</summary>
/// <param name="Background">Shown where there's no sky.</param>
/// <param name="PostProcessing">Apply the scene's volumes (exposure, bloom, tonemapping...).</param>
/// <param name="Eye">Where the camera is, exactly. Without it, it is worked out from <paramref name="ViewProjection"/>, which loses precision far from the world's centre.</param>
/// <param name="EyeViewProjection">
/// The view-projection as seen from the eye itself (the eye is the origin: no camera position in it), for <paramref name="Eye"/>. With both, meshes, shadows and the
/// view stay exact at any distance from the world's centre; <see cref="From"/> builds them.
/// </param>
public readonly record struct SceneView(Matrix4x4 ViewProjection, Vector4 Background, bool Sky = true, bool Fog = true, bool PostProcessing = true,
    Antialiasing Antialiasing = Antialiasing.None, Vector3? Eye = null, Matrix4x4? EyeViewProjection = null)
{
    /// <summary>For a view to work in (the Scene view): exposed from what it shows, these many stops brighter or darker, rather than as the game's camera would (null).</summary>
    public float? EditingExposure { get; init; }
    public Guid CameraId { get; init; }
    /// <summary>Override shader time for deterministic captures and offline playback.</summary>
    public float? ShaderTime { get; init; }

    /// <summary>A view from an eye position, given the rotation-only view (the eye at the origin) and the projection: exact whatever the eye's coordinates.</summary>
    public static SceneView From(Vector3 eye, Matrix4x4 eyeView, Matrix4x4 projection, Vector4 background, bool sky = true, bool fog = true, bool postProcessing = true,
        Antialiasing antialiasing = Antialiasing.None) =>
        new(Matrix4x4.CreateTranslation(-eye) * eyeView * projection, background, sky, fog, postProcessing, antialiasing, eye, eyeView * projection);
}

/// <summary>Draws a scene's meshes, and (for the Scene view) gizmos for cameras, lights and the selection.</summary>
public static class SceneRenderer
{
    static readonly Vector4 SelectionColor = new(1f, 0.62f, 0.15f, 1f);
    static readonly Vector4 CameraGizmoColor = new(0.85f, 0.85f, 0.9f, 0.8f);
    static readonly Vector4 LightGizmoColor = new(1f, 0.85f, 0.35f, 0.9f);
    static readonly Vector4 ColliderColor = new(0.45f, 0.95f, 0.45f, 0.9f);
    static readonly Vector4 TriggerColor = new(0.45f, 0.95f, 0.45f, 0.45f);


    static readonly long StartTicks = Environment.TickCount64;

    /// <summary>Seconds since the editor started: animated shaders and drifting clouds share it, so cloud shadows keep up with the clouds.</summary>
    public static float Seconds => (Environment.TickCount64 - StartTicks) / 1000f;

    /// <summary>
    /// Every active MeshRenderer with its shader and then its layers, lit by the scene's first light. Opaque
    /// objects first, then see-through ones from far to near so they blend over what's behind them.
    /// </summary>
    public static void DrawMeshes(IRenderContext context, Scene scene, Matrix4x4 viewProjection, bool fog = true) =>
        DrawScene(context, scene, viewProjection, fog, post: null);

    /// <summary>
    /// A whole frame of a scene: background or sky, everything in it, then post-processing from the scene's
    /// volumes (when any applies, the frame is drawn as light and finished at the end). Draw gizmos and grids after.
    /// </summary>
    public static void Render(IRenderContext context, Scene scene, in SceneView view)
    {
        using var profile = Profiler.Scope("Render: Scene");
        // A different scene: nothing of the last one may show through (reflections, exposure adaptation and the captured sky are kept between frames).
        var cache = CacheFor(context);
        if (!ReferenceEquals(cache.Scene, scene))
        {
            context.ResetHistory();
            cache.Scene = scene;
            cache.SkyTicks = 0;
            Array.Clear(cache.Owners);
        }
        RenderScene(context, scene, view);
    }

    [ThreadStatic] static bool _previewing;

    // The sky was drawn this frame (so the fog over it is wanted).
    [ThreadStatic] static bool _skyDrawn;

    /// <summary>
    /// Draws a small scene made for a preview (a material ball in the Inspector) without disturbing the real scene's drawing: it doesn't count
    /// as "a different scene" (which would forget the real one's reflections and history every frame) and takes no part in reflection captures.
    /// Shiny surfaces therefore reflect a flat ambient colour in a preview.
    /// </summary>
    public static void RenderPreview(IRenderContext context, Scene scene, in SceneView view)
    {
        _previewing = true;
        try { RenderScene(context, scene, view); }
        finally { _previewing = false; }
    }

    static void RenderScene(IRenderContext context, Scene scene, in SceneView view)
    {
        using var clock = Water.HoldClock();
        Atmosphere.ApplySun(scene);
        var cameraPosition = view.Eye ?? RenderView.CameraPositionOf(view.ViewProjection);
        PostSettings post;
        // A material debug view shows values as they are: no post-processing to change them.
        var showsData = DebugViews.ShowsData(DebugViews.Current);
        using (Profiler.Scope("Render: Post settings")) post = view.PostProcessing && !showsData ? PostSettings.Blend(scene, cameraPosition, view.Antialiasing, view.CameraId) : new PostSettings();
        if (DebugViews.Current is DebugView.ScreenOcclusion or DebugView.BentNormals)
        {
            post.ShowOcclusion = true;
            post.ShowBentNormals = DebugViews.Current == DebugView.BentNormals;
            if (post.ShowBentNormals) post.HorizonSampling = true;
            post.Antialiasing = Antialiasing.None;
        }
        post.ShowExposure = DebugViews.Current == DebugView.Exposure;
        post.ShowHistory = DebugViews.Current == DebugView.TemporalHistory;
        if (view.PostProcessing && view.EditingExposure is { } stops) post.ForEditing(stops);
        // Water mirrors what is around it from the frame on screen, which needs last frame's picture kept: ask for it (too faint to change anything else) where there is water that reflects
        // and the frame is already being drawn as light (a scene with no volume or physical camera keeps its plain pipeline, and its water reflects the sky).
        if (!post.IsNeutral && post.Reflections <= 0 &&
            (CacheFor(context).LooksBehind || scene.Active<Water>().Any(w => w.Enabled && w.Reflection > 0) ||
             scene.Active<River>().Any(r => r.Enabled && r.Reflection > 0) || scene.Active<FlowingWater>().Any(w => w.Enabled && w.Reflection > 0)))
            post.Reflections = 0.001f;
        var hdr = !post.IsNeutral;
        var background = new Vector3(view.Background.X, view.Background.Y, view.Background.Z);
        // Under water there is no sky: the background is the colour of the water far away.
        UnderwaterFrame? under;
        using (Profiler.Scope("Render: Underwater check")) under = Underwater.At(scene, cameraPosition) is { } state ? UnderwaterLook(state, Lighting.From(scene)) : (UnderwaterFrame?)null;
        if (under is { } below) background = below.Colour;
        context.Clear(new Vector4(hdr ? Atmosphere.Linear(background) : background, view.Background.W));
        _skyDrawn = false;
        if (showsData) context.Clear(new Vector4(0, 0, 0, 1));
        else if (view.Sky && under is null)
            using (Profiler.Scope("Render: Sky"))
            {
                _skyDrawn = true;
                DrawSky(context, scene, view.ViewProjection, !hdr ? SkyOutput.Display : post.TonemapsSky ? SkyOutput.Raw : SkyOutput.Linear);
            }
        // Sky has its own reconstruction. Shift geometry in clip space, including the
        // camera-relative matrix used far from the world origin.
        var vp = view.ViewProjection;
        var relative = view.EyeViewProjection;
        if (post.Antialiasing == Antialiasing.TAA && !_previewing && new Vector3(vp.M14, vp.M24, vp.M34).LengthSquared() > 0.5f)
        {
            var offset = context.TemporalJitter(view.CameraId);
            var shift = Matrix4x4.CreateTranslation(2 * offset.X / context.Width, 2 * offset.Y / context.Height, 0);
            vp *= shift;
            relative *= shift;
        }
        var (drawn, solids) = DrawScene(context, scene, vp, view.Fog, hdr ? post : null, view.Eye, relative, view.ShaderTime);
        if (hdr) context.PostProcess(post, drawn, solids);
    }

    /// <summary>
    /// How far a view from <paramref name="eye"/> has to see to hold all the land its terrains carry on into (0 without any): what is carried on is always visible.
    /// </summary>
    public static float LandReach(Scene scene, Vector3 eye)
    {
        var reach = 0f;
        foreach (var terrain in scene.Active<Terrain>())
            if (terrain is { ContinueBeyondEdges: true, Entity: { } entity })
                reach = MathF.Max(reach, Vector3.Distance(eye, entity.Transform.WorldPosition()) + terrain.Beyond.Extent * 1.45f);
        return MathF.Min(reach, 200_000f);
    }

    /// <summary>
    /// What turns a perspective view-projection into the same one seeing at least <paramref name="far"/> metres: multiply it on after. <paramref name="eyeViewProjection"/> is
    /// the view without the eye's position (which its near and far planes are read from). Identity when it already sees that far, or isn't a perspective.
    /// </summary>
    public static Matrix4x4 FarPlaneTo(Matrix4x4 eyeViewProjection, float far)
    {
        var m = eyeViewProjection;
        var forward = new Vector3(m.M14, m.M24, m.M34);
        if (MathF.Abs(forward.LengthSquared() - 1) > 0.01f) return Matrix4x4.Identity;
        var a = -Vector3.Dot(new Vector3(m.M13, m.M23, m.M33), forward);   // the projection's own M33 and M43
        var b = m.M43;
        if (a >= -1e-6f || MathF.Abs(b) < 1e-9f) return Matrix4x4.Identity;
        var near = b / a;
        var now = a + 1 >= -1e-7f ? float.PositiveInfinity : a * near / (a + 1);   // a is -far / (far - near): just past -1, nearer -1 the further it sees
        if (near <= 0 || !(far > now)) return Matrix4x4.Identity;
        var (wantedA, wantedB) = (far / (near - far), near * far / (near - far));
        var correction = Matrix4x4.Identity;
        correction.M33 = wantedB / b;
        correction.M43 = correction.M33 * a - wantedA;
        return correction;
    }

    /// <summary>The scene's objects. With <paramref name="post"/>, drawn as light for post-processing to finish.</summary>
    static (RenderView View, OutlineObject[] Solids) DrawScene(IRenderContext context, Scene scene, Matrix4x4 viewProjection, bool fog, PostSettings? post,
        Vector3? eye = null, Matrix4x4? eyeViewProjection = null, float? shaderTime = null)
    {
        Atmosphere.ApplySun(scene); // the sun follows the time of day, if the environment says so
        // Land carried on past a terrain is always seen: a view whose far plane would cut it off sees further.
        if (eye is { } from && eyeViewProjection is { } turned && LandReach(scene, from) is > 0 and var reach)
        {
            var further = FarPlaneTo(turned, reach);
            (viewProjection, eyeViewProjection) = (viewProjection * further, turned * further);
        }
        var items = FrameItems.Take();
        try { return DrawScene(context, scene, items, viewProjection, fog, post, eye, eyeViewProjection, shaderTime); }
        finally { CacheFor(context).LooksBehind = items.LooksBehind; items.Release(); }
    }

    static (RenderView View, OutlineObject[] Solids) DrawScene(IRenderContext context, Scene scene, FrameItems items, Matrix4x4 viewProjection, bool fog, PostSettings? post,
        Vector3? eye, Matrix4x4? eyeViewProjection, float? shaderTime)
    {
        var cameraPosition = eye ?? RenderView.CameraPositionOf(viewProjection);
        using (Profiler.Scope("Render: Gather")) items.Gather(scene, cameraPosition);   // what every pass below walks, worked out once (far objects as their coarser levels)
        // Far from the world's centre a float cannot hold a position to better than centimetres, then metres. So the frame is drawn relative to a
        // nearby origin: the view without the camera's position in it, world matrices and shadows all taken relative to that origin.
        var origin = RenderView.OriginFor(cameraPosition);
        Matrix4x4? relative = eyeViewProjection is { } fromEye ? Matrix4x4.CreateTranslation(origin - cameraPosition) * fromEye : null;
        var relativeViewProjection = relative ?? Matrix4x4.CreateTranslation(origin) * viewProjection;
        var rawSky = post?.TonemapsSky == true;
        Lighting lighting;
        using (Profiler.Scope("Render: Lighting")) lighting = Lighting.From(scene, rawSky, cameraPosition) with { Decals = DecalView.From(scene, cameraPosition) };   // (lamps and other virtual lights near the camera are included)
        using (Profiler.Scope("Render: Local shadows")) RenderLocalShadows(context, scene, items, lighting, cameraPosition, origin);
        using (Profiler.Scope("Render: What hides what")) items.StartOcclusion(scene, relativeViewProjection, cameraPosition, origin);   // (worked out on another thread while the shadows are drawn)
        var time = shaderTime ?? Seconds;
        var under = Underwater.At(scene, cameraPosition) is { } state ? UnderwaterLook(state, lighting) : (UnderwaterFrame?)null;
        ShadowView? sunShadow;
        using (Profiler.Scope("Render: Sun shadows")) sunShadow = RenderShadows(context, scene, items, relativeViewProjection, cameraPosition, origin, lighting.MoonLeads ? lighting.Moon!.Value.Direction : null);
        var clouds = CloudView.From(scene.Environment, lighting, time, GraphicsSettings.Current);
        var view = new RenderView(viewProjection, cameraPosition, lighting.ByTheBrightest(), time,      // (things are lit by the moon when the sun has gone; the sky and the air above stay the sun's)
            sunShadow, under?.Fog ?? (fog ? FogView.From(scene.Environment, lighting, rawSky)?.UnderClouds(clouds, cameraPosition) : null),
            clouds, Hdr: post is not null, Reflections: post?.Reflections ?? 0,
            Origin: origin, RelativeViewProjection: relative,
            Wind: new WindView(scene.Environment.WindVector(), scene.Environment.WindStrength, scene.Environment.WindSpeed, scene.Environment.WindGustiness),
            Underwater: under?.View, Benders: items.BendersNear(cameraPosition, origin)) { Wetness = Weather.Of(scene)?.Wetness ?? 0 };
        if (under == null && view.Fog is { Mode: FogMode.Atmosphere } airFog &&
            scene.Environment is { Sky: SkyMode.Physical, AerialPerspectiveLut: true } environment &&
            (rawSky || DebugViews.Current is DebugView.AirTransmission or DebugView.AirScattering) && !_mirroring)
        {
            using var airTime = Profiler.Scope("Render: Air");
            var atmosphere = Atmosphere.From(environment);
            var table = AirPaths.GetValue(scene, _ => new AerialPerspective());
            float exposure = MathF.Pow(2, Math.Clamp(environment.Exposure,-10,10));
            float shade = clouds?.SkyShadeAt(cameraPosition) ?? 0;
            float beam = clouds?.ShadowAt(cameraPosition) ?? 1;
            view = view with
            {
                AirPaths = table.Update(atmosphere,cameraPosition.Y,airFog.SunDirection,environment.AtmosphereFogScale),
                AirSun = lighting.SunLight * atmosphere.SkyScale * exposure,   // (the air in front of things is as bright as the sky behind them)
                AirNight = atmosphere.NightLight * exposure,
                AirPhase = new(atmosphere.MieAnisotropy,atmosphere.MultipleScattering,shade,beam)
            };
        }
        if (scene.Environment.LandscapeBounce > 0 && sunShadow?.Terrain is { Length: > 0 } levels)
        {
            using var bounceTime = Profiler.Scope("Render: Landscape bounce");
            var field = BounceFields.GetValue(scene, _ => new LandscapeBounce());
            var landGrid = levels[Math.Min(1, levels.Length-1)];
            view = view with { LandLight = field.Update(landGrid, scene), LandBounds = field.Bounds,
                LandStrength = Math.Clamp(scene.Environment.LandscapeBounce, 0, 2) };
        }
        if (ShadedByCrowns(scene))
        {
            var crowns = CanopySkies.GetValue(scene, _ => new CanopySky());
            if (crowns.Update(scene) is { } sky)
                view = view with { CanopySky = sky, CanopySkyBounds = crowns.Bounds, CanopySkyStrength = Math.Clamp(scene.Environment.CanopyShade, 0, 1) };
        }
        // The canopy map, for the plants on the ground under the trees (the terrain reads its own copy through its material).
        if (scene.Active<Terrain>().FirstOrDefault(t => t.Landscape is { CanopyWidth: > 0, CanopyMap.Length: > 0 }) is { } wooded
            && Textures.Load(wooded.Landscape!.CanopyMap!) is { } canopy)
        {
            var place = wooded.Entity!.Transform.WorldMatrix();
            view = view with { Canopy = canopy, CanopyRect = new(place.M41, place.M43, 1 / wooded.Landscape.CanopyWidth, 1 / wooded.Landscape.CanopyWidth) };
        }
        // The baked light probes, for everything drawn below to take its ambient light from (they were once only handed on after the drawing, so nothing used them).
        if (LightProbeGrid.In(scene) is { Baked: { } baked } grid && grid.Strength > 0)
        {
            using (Profiler.Scope("Render: Probe sun bounce")) ProbeSunRelight.Tick(scene, grid, lighting);     // (worked out again in the background when the sun has moved)
            bool gpuRelight = context.CanRelightProbes(baked);
            if (!gpuRelight)
                using (Profiler.Scope("Render: Probe coefficients")) ProbeCombine.Tick(baked, lighting);
            view = view with { Probes = new ProbeGridView(baked, Math.Clamp(grid.Strength, 0, 1), grid.Fade) { GpuRelight = gpuRelight } };
        }
        using (Profiler.Scope("Coastal wash"))
        {
            float nearest = float.PositiveInfinity;
            foreach (var ocean in scene.Active<Water>())
            {
                if (!ocean.Enabled || !ocean.Infinite || !ocean.PersistentSurf) continue;
                var offset = Vector3.Abs(cameraPosition - ocean.Entity!.Transform.WorldPosition());
                var gap = Vector2.Max(Vector2.Zero, new Vector2(offset.X, offset.Z) - ocean.DepthArea * 0.5f);
                float distance = gap.LengthSquared() + offset.Y * offset.Y;
                if (distance >= nearest || distance > 1500 * 1500) continue;
                if (ocean.CoastAt(Water.Clock) is not { } coast) continue;
                nearest = distance;
                view = view with { Coast = coast };
            }
        }
        if (Geewiz.GrassTrail.Of(scene) is { Active: true } trodden) view = view with { GrassTrail = trodden.Texture, GrassTrailRect = trodden.Rect };

        using (Profiler.Scope("Render: What hides what")) items.FinishOcclusion();
        // Keep water depth sheets independent from the optional outline geometry.
        OutlineObject[] solids;
        bool inked;
        using (Profiler.Scope("Render: Solids")) (solids, inked) = CollectSolids(scene, items, cameraPosition, view, context.UsesSceneDepth);
        if (view.Reflections > 0) context.PrepareScreenReflections(view, solids, post!);

        // Reflections: the sky and probes are captured now, while this frame's shadows are ready to reuse.
        IReadOnlyList<ReflectionProbe> probes;
        var skyCaptured = false;
        using (Profiler.Scope("Render: Reflections"))
        {
            probes = ReflectionProbe.In(scene);
            var reflective = !_previewing && items.Reflective;
            skyCaptured = reflective && CaptureReflections(context, scene, items, view, probes, rawSky ? SkyOutput.Raw : SkyOutput.Linear);
        }

        // The water's mirror image, drawn before the objects so the water can read it.
        _mirrorLevel = null;
        if (!_previewing && !_mirroring && under is null && MirrorWater(scene, view) is { } water)
        {
            var level = water.Level;
            var mirrored = Mirrored(view, level);
            var sky = SkyView.From(scene, view.Lighting, view.Time, rawSky ? SkyOutput.Raw : SkyOutput.Linear);
            _mirroring = true;
            try
            {
                if (context.CapturePlanar(level - 0.1f, () =>
                    {
                        context.Clear(Vector4.Zero);
                        if (scene.Environment.Sky != SkyMode.Color) context.DrawSky(sky, mirrored.ViewProjection);
                        DrawObjects(context, scene, items, mirrored, probes, skyCaptured);
                    })) _mirrorLevel = level;
            }
            finally { _mirroring = false; }
        }

        var instancedSolids = context.UsesSceneDepth ? null : new List<InstancedSolid>();
        // The sky behind the fog is as fogged as the land at the edge of the view. (A physical sky already holds its own air: atmosphere fog adds nothing to it.)
        if (_skyDrawn && view.Fog is { } skyFog && under is null && !DebugViews.ShowsData(DebugViews.Current)
            && !(skyFog.Mode == FogMode.Atmosphere && scene.Environment.Sky == SkyMode.Physical))
            context.DrawSkyFog(skyFog, view);
        using (Profiler.Scope("Render: Objects")) DrawObjects(context, scene, items, view, probes, skyCaptured, instancedSolids);
        if (inked) using (Profiler.Scope("Render: Outlines")) context.DrawOutlines(view, solids);
        using (Profiler.Scope("Render: Particles")) DrawParticles(context, scene, view);
        view = instancedSolids is { Count: > 0 } ? view with { InstancedSolids = [.. instancedSolids] } : view;
        view = items.Sheets.Count > 0 ? view with { Sheets = [.. items.Sheets] } : view;
        return (view, solids);
    }

    // The water this frame's mirror image was drawn for (its surface height), and whether the scene is being drawn for it now.
    [ThreadStatic] static float? _mirrorLevel;
    [ThreadStatic] static bool _mirroring;

    /// <summary>How much further away copies (trees, rocks) are taken to be in the water's mirror image when their level of detail is chosen.</summary>
    const float MirrorLodScale = 2.5f;

    /// <summary>How much further away copies are taken to be in the sun's shadow when their level of detail is chosen.</summary>
    const float ShadowLodScale = 2f;

    /// <summary>The water that gets the mirror image this view: reflecting, in view, below the camera, and the nearest such.</summary>
    static Water? MirrorWater(Scene scene, in RenderView view)
    {
        Water? best = null;
        var closest = float.MaxValue;
        var frustum = new Frustum(view.RelativeVP);
        foreach (var water in scene.Active<Water>())
        {
            if (!water.Enabled || water.Reflection <= 0 || !water.PlanarReflections || view.CameraPosition.Y <= water.Level + 0.05f) continue;
            var (mesh, world) = water.Sheet(view.CameraPosition);
            if (!frustum.Intersects(mesh.Bounds, view.Rebase(world))) continue;
            var centre = world.Translation;
            var distance = water.Contains(view.CameraPosition) ? 0 : Vector2.Distance(new Vector2(centre.X, centre.Z), new Vector2(view.CameraPosition.X, view.CameraPosition.Z));
            if (distance < closest) (best, closest) = (water, distance);
        }
        return best;
    }

    /// <summary>The view flipped about a level surface: what the water there shows.</summary>
    public static RenderView Mirrored(in RenderView view, float level)
    {
        static Matrix4x4 Flip(float height) => Matrix4x4.CreateScale(1, -1, 1) * Matrix4x4.CreateTranslation(0, 2 * height, 0);
        var eye = view.CameraPosition;
        return view with
        {
            ViewProjection = Flip(level) * view.ViewProjection,
            RelativeViewProjection = Flip(level - view.Origin.Y) * view.RelativeVP,
            CameraPosition = eye with { Y = 2 * level - eye.Y },
            Hdr = true,
            Reflections = 0,
        };
    }

    /// <summary>What being under water looks like: <see cref="Colour"/> is the water far away (the background, and what things fade into), <see cref="Fog"/> fades each colour at its own rate, <see cref="View"/> is what surface shaders get.</summary>
    public readonly record struct UnderwaterFrame(FogView Fog, UnderwaterView View, Vector3 Colour);

    /// <summary>
    /// The look of a camera under water. The far water is the deep colour with some of the shallow one, as bright as the light that reaches it (the sun's height and the ambient light: night is dark) and
    /// darker the deeper the camera is. Red fades fastest with distance, so far things turn blue-green and then to the colour of the water itself.
    /// </summary>
    public static UnderwaterFrame UnderwaterLook(UnderwaterState state, Lighting lighting)
    {
        static float Luminance(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        var look = state.Look;
        var sun = Luminance(lighting.Color) * MathF.Max(-lighting.Direction.Y, 0);
        var light = Math.Clamp(Luminance(lighting.Ambient) + sun, 0.06f, 1f);
        var meanAbsorption = (look.Absorption.X + look.Absorption.Y + look.Absorption.Z) / 3;
        var colour = Vector3.Lerp(look.DeepColor, look.ShallowColor, 0.4f) * light * Math.Clamp(MathF.Exp(-state.Depth * meanAbsorption * 0.35f), 0.12f, 1f);
        var fog = new FogView(FogMode.Atmosphere, colour, 0, 1, 0, look.Absorption * 0.7f, colour, Vector3.UnitY);
        return new UnderwaterFrame(fog, new UnderwaterView(state.Level, look.Absorption, look.Caustics), colour);
    }

    /// <summary>The particles of every active system that has some alive, and the lines and trails: far ones first, so they blend in order.</summary>
    static void DrawParticles(IRenderContext context, Scene scene, RenderView view)
    {
        var (right, up) = CameraAxes(view.ViewProjection);
        var tints = new List<(ParticleBatch? Batch, RibbonBatch? Ribbon, float Distance)>();
        foreach (var system in scene.Active<ParticleSystem>())
        {
            if (!system.Enabled || system.ParticleCount == 0 || system.Entity is not { } entity) continue;
            if (system.Gather(view.CameraPosition, right, up, LitTint(system.Lit, view.Lighting)) is { } batch)
                tints.Add((batch, null, Vector3.DistanceSquared(entity.Transform.WorldPosition(), view.CameraPosition)));
        }
        foreach (var ribbon in scene.Active<RibbonRenderer>())
        {
            if (!ribbon.Enabled || ribbon.Entity is null) continue;
            var tint = LitTint(ribbon.Lit, view.Lighting);
            if (ribbon is TrailRenderer trail) foreach (var stretch in trail.GatherAll(view.CameraPosition, tint, view.Time)) AddRibbon(stretch);
            else if (ribbon.Gather(view.CameraPosition, tint, view.Time) is { } line) AddRibbon(line);
        }
        void AddRibbon(RibbonBatch ribbon)
        {
            var middle = ribbon.Pieces[ribbon.Pieces.Length / 2];
            tints.Add((null, ribbon, Vector3.DistanceSquared((middle.From + middle.To) / 2, view.CameraPosition)));
        }
        foreach (var (batch, ribbon, _) in tints.OrderByDescending(t => t.Distance))
            if (batch is not null) context.DrawParticles(batch, view);
            else if (ribbon is not null) context.DrawRibbon(ribbon, view);
    }

    /// <summary>What light does to a lit system's colours: its ambient and the main light, so smoke at night is dark.</summary>
    public static Vector3 LitTint(bool lit, Lighting lighting)
    {
        if (!lit) return Vector3.One;
        var light = lighting.Ambient + lighting.Color * 0.5f;
        return Vector3.Clamp(new Vector3(MathF.Pow(light.X, 1 / 2.2f), MathF.Pow(light.Y, 1 / 2.2f), MathF.Pow(light.Z, 1 / 2.2f)), Vector3.Zero, Vector3.One);
    }

    /// <summary>The camera's right and up directions in the world, from its view-projection.</summary>
    public static (Vector3 Right, Vector3 Up) CameraAxes(Matrix4x4 viewProjection)
    {
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return (Vector3.UnitX, Vector3.UnitY);
        Vector3 At(float x, float y)
        {
            var h = Vector4.Transform(new Vector4(x, y, 0.5f, 1), inverse);
            return new Vector3(h.X, h.Y, h.Z) / h.W;
        }
        var origin = At(0, 0);
        return (Vector3.Normalize(At(1, 0) - origin), Vector3.Normalize(At(0, 1) - origin));
    }

    /// <summary>The scene's meshes: opaque ones first, then see-through ones from far to near. Each reflects the probe it's inside.</summary>
    static void DrawObjects(IRenderContext context, Scene scene, FrameItems items, RenderView view, IReadOnlyList<ReflectionProbe>? probes, bool skyCaptured, List<InstancedSolid>? solids = null)
    {
        var blended = new List<(Entity Entity, MeshRenderer Renderer, Shader Shader, Matrix4x4 World, Mesh Mesh)>();
        var copies = new List<(MeshRenderer Renderer, MeshInstances Instances, Shader Shader)>();
        var painted = new List<(Entity Entity, IInstanceLayers Layers)>();
        // Tested in the frame's own space (positions relative to the render origin), where it stays exact however far from the world's centre the camera is.
        var frustum = new Frustum(view.RelativeVP);
        var culled = 0;
        var hidden = _mirroring ? null : items.Occlusion;
        foreach (var source in items.Layers)
            if (source is Component { Entity: { } owner }) painted.Add((owner, source));
        foreach (var item in items.Meshes)
        {
            var (renderer, entity, shader, world) = (item.Renderer, item.Entity, item.Shader, item.World);
            if (item.Instances is { } instances)
            {
                copies.Add((renderer, instances, shader)); // the copies are drawn below, in one call each
                continue;
            }
            var place = view.Rebase(world);
            if (!frustum.Intersects(item.Mesh.Bounds, place)) { culled++; continue; } // certainly off screen
            if (hidden is not null && item.KeepsShape && hidden.Hides(item.Mesh.Bounds, place)) continue; // behind something solid
            if (shader.Blend != ShaderBlend.Opaque) { blended.Add((entity, renderer, shader, world, item.Mesh)); continue; }
            if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, world.Translation, skyCaptured));
            Draw(context, renderer, shader, world, view, item.Mesh);
        }
        if (culled > 0) Profiler.Add("Objects culled", culled);
        foreach (var (renderer, instances, shader) in copies.Where(c => c.Shader.Blend == ShaderBlend.Opaque))
            DrawCopies(context, renderer, instances, view, frustum, probes, skyCaptured, solids, hidden);
        using (Profiler.Scope("Objects: Vegetation"))
        {
            using (Profiler.Scope("Vegetation: gather")) GatherAhead(items, painted.Select(p => p.Layers), view, frustum);
            foreach (var (owner, source) in painted) if (source is not AnimatedCrowd) DrawLayers(context, items, owner, source, view, frustum, probes, skyCaptured, opaque: true, solids);
        }
        using (Profiler.Scope("Objects: Terrain")) TerrainRenderer.Draw(context, scene, view, probes, skyCaptured);
        // Current-frame depth must include the landscape before testing the crowd.
        using (Profiler.Scope("Objects: Crowds"))
            foreach (var (owner, source) in painted) if (source is AnimatedCrowd) DrawLayers(context, items, owner, source, view, frustum, probes, skyCaptured, opaque: true, solids);
        foreach (var (owner, source) in painted) DrawLayers(context, items, owner, source, view, frustum, probes, skyCaptured, opaque: false);
        // See-through copies are drawn after the opaque things, but not sorted among themselves (there are too many to sort each frame).
        foreach (var (renderer, instances, shader) in copies.Where(c => c.Shader.Blend != ShaderBlend.Opaque))
            DrawCopies(context, renderer, instances, view, frustum, probes, skyCaptured, hidden: hidden);
        if (hidden is { Hidden: > 0 })
        {
            Profiler.Add("Hidden behind things", hidden.Hidden);
            Profiler.Add("What hides what (ms, own thread)", hidden.Milliseconds);
        }
        // Flat things say what goes over what; with some about, everything see-through is sorted by its order, then by how deep in the picture it is, then lower over higher.
        var orders = new Dictionary<Entity, int>();
        foreach (var (entity, _, _, _, _) in blended) if ((entity.Get<Sprite>() as IDrawOrder ?? entity.Get<Tilemap>()) is { } flat) orders[entity] = flat.Order;
        var (seen, eye) = (view.ViewProjection, view.CameraPosition);
        var sorted = orders.Count == 0 ? blended.OrderByDescending(b => Vector3.DistanceSquared(b.World.Translation, eye))
            : blended.OrderBy(b => orders.GetValueOrDefault(b.Entity)).ThenByDescending(b => MathF.Round(Vector4.Transform(new Vector4(b.World.Translation - eye, 0), seen).W * 200)).ThenByDescending(b => b.World.Translation.Y);
        foreach (var (_, renderer, shader, world, mesh) in sorted)
        {
            if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, world.Translation, skyCaptured));
            Draw(context, renderer, shader, world, view, mesh);
        }
    }

    /// <summary>
    /// What a component that makes many copies (painted things, a tree) asks to have drawn: for each of its layers, the copies in view, one draw per level of detail.
    /// Opaque layers go before the terrain, see-through ones after.
    /// </summary>
    static void DrawLayers(IRenderContext context, FrameItems items, Entity owner, IInstanceLayers source, in RenderView view, in Frustum frustum, IReadOnlyList<ReflectionProbe>? probes, bool skyCaptured, bool opaque, List<InstancedSolid>? solids = null)
    {
        // A mirror image has no water in it (it is what the water shows) and no grass or ground cover (too much to draw twice, too small to see in ripples).
        // The reflected camera looks up at the underside of adjoining rivers.
        // Capturing those faces paints a dark rectangle over the receiving water.
        if (_mirroring && source is Water or River or ShallowWater) return;
        var mirrors = !_mirroring && source is Water surface && _mirrorLevel is { } level && MathF.Abs(surface.Level - level) < 0.5f;
        foreach (var layer in items.LayersOf(source))
        {
            var shader = ShaderOf(layer.Settings);
            if ((shader.Blend == ShaderBlend.Opaque) != opaque || layer.Field.IsEmpty) continue;
            if (_mirroring && layer.ShadowDistance > 0) continue;
            if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, owner.Transform.WorldPosition(), skyCaptured));
            // Opaque layers that cast shadows (trees, rocks) are solid things for fog, ambient occlusion and depth of field; grass and flowers are not (too thin, and too many).
            var solid = opaque && layer.CastShadows && layer.ShadowDistance <= 0 && solids is not null;   // (grass and cover cast shadows from near the camera but are not solids: ambient occlusion and fog would draw every blade)
            var mask = solid ? MaskOf(layer.Settings) : null;
            if (mirrors) context.UsePlanar(true);
            // In the water's mirror image (drawn at half size and seen through ripples) the copies go coarser sooner, and switch level outright rather than fading across.
            SetLevels(layer, shader, source, items);
            using var listed = Profiler.Scope("Vegetation: list");
            foreach (var draw in layer.Field.Visible(frustum, view.CameraPosition, layer.DrawDistance, view.Origin))
            {
                if (opaque && view.Hdr && !_mirroring && source is AnimatedCrowd crowd)
                    context.DrawCrowdMotion(crowd,draw.Mesh,draw.Worlds.AsSpan(0,draw.Count),view);
                DrawPass(context, draw.Mesh, layer.Settings, shader, default, view.AtLevel(draw.Level) with { LevelFade = draw.Fade }, layer.ReceiveShadows, draw.Worlds.AsSpan(0, draw.Count));
                if (solid) solids!.Add(new InstancedSolid(draw.Mesh, draw.Worlds, draw.Count, mask));
            }
            layer.Field.LodScale = 1;
            layer.Field.Occlusion = null;
            if (mirrors) context.UsePlanar(false);
        }
    }

    static void SetLevels(InstanceLayer layer, Shader shader, IInstanceLayers source, FrameItems items)
    {
        layer.Field.Occlusion = _mirroring || source is AnimatedCrowd ? null : items.Occlusion;
        layer.Field.FadeAtOrigin = shader.Reference == "Character";
        var width = source is AnimatedCrowd actors ? Math.Clamp(actors.GeometryFade, 0, .5f) : .35f;   // (a third of the distance: a tree is some seconds in the band as you walk, so no single moment shows)
        layer.Field.Dissolve = shader.Dissolves && !_mirroring ? width : 0;
        layer.Field.LodScale = _mirroring ? MirrorLodScale : 1;
    }

    // A forest is a few hundred fields of thousands of copies each. Which are in view, at which level, is worked out for each field alone, so all the cores do it at
    // once; the draws are then recorded in order on this thread, which finds the work done.
    static void GatherAhead(FrameItems items, IEnumerable<IInstanceLayers> sources, in RenderView view, Frustum frustum)
    {
        var fields = new List<(InstanceField Field, float Distance)>();
        var plants = new List<(InstanceField Field, float Distance)>();
        var seen = new HashSet<InstanceField>(ReferenceEqualityComparer.Instance);
        foreach (var source in sources)
        {
            if (source is AnimatedCrowd) continue;
            foreach (var layer in items.LayersOf(source))
            {
                if (!layer.Field.GrowsAhead && !layer.Field.GathersAhead || _mirroring && layer.ShadowDistance > 0) continue;
                var shader = ShaderOf(layer.Settings);
                if (shader.Blend != ShaderBlend.Opaque || !seen.Add(layer.Field)) continue;
                if (layer.Field.GrowsAhead) { layer.Field.Occlusion = _mirroring ? null : items.Occlusion; plants.Add((layer.Field, layer.DrawDistance)); continue; }
                SetLevels(layer, shader, source, items);
                fields.Add((layer.Field, layer.DrawDistance));
            }
        }
        var (camera, origin) = (view.CameraPosition, view.Origin);
        InstanceField.GrowAhead(plants, frustum, camera, origin);
        fields.AddRange(plants);
        Spread(fields, f => f.Field.GatherVisible(frustum, camera, f.Distance, origin));
    }

    // One at a time to whichever core is free: some fields hold a hundred times what others do.
    static void Spread<T>(List<T> work, Action<T> act)
    {
        if (work.Count < 4) { foreach (var item in work) act(item); return; }
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(work, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), act);
    }

    /// <summary>The copies of a <see cref="MeshInstances"/> that are in view, drawn with the renderer's shaders (the base one, then its layers) in one call each.</summary>
    static void DrawCopies(IRenderContext context, MeshRenderer renderer, MeshInstances instances, in RenderView view, in Frustum frustum, IReadOnlyList<ReflectionProbe>? probes, bool skyCaptured, List<InstancedSolid>? solids = null, OcclusionBuffer? hidden = null)
    {
        var shader = ShaderOf(renderer);
        // One probe for the whole field: the one at its middle.
        if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, renderer.Entity!.Transform.WorldPosition(), skyCaptured));
        // One draw per level of detail that has copies in view, each with its own mesh.
        foreach (var draw in instances.Visible(frustum, view.CameraPosition, view.Origin, hidden))
        {
            var visible = draw.Worlds.AsSpan(0, draw.Count);
            DrawPass(context, draw.Mesh, renderer, shader, default, view.AtLevel(draw.Level) with { NoDecals = !renderer.ReceiveDecals }, renderer.ReceiveShadows, visible);
            if (solids is not null && renderer.CastShadows && shader.Blend == ShaderBlend.Opaque) solids.Add(new InstancedSolid(draw.Mesh, draw.Worlds, draw.Count));
            foreach (var layer in renderer.Layers)
                if (layer.Enabled) DrawPass(context, draw.Mesh, layer, ShaderOf(layer), default, view.AtLevel(draw.Level) with { NoDecals = !renderer.ReceiveDecals }, renderer.ReceiveShadows, visible);
        }
    }

    /// <summary>The reflections for something at <paramref name="position"/>: the probe it's most inside (if any) over the sky's.</summary>
    internal static ProbeUse ProbeFor(IReadOnlyList<ReflectionProbe>? probes, Vector3 position, bool skyCaptured)
    {
        if (probes is null || probes.Count == 0) return new ProbeUse(skyCaptured);
        var (probe, weight) = ReflectionProbe.Strongest(probes, position);
        if (probe?.Entity is not { } entity) return new ProbeUse(skyCaptured);
        var center = entity.Transform.WorldPosition();
        var half = Vector3.Abs(probe.Size) / 2;
        return new ProbeUse(skyCaptured, probes.ToList().IndexOf(probe) + 1, weight, center, center - half, center + half, probe.BoxProjection, probe.Intensity);
    }

    // What was captured when, so reflections are refreshed as each probe asks (and not twice in a frame by two views).
    sealed class CaptureState
    {
        public Scene? Scene;
        public bool LooksBehind;      // something in it did, last frame
        public long SkyTicks;
        public readonly ReflectionProbe?[] Owners = new ReflectionProbe?[1 + ReflectionProbe.Maximum];
        public readonly int[] Signatures = new int[1 + ReflectionProbe.Maximum];
        public readonly long[] Ticks = new long[1 + ReflectionProbe.Maximum];
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, CaptureState> Captures = new();

    static CaptureState CacheFor(IRenderContext context) =>
        Captures.GetValue(context.ReflectionCacheKey, static _ => new CaptureState());

    /// <summary>Forgets what's been captured, so the sky and every probe are captured again next frame (tests, or after the GPU context is recreated).</summary>
    public static void ForgetReflectionCaptures() => Captures.Clear();

    /// <summary>How often the sky's reflection is refreshed (the sun moves, clouds drift), in milliseconds.</summary>
    public const long SkyRefreshMilliseconds = 250;

    /// <summary>Probes captured in one frame at most: the rest wait their turn, so a scene full of probes doesn't stall.</summary>
    public const int ProbeCapturesPerFrame = 2;

    /// <summary>Captures the sky's reflection (when it's due) and each probe that wants refreshing. True when the sky's reflection exists.</summary>
    static bool CaptureReflections(IRenderContext context, Scene scene, FrameItems items, RenderView view, IReadOnlyList<ReflectionProbe> probes, SkyOutput skyOutput)
    {
        var now = Environment.TickCount64;
        var skyView = SkyView.From(scene, view.Lighting, view.Time, skyOutput);
        var main = view;
        var captured = CacheFor(context);
        if (captured.SkyTicks == 0 || now - captured.SkyTicks >= SkyRefreshMilliseconds)
        {
            captured.SkyTicks = Math.Max(now, 1);
            context.CaptureProbe(0, main.CameraPosition, 128, 2000, face =>
            {
                context.Clear(Vector4.Zero);
                context.DrawSky(skyView.WithoutLightDiscs(), face);
            });
        }

        var budget = ProbeCapturesPerFrame;
        for (var i = 0; i < probes.Count && budget > 0; i++)
        {
            var (probe, slot) = (probes[i], i + 1);
            var due = captured.Owners[slot] != probe || captured.Signatures[slot] != probe.Signature || probe.Refresh switch
            {
                ProbeRefresh.Once => false,
                ProbeRefresh.Timed => now - captured.Ticks[slot] >= probe.Interval * 1000,
                _ => true,
            };
            if (!due || probe.Entity is not { } entity) continue;
            budget--;
            (captured.Owners[slot], captured.Signatures[slot], captured.Ticks[slot]) = (probe, probe.Signature, now);
            var position = entity.Transform.WorldPosition();
            context.CaptureProbe(slot, position, (int)probe.Resolution, probe.FarClip, face =>
            {
                // This direction, seen from the probe: the sky, then the scene as light (reusing this frame's shadows).
                context.Clear(Vector4.Zero);
                context.DrawSky(skyView, face);
                context.UseProbe(new ProbeUse(Sky: true));
                DrawObjects(context, scene, items, main with { ViewProjection = face, CameraPosition = position, Hdr = true, Reflections = 0, RelativeViewProjection = null }, null, skyCaptured: true);
            });
        }
        return true;
    }

    /// <summary>
    /// The scene's solid objects with their ink settings (every solid object takes part so lines are hidden behind
    /// it), and whether any has an Outline.
    /// </summary>
    static (OutlineObject[] Solids, bool Inked) CollectSolids(Scene scene, FrameItems items, Vector3 cameraPosition, in RenderView view, bool usesDepth)
    {
        var inked = false;
        var objects = items.Solids;
        objects.Clear();
        items.Sheets.Clear();
        var nextId = 1;
        if (!usesDepth || items.MayInk)
        {
            CollectOutlineMeshes(items, view, objects, ref nextId, ref inked);
        }
        // Depth-based effects already see the rendered terrain. Only the ink
        // prepass and contexts that explicitly consume solids need a second walk.
        if (inked || !usesDepth) TerrainRenderer.AddSolids(objects, scene, cameraPosition, ref nextId, view.ViewProjection);
        // Water too, so that fog, occlusion, reflections and depth of field take the surface for what is there instead of the sea floor under it (from below it is the way out, not a wall).
        if (!Underwater.Is(scene, cameraPosition))
            foreach (var water in scene.Active<Water>())
            {
                if (!water.Enabled) continue;
                var (mesh, world) = water.Sheet(cameraPosition);
                var sheet = new OutlineObject(mesh, world, default, 0, 0, 180, 0, false, false, (nextId++ - 1) % 255 + 1);
                if (!usesDepth || inked) objects.Add(sheet);
                items.Sheets.Add(sheet);
            }
        return (usesDepth && !inked ? [] : [.. objects], inked);
    }

    static void CollectOutlineMeshes(FrameItems items, in RenderView view, List<OutlineObject> objects, ref int nextId, ref bool inked)
    {
        var frustum = new Frustum(view.RelativeVP);
        foreach (var item in items.Meshes)
        {
            var (renderer, entity, world) = (item.Renderer, item.Entity, item.World);
            if (item.Shader.Blend != ShaderBlend.Opaque || item.Instances is not null) continue;      // copies aren't solids for ink and occlusion
            var place = view.Rebase(world);
            if (!frustum.Intersects(item.Mesh.Bounds, place)) continue;                  // what is off screen is no occluder and has no ink
            var outline = Outline.For(entity);
            if (outline is null && item.KeepsShape && items.Occlusion?.Hides(item.Mesh.Bounds, place) == true) continue;
            var shaderInk = outline is null ? ShaderInk(renderer) : null; // an Outline component wins over the shader's own settings
            inked |= outline is not null || shaderInk is not null;
            var id = (nextId++ - 1) % 255 + 1;
            var mesh = item.Mesh;
            objects.Add(outline is not null
                ? new OutlineObject(mesh, world, outline.Color, Math.Clamp(outline.Width, 0.5f, 16), Math.Clamp(outline.Strength, 0, 1),
                    Math.Clamp(outline.CreaseAngle, 1, 180), Math.Clamp(outline.DepthSensitivity, 0, 1), outline.InnerLines, outline.ThinWithDistance,
                    // One id for everything under the same Outline: a model's parts are one object to ink.
                    outline.Entity is { } owner && owner != entity ? (owner.Id.GetHashCode() & 0x7fffffff) % 255 + 1 : id)
                : shaderInk is { } ink
                    ? new OutlineObject(mesh, world, ink.Color, ink.Width, 1, ink.Crease, 0.5f, ink.Inner, true, id)
                    : new OutlineObject(mesh, world, default, 0, 0, 180, 0, false, false, id));
        }
    }

    /// <summary>The ink settings of a renderer whose shader draws outlines (<c>options { outline on }</c>), or null when it has none or its width is 0.</summary>
    static (Vector4 Color, float Width, float Crease, bool Inner)? ShaderInk(MeshRenderer renderer)
    {
        var shader = ShaderOf(renderer);
        if (!shader.Outline) return null;
        T Setting<T>(string name, T fallback, Func<Vector4, T> read) => shader.Find(name) is { } p ? read(renderer.Value(p)) : fallback;
        var width = Setting("OutlineWidth", 2f, v => v.X);
        if (width <= 0) return null;
        return (Setting("OutlineColor", new Vector4(0.05f, 0.05f, 0.07f, 1), v => v), Math.Clamp(width, 0.5f, 16),
            Math.Clamp(Setting("OutlineCrease", 40f, v => v.X), 1, 180), Setting("OutlineInner", true, v => v.X > 0.5f));
    }

    /// <summary>The scene's sky (from Window > Environment), with the main light as its sun.</summary>
    public static void DrawSky(IRenderContext context, Scene scene, Matrix4x4 viewProjection, SkyOutput output = SkyOutput.Display)
    {
        Atmosphere.ApplySun(scene);
        context.DrawSky(SkyView.From(scene, Lighting.From(scene), Seconds, output), viewProjection);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, AerialPerspective> AirPaths = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, LandscapeBounce> BounceFields = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, CanopySky> CanopySkies = new();

    // (land that comes with a canopy map of its own is shaded by that)
    static bool ShadedByCrowns(Scene scene) => scene.Environment.CanopyShade > 0 && !scene.Active<Terrain>().Any(t => t.Landscape is { CanopyWidth: > 0, CanopyMap.Length: > 0 });

    /// <summary>Works out how much of the sky a scene's trees hide before it is first drawn (see <see cref="ScenePreparation"/>).</summary>
    internal static void PrepareShade(Scene scene)
    {
        if (ShadedByCrowns(scene)) CanopySkies.GetValue(scene, _ => new CanopySky()).Update(scene, wait: true);
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, TerrainShadows> GroundShadows = new();

    /// <summary>
    /// The main directional light's shadow, if it casts one: cascades (Project Settings > Graphics) fitted to
    /// what the camera sees, up to the light's shadow distance; opaque renderers with Cast Shadows on block light.
    /// </summary>
    /// <param name="relativeViewProjection">The view-projection for positions relative to <paramref name="origin"/>: the cascades are fitted, and the casters drawn, in that space.</param>
    /// <param name="moonlight">The way the moon's light travels, when it is the brightest there is: the shadows are then its.</param>
    static ShadowView? RenderShadows(IRenderContext context, Scene scene, FrameItems items, Matrix4x4 relativeViewProjection, Vector3 cameraPosition, Vector3 origin, Vector3? moonlight = null)
    {
        var light = Lighting.ShadowCaster(scene);
        var hasSun = light is not null || UniverseSky.DirectionToSun(scene) is not null && !scene.Active<ILightSource>().Any(l => l.Enabled && l.Kind == LightType.Directional);
        if (moonlight is not null && !hasSun) return null;                    // the scene's light is asked to cast no shadows, so the moon that stands in for it casts none
        var towardsLight = moonlight is { } moon ? -moon : light is not null ? -light.Entity!.Transform.Forward() : UniverseSky.DirectionToSun(scene);
        // Shadows go as far as there is anything to cast them, coarser in steps: the light's own distance only says how far they are at their finest.
        var reach = GraphicsSettings.Current.CascadeCount > 1 ? ShadowReach(scene, items, cameraPosition, light?.ShadowDistance ?? 120f) : Math.Clamp(light?.ShadowDistance ?? 120f, 1f, FarthestShadow);
        ShadowView? shadow = moonlight is { } fromMoon
            ? ShadowFor(fromMoon, relativeViewProjection, GraphicsSettings.Current, reach)
            : light is not null
            ? ShadowFor(light, relativeViewProjection, GraphicsSettings.Current, reach)
            : UniverseSky.DirectionToSun(scene) is { } towardsSun
                ? ShadowFor(-towardsSun, relativeViewProjection, GraphicsSettings.Current, reach)
                : null;
        if (shadow is null) return null;
        // The ground's shadow beyond the cascades' reach: swept from its heights, so it has none.
        if (towardsLight is { } sunward)
            shadow = shadow.Value with { Terrain = GroundShadows.GetValue(scene, _ => new TerrainShadows()).Update([.. scene.Active<Terrain>()], sunward, Math.Min(2048, shadow.Value.Resolution)) };

        var casters = new List<ShadowCaster>();
        var cutoff = MathF.Min(reach * 2, reach + 500) + 100 + Behind(relativeViewProjection);
        foreach (var item in items.Meshes)
        {
            if (!item.CastsShadow) continue;
            if (item.Shader.Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply) continue; // see-through things don't block light
            if (item.Instances is { } instances)
            {
                // The copies within the shadow's reach of the camera (already relative to the origin, as the casters below are made to be).
                foreach (var draw in instances.Near(cameraPosition, reach, origin))
                    casters.Add(new ShadowCaster(draw.Mesh, Matrix4x4.Identity, draw.Worlds, draw.Count));
                continue;
            }
            var (mesh, world) = (item.Mesh, item.World);
            // Things too far from the camera to cast a shadow into any cascade are not handed over (a big scene has thousands, almost all nowhere near).
            if (!InShadowReach(mesh.Bounds, world, cameraPosition, cutoff)) continue;
            casters.Add(new ShadowCaster(mesh.ShadowMesh, world));
        }
        // Trees: the whole mesh where the map is fine enough to show leaves, their card turned to the sun beyond (see SunShadow).
        var nearFaces = 0;
        for (var i = 0; i < shadow.Value.Cascades.Length; i++)
            if (shadow.Value.Cascades[i].TexelWorldSize <= ShadowView.CoarseTexel || i == 0 && shadow.Value.Cascades[i].End <= 60) nearFaces |= 1 << i;
            else break;
        var nearCount = BitOperations.PopCount((uint)nearFaces);
        var fineFaces = 0;
        for (var i = 0; i < nearCount; i++) if (i == 0 || shadow.Value.Cascades[i].TexelWorldSize <= .03f) fineFaces |= 1 << i;
        // (Out to the corners of the last fine one, and what stands towards the sun from there: a low sun throws long shadows.)
        var towards = towardsLight ?? Vector3.UnitY;
        var nearReach = nearCount == 0 ? 0 : shadow.Value.Cascades[nearCount - 1].End * 1.3f + Math.Clamp(28 * MathF.Sqrt(1 - towards.Y * towards.Y) / MathF.Max(towards.Y, .05f), 10, 160);
        // The far cascades hold nearly everything there is and change slowly: one still wide enough for what is seen now is kept for a few frames.
        var held = KeepFarShadows(context, scene, items, ref shadow, nearFaces, -towards, origin);
        // The field's level and reach for the sun, and which cascades it is for (none: 0).
        (float Scale, float Reach, int Faces) Asks(InstanceLayer layer, float layerReach, float usual) => layer.Sun switch
        {
            SunShadow.NearCascades => (0, Math.Min(layerReach, nearReach), nearFaces),
            SunShadow.FarCascades => (1e4f, layerReach, ((1 << shadow.Value.Cascades.Length) - 1) & ~nearFaces & ~held),
            _ => (usual, layerReach, ((1 << shadow.Value.Cascades.Length) - 1) & ~held),
        };
        // Woods whose shadows all fall out of sight are left out a whole cell at a time, before any of their trees is looked at.
        var sight = new ShadowSight([.. shadow.Value.Cascades.Take(4).Select(c => (c.LightViewProjection, c.Slice))], shadow.Value.Resolution);
        var ahead = new List<(InstanceField Field, float Reach)>();
        var gathered = new HashSet<InstanceField>(ReferenceEqualityComparer.Instance);
        foreach (var source in items.Layers)
        {
            if (source is AnimatedCrowd) continue;
            foreach (var layer in items.LayersOf(source))
            {
                if (!layer.CastShadows || !layer.Field.GathersAhead || ShaderOf(layer.Settings).Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply || !gathered.Add(layer.Field)) continue;
                var asks = Asks(layer, MathF.Max(layer.ShadowDistance > 0 ? Math.Min(reach, layer.ShadowDistance) : reach, 1f), ShadowLodScale);
                if (asks.Faces == 0) continue;
                (layer.Field.LodScale, layer.Field.Sight) = (asks.Scale, (sight, asks.Faces));
                ahead.Add((layer.Field, asks.Reach));
            }
        }
        using (Profiler.Scope("Shadows: gather")) Spread(ahead, f => f.Field.GatherNear(cameraPosition, f.Reach, origin));
        foreach (var source in items.Layers)
            foreach (var layer in items.LayersOf(source))
            {
                if (!layer.CastShadows || ShaderOf(layer.Settings).Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply) continue;
                var mask = MaskOf(layer.Settings);
                // A layer of many small things (grass) casts only from near the camera: its own shadow distance, never beyond the light's.
                var layerReach = layer.ShadowDistance > 0 ? Math.Min(reach, layer.ShadowDistance) : reach;
                // (Shadows go coarser sooner than the copies seen: a shadow shows their outline, softened, not their detail.)
                var asks = Asks(layer, MathF.Max(layerReach, 1f), source is AnimatedCrowd { ReducedShadows:false } ? 1 : ShadowLodScale);
                if (asks.Faces == 0) continue;
                (layer.Field.LodScale, layer.Field.Sight) = (asks.Scale, (sight, asks.Faces));
                var card = layer.Sun == SunShadow.FarCascades ? CardOf(layer.Settings) : null;
                // Where a texel is wider than a leaf, the tree's next level: some of the same leaves, each larger, so the same outline and cover from far fewer triangles.
                var (finest, coarser) = layer.Sun == SunShadow.NearCascades && layer.Field.LevelMeshes is { Count: > 1 } levels
                    ? (asks.Faces & fineFaces, levels[layer.Settings.Shader == "Bark" && levels.Count > 3 ? 2 : 1]) : (asks.Faces, null);
                foreach (var draw in layer.Field.Near(cameraPosition, asks.Reach, origin))
                {
                    if (finest != 0) casters.Add(new ShadowCaster(draw.Mesh.ShadowMesh, Matrix4x4.Identity, draw.Worlds, draw.Count, mask, finest, card));
                    if (coarser is not null && finest != asks.Faces) casters.Add(new ShadowCaster(coarser.ShadowMesh, Matrix4x4.Identity, draw.Worlds, draw.Count, mask, asks.Faces & ~finest, card));
                }
                (layer.Field.LodScale, layer.Field.Sight) = (1, null);
            }
        TerrainRenderer.AddCasters(casters, scene, cameraPosition);
        for (var i = 0; i < casters.Count; i++)
            if (casters[i].Instances is null) casters[i] = casters[i] with { World = Rebase(casters[i].World, origin) };
        if (Weather.Of(scene) is { Wetness: > 0 } || scene.Environment.Storms is { HasWetGround: true }) shadow = shadow.Value with { RainCover = RainCoverFor(cameraPosition - origin) };
        using (Profiler.Scope("Shadows: keep")) context.RenderShadowMap(shadow.Value, [.. casters]);
        return shadow;
    }

    /// <summary>The far cascades' pictures last drawn for a scene.</summary>
    sealed class FarShadows
    {
        public readonly long[] Stamps = new long[4];
        public readonly int[] Ages = new int[4];
        public readonly ShadowCascade[] Drawn = new ShadowCascade[4];
        public Vector3 Origin, Light;
        public int Resolution, Things;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, FarShadows> FarShadowsOf = new();
    static long _shadowStamp;

    /// <summary>How much wider than the view the far cascades are drawn, so that one does for a few frames.</summary>
    const float FarShadowRoom = .08f;

    // Which cascades (one bit each) need not be drawn this frame, their boxes put back to those they were drawn with.
    static int KeepFarShadows(IRenderContext context, Scene scene, FrameItems items, ref ShadowView? shadow, int nearFaces, Vector3 light, Vector3 origin)
    {
        var view = shadow!.Value;
        var count = Math.Min(4, view.Cascades.Length);
        var kept = FarShadowsOf.GetOrCreateValue(scene);
        var hash = new HashCode();
        hash.Add(items.Meshes.Count); hash.Add(items.Layers.Count);
        foreach (var item in items.Meshes) hash.Add(item.CastsShadow);
        foreach (var source in items.Layers)
            foreach (var layer in items.LayersOf(source)) if (layer.CastShadows) hash.Add(layer.Field.GrowsAhead ? 1 : layer.Field.Count);
        var things = hash.ToHashCode();
        var same = kept.Origin == origin && kept.Resolution == view.Resolution && kept.Things == things && Vector3.Dot(kept.Light, light) > .99999f;
        (kept.Origin, kept.Resolution, kept.Things) = (origin, view.Resolution, things);
        if (!same) kept.Light = light;
        var cascades = view.Cascades.ToArray();
        var stamps = new long[count];
        var held = 0;
        for (var i = 0; i < count; i++)
        {
            var coarse = i > 0 && (nearFaces & (1 << i)) == 0;
            var most = cascades[i].TexelWorldSize > .2f ? 3 : 1;         // (frames it may be used again)
            if (coarse && same && kept.Stamps[i] != 0 && kept.Ages[i] < most && kept.Drawn[i].Covers(cascades[i]) && context.HoldsSunShadow(i, kept.Stamps[i]))
            {
                kept.Ages[i]++;
                held |= 1 << i;
                cascades[i] = kept.Drawn[i] with { End = cascades[i].End };
                stamps[i] = kept.Stamps[i];
                continue;
            }
            stamps[i] = Interlocked.Increment(ref _shadowStamp);
            // (The first time they are set going out of step, so that they are not all drawn in the same frame.)
            (kept.Stamps[i], kept.Drawn[i], kept.Ages[i]) = (coarse ? stamps[i] : 0, cascades[i], same ? 0 : i % (most + 1));
        }
        shadow = view with { Cascades = cascades, Stamps = stamps };
        return held;
    }

    /// <summary>Whether a mesh (its bounds placed by <paramref name="world"/>) is near enough to the camera to matter to a shadow: not further than <paramref name="cutoff"/> from it, allowing for its own size.</summary>
    static bool InShadowReach(BoundingBox bounds, Matrix4x4 world, Vector3 camera, float cutoff)
    {
        var centre = Vector3.Transform(bounds.Center, world);
        var scale = MathF.Sqrt(MathF.Max(new Vector3(world.M11, world.M12, world.M13).LengthSquared(),
            MathF.Max(new Vector3(world.M21, world.M22, world.M23).LengthSquared(), new Vector3(world.M31, world.M32, world.M33).LengthSquared())));
        return Vector3.Distance(centre, camera) - (bounds.Size * 0.5f).Length() * scale <= cutoff;
    }

    /// <summary>
    /// All-around shadow maps for the point, spot, area and mesh lights that cast shadows: drawn from each light's
    /// centre, with everything that blocks light except the light's own object.
    /// </summary>
    /// <summary>A square seen from above, round a point: 100 m across and 200 m up and down.</summary>
    public static Matrix4x4 RainCoverFor(Vector3 around) =>
        Matrix4x4.CreateLookAt(around + new Vector3(0, 100, 0), around, -Vector3.UnitZ) * Matrix4x4.CreateOrthographic(100, 100, 0, 200);

    /// <summary>The farthest from the camera the sun's shadow maps go, in metres. Past it a tree's shadow is a pixel or two, and the ground's own shadow and the shade under woods carry on.</summary>
    public const float FarthestShadow = 2000;

    /// <summary>
    /// How far from the camera shadows are drawn: to the far side of everything in the scene, whatever the light's own distance, so none ever fades to nothing. It goes up in steps, so
    /// that the cascades hold still while the camera and things in the scene move.
    /// </summary>
    static float ShadowReach(Scene scene, FrameItems items, Vector3 camera, float asked)
    {
        var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        void Take(Vector3 min, Vector3 max) => (low, high) = (Vector3.Min(low, min), Vector3.Max(high, max));
        foreach (var item in items.Meshes)
        {
            if (item.Instances is not null) return FarthestShadow;      // copies may be anywhere
            var bounds = item.Mesh.Bounds;
            var (middle, half) = (Vector3.Transform(bounds.Center, item.World), bounds.Size * 0.5f);
            var w = item.World;
            var r = half.X * new Vector3(w.M11, w.M12, w.M13).Length() + half.Y * new Vector3(w.M21, w.M22, w.M23).Length() + half.Z * new Vector3(w.M31, w.M32, w.M33).Length();
            Take(middle - new Vector3(r), middle + new Vector3(r));
        }
        foreach (var source in items.Layers)
            if (source is not Terrain && items.LayersOf(source).Any(l => l.CastShadows && l.ShadowDistance <= 0 && !l.Field.IsEmpty)) return FarthestShadow;
        foreach (var terrain in scene.Active<Terrain>())
        {
            if (!terrain.Enabled || terrain.Entity is not { } entity) continue;
            var at = entity.Transform.WorldPosition();
            var half = new Vector3(terrain.Size.X, 0, terrain.Size.Z) * 0.5f;
            Take(at - half, at + half + new Vector3(0, terrain.Size.Y, 0));
        }
        if (low.X > high.X) return Math.Clamp(asked, 1f, FarthestShadow);
        var needed = (high - low).Length() + Vector3.Distance(camera, Vector3.Clamp(camera, low, high));
        var stepped = MathF.Pow(1.5f, MathF.Ceiling(MathF.Log(MathF.Max(needed, 1)) / MathF.Log(1.5f)));
        return Math.Clamp(MathF.Max(asked, stepped), 1f, FarthestShadow);
    }

    /// <summary>
    /// How many metres from the camera each cascade ends. The first ends at its share of <paramref name="distance"/>, the light's shadow distance (as it would at 420 m, for one that is longer);
    /// the last at <paramref name="reach"/>, how far there is anything to shade; and those between are drawn in or out to suit. So detail stays near by, and the far cascades take up the distance.
    /// </summary>
    public static float[] CascadeReaches(float[] shares, float distance, float reach = 0)
    {
        reach = MathF.Max(reach, distance);
        // (in a landscape a very short distance would spend the finest cascade on the camera's feet)
        var even = MathF.Min(reach > 400 && reach > distance ? MathF.Max(distance, 120) : distance, 420);
        var power = reach > even && shares.Length > 1 && shares[0] is > .001f and < .9f ? 1 + MathF.Log(even / reach) / MathF.Log(shares[0]) : 1;
        return [.. shares.Select(s => MathF.Pow(s, power) * reach)];
    }

    /// <summary>The cascades and look of a directional light's shadow seen through a camera.</summary>
    /// <param name="reach">How far there is anything to shade (see <see cref="CascadeReaches"/>). 0: the light's shadow distance.</param>
    public static ShadowView ShadowFor(ILightSource light, Matrix4x4 viewProjection, GraphicsSettings settings, float reach = 0)
    {
        var resolution = (int)light.ShadowResolution;
        var distance = Math.Clamp(light.ShadowDistance, 1f, FarthestShadow);
        reach = MathF.Max(reach, distance);
        var behind = Behind(viewProjection);
        var ends = CascadeReaches(settings.CascadeEnds(), distance, reach).Select(e => e + behind).ToArray();
        var cascades = ShadowView.FitCascades(light.Entity!.Transform.Forward(), viewProjection, ends, resolution, MathF.Max(0, light.ShadowBias),
            reach: Math.Clamp(reach * 0.5f, 50f, 500f), room: FarShadowRoom);
        var taps = settings.SoftShadowFilter switch { ShadowFilter.Low => 2, ShadowFilter.High => 6, _ => 4 };
        return new ShadowView(cascades, resolution, Math.Clamp(light.ShadowStrength, 0, 1), light.Shadows == ShadowMode.Soft,
            Blend: Math.Clamp(settings.CascadeBlend, 0, 0.5f), FadeStart: behind + reach * (1 - Math.Clamp(settings.ShadowFadeOut, 0, 1)), Taps: taps);
    }

    /// <summary>A picture without perspective is taken from far back (<see cref="FlatLens"/>): how far, so that shadows start where the scene does. 0 for any other.</summary>
    static float Behind(Matrix4x4 viewProjection)
    {
        // Depth in the picture is a·w + b, where w is how far in front of the eye a point is: nothing at the near plane.
        var forward = new Vector3(viewProjection.M14, viewProjection.M24, viewProjection.M34);
        var a = Vector3.Dot(new(viewProjection.M13, viewProjection.M23, viewProjection.M33), forward);
        var narrow = new Vector3(viewProjection.M12, viewProjection.M22, viewProjection.M32).Length() > 200;
        return narrow && a > .5f ? MathF.Max(0, (a * viewProjection.M44 - viewProjection.M43) / a) : 0;
    }

    /// <summary>A Universe star's default soft cascaded shadow, without requiring a hand-placed scene light.</summary>
    public static ShadowView ShadowFor(Vector3 lightDirection, Matrix4x4 viewProjection, GraphicsSettings settings, float reach = 0)
    {
        const int resolution = (int)ShadowResolution.High;
        const float distance = 120, bias = .05f;
        reach = MathF.Max(reach, distance);
        var behind = Behind(viewProjection);
        var ends = CascadeReaches(settings.CascadeEnds(), distance, reach).Select(e => e + behind).ToArray();
        var cascades = ShadowView.FitCascades(lightDirection, viewProjection, ends, resolution, bias, reach: Math.Clamp(reach * 0.5f, 60f, 500f), room: FarShadowRoom);
        var taps = settings.SoftShadowFilter switch { ShadowFilter.Low => 2, ShadowFilter.High => 6, _ => 4 };
        return new ShadowView(cascades, resolution, .85f, Soft: true,
            Blend: Math.Clamp(settings.CascadeBlend, 0, .5f), FadeStart: behind + reach * (1 - Math.Clamp(settings.ShadowFadeOut, 0, 1)), Taps: taps);
    }

    static void RenderLocalShadows(IRenderContext context, Scene scene, FrameItems items, Lighting lighting, Vector3 cameraPosition, Vector3 origin)
    {
        var shadowed = lighting.Locals.Where(l => l.ShadowIndex >= 0).OrderBy(l => l.ShadowIndex).ToList();
        var blockers = new List<(Guid Entity, ShadowCaster Caster)>();
        var fields = new List<(Guid Entity, MeshRenderer Renderer, MeshInstances Instances)>();
        if (shadowed.Count > 0)
            foreach (var item in items.Meshes)
            {
                if (!item.CastsShadow) continue;
                if (item.Shader.Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply) continue;
                if (item.Instances is { } instances) { fields.Add((item.Entity.Id, item.Renderer, instances)); continue; }
                blockers.Add((item.Entity.Id, new ShadowCaster(item.Mesh.ShadowMesh, item.World)));
            }
        var paintedLayers = shadowed.Count == 0 ? [] : items.Layers;
        context.RenderLocalShadows(
            [.. shadowed.Select(l => l.Position - origin)], // drawn relative to the render origin, like everything else
            [.. shadowed.Select(l => l.Range)],
            // Farther lights get smaller maps (Project Settings > Graphics > Local Shadow LOD Distance).
            [.. shadowed.Select(l => GraphicsSettings.Current.LocalShadowResolution(l.ShadowResolution, MathF.Max(0, Vector3.Distance(l.Position, cameraPosition) - l.Range * 0.5f)))],
            [.. shadowed.Select(l =>
            {
                var casters = blockers.Where(b => b.Entity != l.Entity).Select(b => b.Caster).ToList();
                TerrainRenderer.AddCasters(casters, scene, cameraPosition, l.Position, l.Range);
                var placed = casters.Select(c => c with { World = Rebase(c.World, origin) }).ToList();
                // Copies within the light's reach (each light its own array: they're all kept until the maps are drawn).
                foreach (var (owner, renderer, instances) in fields.Where(f => f.Entity != l.Entity))
                    foreach (var near in instances.NearCopy(l.Position, l.Range, origin, cameraPosition))
                        placed.Add(new ShadowCaster(near.Mesh, Matrix4x4.Identity, near.Worlds, near.Count));
                foreach (var source in paintedLayers)
                    foreach (var layer in source.InstanceLayers())
                    {
                        if (!layer.CastShadows || MaskOf(layer.Settings) is not null) continue;      // (cut-out leaves cast no shadow from point lights yet)
                        foreach (var near in layer.Field.NearCopy(l.Position, l.Range, origin, cameraPosition))
                            placed.Add(new ShadowCaster(near.Mesh.ShadowMesh, Matrix4x4.Identity, near.Worlds, near.Count));
                    }
                return placed.ToArray();
            })]);
    }

    /// <summary>A world matrix with its position relative to <paramref name="origin"/>.</summary>
    static Matrix4x4 Rebase(Matrix4x4 world, Vector3 origin)
    {
        world.M41 -= origin.X;
        world.M42 -= origin.Y;
        world.M43 -= origin.Z;
        return world;
    }

    /// <summary>One enabled mesh renderer as a frame's passes need it, worked out once: its shader, mesh and world matrix, and its copies when a MeshInstances draws them instead.</summary>
    readonly record struct MeshItem(MeshRenderer Renderer, Entity Entity, Shader Shader, Mesh Mesh, Matrix4x4 World, MeshInstances? Instances)
    {
        /// <summary>It blocks light: not made of light itself, and not mostly dissolved (a shadow is the whole mesh's).</summary>
        public bool CastsShadow => Renderer.CastShadows && Shader.Reference switch
        {
            "Hologram" or "Force Field" => false,
            "Dissolve" => (Renderer.Get("Amount") ?? Shader.Find("Amount")!.Default).X < .6f,
            _ => true,
        };

        /// <summary>No code of its shaders moves its points, so it is all within its mesh's box.</summary>
        public bool KeepsShape
        {
            get
            {
                if (Shader.Vertex.Length > 0) return false;
                for (var i = 0; i < Renderer.Layers.Count; i++) if (Renderer.Layers[i].Enabled && ShaderOf(Renderer.Layers[i]).Vertex.Length > 0) return false;
                return true;
            }
        }
    }

    /// <summary>
    /// What the passes of one frame (local shadows, sun shadows, solids, reflection probes, objects) all walk: the enabled mesh renderers and the enabled instance layers,
    /// found once instead of by each pass scanning the scene again. The lists are kept between frames, so a steady frame allocates nothing here.
    /// </summary>
    sealed class FrameItems
    {
        [ThreadStatic] static FrameItems? _spare;

        public readonly List<MeshItem> Meshes = [];
        public readonly List<IInstanceLayers> Layers = [];
        public readonly List<OutlineObject> Solids = [], Sheets = [];
        public readonly List<GrassBender> Benders = [];
        public bool Reflective, MayInk, LooksBehind;
        readonly Dictionary<IInstanceLayers, IReadOnlyList<InstanceLayer>> _layers = new(ReferenceEqualityComparer.Instance);

        /// <summary>What a source asks to have drawn: asked once a frame of the things that answer every part of it alike (a wood has hundreds of layers, and is asked five times).</summary>
        public IReadOnlyList<InstanceLayer> LayersOf(IInstanceLayers source)
        {
            if (source is not (PaintedInstances or GroundCover or Grass or FlowingWater)) return source.InstanceLayers();
            if (!_layers.TryGetValue(source, out var layers)) _layers[source] = layers = source.InstanceLayers();
            return layers;
        }

        /// <summary>The benders nearest the camera, positions relative to the render origin, as the shaders take them (none: null).</summary>
        public BenderView[]? BendersNear(Vector3 camera, Vector3 origin)
        {
            if (Benders.Count == 0) return null;
            return [.. Benders
                .Select(b => (Bender: b, Position: b.Entity!.Transform.WorldPosition() + b.Offset))
                .OrderBy(b => Vector3.DistanceSquared(b.Position, camera))
                .Take(GrassBender.Most)
                .Select(b => new BenderView(b.Position - origin, MathF.Max(b.Bender.Radius, 0.05f), Math.Clamp(b.Bender.Strength, 0, 2)))];
        }

        /// <summary>The kept one (so its lists are reused), or a new one when a frame is already being drawn further up this thread.</summary>
        public static FrameItems Take()
        {
            var items = _spare ?? new FrameItems();
            _spare = null;
            return items;
        }

        public void Release()
        {
            FinishOcclusion();
            Occlusion = null;
            Meshes.Clear(); Layers.Clear(); Solids.Clear(); Sheets.Clear(); Benders.Clear(); _layers.Clear();
            _spare = this;
        }

        // ------------------------------------------------ what hides what

        const int MostOccluders = 64, MostTriangles = 8_000;
        const int WorthIt = 60, Rest = 20;      // when fewer than so many things were hidden, the next look is so many frames on
        int _resting;
        OcclusionBuffer? _buffer;
        Task? _working;
        readonly List<(float Size, OcclusionBuffer.Shape Shape, Matrix4x4 World)> _occluders = [];

        /// <summary>What hides things from this frame's camera, or null when nothing much does (or before <see cref="FinishOcclusion"/>).</summary>
        public OcclusionBuffer? Occlusion { get; private set; }

        /// <summary>Chooses the solid things that cover most of the picture, and starts drawing them into the small picture that others are held against.</summary>
        public void StartOcclusion(Scene scene, Matrix4x4 relativeViewProjection, Vector3 camera, Vector3 origin)
        {
            FinishOcclusion();
            Occlusion = null;
            if (!GraphicsSettings.Current.OcclusionCulling || _previewing || _mirroring || Meshes.Count + Layers.Count < 20) return;
            if (_buffer is { Ready: true, Hidden: < WorthIt } && ++_resting < Rest) return;      // (nothing looks different either way)
            _resting = 0;
            var frustum = new Frustum(relativeViewProjection);
            var eye = camera - origin;
            _occluders.Clear();
            foreach (var item in Meshes)
            {
                if (item.Instances is not null || item.Shader.Blend != ShaderBlend.Opaque || item.Shader.Dissolves || !item.KeepsShape) continue;
                var box = item.Mesh.Bounds;
                var world = Rebased(item.World, origin);
                var reach = Vector3.TransformNormal(box.Size * .5f, world).Length();
                var size = reach / MathF.Max(Vector3.Distance(Vector3.Transform(box.Center, world), eye) - reach * .5f, .1f);
                if (size < .06f || !frustum.Intersects(box, world)) continue;
                if (OcclusionBuffer.Shape.Of(item.Mesh) is { } shape) _occluders.Add((size, shape, world));
            }
            var lands = new List<(OcclusionBuffer.LowGround Ground, Matrix4x4 World)>();
            foreach (var (entity, terrain) in TerrainRenderer.In(scene))
                if (lands.Count < 4 && OcclusionBuffer.LowGround.Of(terrain) is { } ground) lands.Add((ground, Rebased(entity.Transform.WorldMatrix(), origin)));
            if (_occluders.Count + lands.Count == 0) return;
            _occluders.Sort(static (a, b) => b.Size.CompareTo(a.Size));
            var buffer = _buffer ??= new OcclusionBuffer();
            _working = Task.Run(() =>
            {
                var from = System.Diagnostics.Stopwatch.GetTimestamp();
                buffer.Begin(relativeViewProjection);
                var (count, triangles) = (0, 0);
                foreach (var (_, shape, world) in _occluders)
                {
                    if (count == MostOccluders || triangles > MostTriangles) break;
                    buffer.Add(shape, world, eye);
                    count++;
                    triangles += shape.TriangleCount;
                }
                foreach (var (ground, world) in lands) buffer.Add(ground, world, eye);
                buffer.Finish();
                buffer.Milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            });
        }

        public void FinishOcclusion()
        {
            if (_working is not { } working) return;
            _working = null;
            working.GetAwaiter().GetResult();
            Occlusion = _buffer is { Ready: true } ? _buffer : null;
        }

        static Matrix4x4 Rebased(Matrix4x4 world, Vector3 origin)
        {
            world.M41 -= origin.X;
            world.M42 -= origin.Y;
            world.M43 -= origin.Z;
            return world;
        }

        public void Gather(Scene scene, Vector3 camera)
        {
            Meshes.Clear(); Layers.Clear(); Benders.Clear(); _layers.Clear();
            Reflective = MayInk = LooksBehind = false;
            // One walk of the scene for all of it.
            foreach (var component in scene.Active<Component>())
            {
                if (component is Outline { Enabled: true }) MayInk = true;
                if (component is GrassBender bender) { if (bender.Enabled) Benders.Add(bender); continue; }
                if (component is Terrain { Enabled:true, Landscape:not null }) Reflective = true;
                if (component is IInstanceLayers source && source.Enabled) Layers.Add(source);
                if (component is not MeshRenderer renderer) continue;
                if (!renderer.Enabled || renderer.Entity is not { } entity) continue;
                var shader = ShaderOf(renderer);
                Reflective |= shader.UsesReflections;
                MayInk |= shader.Outline;
                LooksBehind |= shader.LooksBehind;
                if (entity.Get<MeshInstances>() is { Enabled: true } instances)
                    Meshes.Add(new MeshItem(renderer, entity, shader, null!, default, instances));      // the copies carry their own meshes and matrices
                else
                {
                    if (renderer.MeshFor(camera) is not { } mesh) continue;   // beyond its cull distance
                    Meshes.Add(new MeshItem(renderer, entity, shader, mesh, renderer.DrawMatrix(), null));
                }
            }
        }
    }

    /// <summary>The picture that cuts a layer's shape out (cards of leaves), if its shader has a <c>Cutout</c> texture and one is set: the sun's shadow of it is cut the same way.</summary>
    static string? MaskOf(IShaderSettings settings) =>
        ShaderOf(settings).Find("Cutout") is { Kind: ShaderPropertyKind.Texture } && settings.Textures.TryGetValue("Cutout", out var path) && !string.IsNullOrEmpty(path) ? path : null;

    static SunCard? CardOf(IShaderSettings settings) =>
        settings.Textures.TryGetValue("Views", out var views) && settings.Textures.TryGetValue("Shape", out var shape) && settings.Properties.TryGetValue("Middle", out var m) && m.Length >= 4 && settings.Properties.TryGetValue("Grid", out var grid)
            ? new SunCard(views, shape, grid[0], new Vector4(m[0], m[1], m[2], m[3])) : null;

    /// <summary>A base shader or layer's shader, or the magenta error shader when it can't be found or read.</summary>
    public static Shader ShaderOf(IShaderSettings settings) => Shaders.Find(settings.Shader) is { Error: null } shader ? shader : Shaders.Error;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Light, ShaderLayer> Glows = new();

    /// <summary>How a mesh light's mesh is drawn: black, giving off the light's colour at its intensity (its colour is linear light; the shader takes sRGB).</summary>
    static ShaderLayer GlowOf(Light light)
    {
        var glow = Glows.GetValue(light, static _ => new ShaderLayer { Shader = "PBR" });
        static float Srgb(float c) => MathF.Pow(MathF.Max(c, 0), 1 / 2.2f);
        glow.Properties["Color"] = [0, 0, 0, 1];
        glow.Properties["Smoothness"] = [0.4f];
        glow.Properties["Emission"] = [Srgb(light.Color.X), Srgb(light.Color.Y), Srgb(light.Color.Z), 1];
        glow.Properties["EmissionIntensity"] = [MathF.Max(light.Intensity, 0)];
        return glow;
    }

    /// <summary>The base shader, then each enabled layer over it (same geometry, so layers pass the depth test exactly where the base is).</summary>
    static void Draw(IRenderContext context, MeshRenderer renderer, Shader shader, Matrix4x4 world, in RenderView view, Mesh? level = null)
    {
        var mesh = level ?? renderer.Mesh();
        if (view.Hdr) context.DrawMotion(renderer, mesh, world, view);
        if (renderer.Entity?.Get<Light>() is { Enabled: true, Kind: LightType.Mesh, GlowingMesh: true } glowing && Shaders.Find("PBR") is { } pbr)
        {
            DrawPass(context, mesh, GlowOf(glowing), pbr, world, view, false);
            return;
        }
        var own = renderer.ReceiveDecals ? view : view with { NoDecals = true };
        DrawPass(context, mesh, renderer, shader, world, own, renderer.ReceiveShadows);
        foreach (var layer in renderer.Layers)
            if (layer.Enabled) DrawPass(context, mesh, layer, ShaderOf(layer), world, own, renderer.ReceiveShadows);
    }

    [ThreadStatic] static string?[]? _textureBuffer;

    static void DrawPass(IRenderContext context, Mesh mesh, IShaderSettings settings, Shader shader, Matrix4x4 world, in RenderView view, bool receiveShadows, ReadOnlySpan<Matrix4x4> copies = default)
    {
        var properties = shader.Properties;
        Span<Vector4> values = stackalloc Vector4[properties.Count];
        // The texture names go in a buffer that is reused (a context reads them as the draw is made and keeps nothing), not a new array for every object drawn.
        var buffer = _textureBuffer is { } held && held.Length >= properties.Count ? held : _textureBuffer = new string?[Math.Max(properties.Count, 32)];
        Array.Clear(buffer, 0, properties.Count);
        var textures = buffer.AsSpan(0, properties.Count);
        for (var i = 0; i < properties.Count; i++)
        {
            values[i] = settings.Value(properties[i]);
            if (properties[i].Kind == ShaderPropertyKind.Texture) textures[i] = settings.Textures.GetValueOrDefault(properties[i].Name);
        }
        if (!copies.IsEmpty) context.DrawMeshInstanced(mesh, copies, shader, values, view, receiveShadows, textures);
        else context.DrawMesh(mesh, world, shader, values, view, receiveShadows, textures);
    }

    /// <summary>Wireframe hints for things with no mesh (cameras, lights) and an outline around selected entities.</summary>
    public static void DrawGizmos(IRenderContext context, Scene scene, IEnumerable<Entity> selected, Matrix4x4 viewProjection)
    {
        var lines = new List<ColoredVertex>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            if (entity.Get<Camera>() is { } camera) AddCamera(lines, entity, camera);
            if (entity.Get<Zone>() is { Enabled: true } zone) AddZone(lines, entity, zone, selected.Contains(entity));
            if (entity.Components.OfType<ILightSource>().FirstOrDefault() is { } light)
            {
                if (light.Kind == LightType.Directional) AddLight(lines, entity);
                else AddLocalLight(lines, entity, light, selected.Contains(entity));
            }
        }
        foreach (var entity in selected)
        {
            AddOutline(lines, entity);
            AddColliders(lines, entity);
            AddCracks(lines, entity);
            AddJoints(lines, entity);
            AddVolume(lines, entity);
            AddProbe(lines, entity);
            ScenePartInspector.AddLines(entity, (a, b, color) => Line(lines, a, b, color));
            StreamedWorldInspector.AddLines(entity, (a, b, color) => Line(lines, a, b, color));
            AddWaterBody(lines, entity);
            AddSound(lines, entity);
            AddParticleShape(lines, entity);
            AddDecal(lines, entity);
            AddCloth(lines, entity);
            AddCharacter(lines, entity);
            AddNavigation(lines, entity);
            AddSkeleton(lines, entity);
            AddSpline(lines, entity);
            AddGrid(lines, entity);
            AddTyre(lines, entity);
            AddBullet(lines, entity);
        }
        if (lines.Count > 0) context.DrawLines([.. lines], viewProjection);
    }

    static void AddCamera(List<ColoredVertex> lines, Entity entity, Camera camera)
    {
        var world = entity.Transform.WorldMatrix();
        const float depth = 0.7f;
        var halfHeight = depth * MathF.Tan(float.DegreesToRadians(camera.VerticalFieldOfView) / 2);
        var halfWidth = halfHeight * 16f / 9f;
        Vector3[] corners =
        [
            new(-halfWidth, -halfHeight, -depth), new(halfWidth, -halfHeight, -depth),
            new(halfWidth, halfHeight, -depth), new(-halfWidth, halfHeight, -depth),
        ];
        var apex = Vector3.Transform(Vector3.Zero, world);
        var points = corners.Select(c => Vector3.Transform(c, world)).ToArray();
        for (var i = 0; i < 4; i++)
        {
            Line(lines, apex, points[i], CameraGizmoColor);
            Line(lines, points[i], points[(i + 1) % 4], CameraGizmoColor);
        }
    }

    static void AddLight(List<ColoredVertex> lines, Entity entity)
    {
        var origin = entity.Transform.WorldPosition();
        var forward = entity.Transform.Forward();
        Line(lines, origin, origin + forward * 1.5f, LightGizmoColor);

        // A small ring of rays around the direction, so it reads as "light shining this way".
        var side = Vector3.Normalize(Vector3.Cross(forward, MathF.Abs(forward.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY));
        var up = Vector3.Cross(side, forward);
        for (var i = 0; i < 6; i++)
        {
            var angle = MathF.Tau * i / 6;
            var offset = (side * MathF.Cos(angle) + up * MathF.Sin(angle)) * 0.25f;
            Line(lines, origin + offset, origin + offset + forward * 0.6f, LightGizmoColor);
        }
    }

    /// <summary>A point light: a small star (and its range when selected). A spot light: its cone.</summary>
    static void AddLocalLight(List<ColoredVertex> lines, Entity entity, ILightSource light, bool selected)
    {
        var origin = entity.Transform.WorldPosition();
        var color = LightGizmoColor;
        const float s = 0.25f;
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 1, 0)), Vector3.Normalize(new Vector3(1, -1, 0)) })
            Line(lines, origin - axis * s, origin + axis * s, color);

        var faint = color with { W = 0.35f };
        Vector3 Identity(Vector3 p) => p;
        if (light.Kind == LightType.Area)
        {
            // Its rectangle, and short arrows out of the front it shines from.
            var world = entity.Transform.WorldMatrix();
            Vector3 W(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), world);
            var (hx, hy) = (light.AreaSize.X / 2, light.AreaSize.Y / 2);
            Vector3[] corners = [W(-hx, -hy, 0), W(hx, -hy, 0), W(hx, hy, 0), W(-hx, hy, 0)];
            for (var i = 0; i < 4; i++) Line(lines, corners[i], corners[(i + 1) % 4], color);
            foreach (var (x, y) in new[] { (-hx * 0.5f, 0f), (hx * 0.5f, 0f), (0f, 0f) })
                Line(lines, W(x, y, 0), W(x, y, -0.5f), selected ? color : faint);
            return;
        }
        if (light.Kind == LightType.Mesh) return; // its mesh shows where it is
        if (light.Kind == LightType.Laser)
        {
            // Where the beam goes, which in clean air hardly shows, and a small ring where it lands. Selected: the rest of its reach.
            var beam = new Vector4(light.Color.X, light.Color.Y, light.Color.Z, selected ? 0.8f : 0.3f);
            if (Laser.Latest(light) is not { } path) return;
            foreach (var (from, to, _) in path.Segments) Line(lines, from, to, beam);
            if (path.Hit is { } hit)
                Circle(lines, Identity, Vector3.Normalize(path.Right), Vector3.Normalize(path.Up), MathF.Max(light.DotSize, 0.06f), hit.Point + hit.Normal * 0.01f, selected ? color : faint);
            return;
        }
        if (light.Kind == LightType.Point)
        {
            if (!selected) return;
            var r = light.Range;
            Circle(lines, Identity, Vector3.UnitX, Vector3.UnitY, r, origin, faint);
            Circle(lines, Identity, Vector3.UnitY, Vector3.UnitZ, r, origin, faint);
            Circle(lines, Identity, Vector3.UnitZ, Vector3.UnitX, r, origin, faint);
            return;
        }

        // Spot: lines from the light to a ring at the end of its range.
        var forward = entity.Transform.Forward();
        var side = Vector3.Normalize(Vector3.Cross(forward, MathF.Abs(forward.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY));
        var up = Vector3.Cross(side, forward);
        var length = selected ? light.Range : MathF.Min(light.Range, 1.5f);
        var radius = length * MathF.Tan(float.DegreesToRadians(Math.Clamp(light.SpotAngle, 1, 179) / 2));
        var end = origin + forward * length;
        Circle(lines, Identity, side, up, radius, end, selected ? color : faint);
        for (var i = 0; i < 4; i++)
        {
            var angle = MathF.Tau * i / 4;
            Line(lines, origin, end + (side * MathF.Cos(angle) + up * MathF.Sin(angle)) * radius, selected ? color : faint);
        }
    }

    static void AddOutline(List<ColoredVertex> lines, Entity entity)
    {
        var world = entity.Transform.WorldMatrix();
        if (entity.Get<MeshRenderer>() is { } renderer)
        {
            // Copies aren't at the object: its box is the area they're scattered over.
            var bounds = entity.Get<MeshInstances>() is { Enabled: true } field
                ? new BoundingBox(new Vector3(-field.Area.X / 2, 0, -field.Area.Y / 2), new Vector3(field.Area.X / 2, MathF.Max(renderer.Mesh().Bounds.Size.Y, 1), field.Area.Y / 2))
                : renderer.Mesh().Bounds;
            var corners = bounds.Corners().Select(c => Vector3.Transform(c, world)).ToArray();
            // Corner i has bit 0 = x, bit 1 = y, bit 2 = z; edges join corners differing in one bit.
            for (var i = 0; i < 8; i++)
                for (var bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], SelectionColor);
        }
        else
        {
            var p = entity.Transform.WorldPosition();
            const float s = 0.3f;
            Line(lines, p - Vector3.UnitX * s, p + Vector3.UnitX * s, SelectionColor);
            Line(lines, p - Vector3.UnitY * s, p + Vector3.UnitY * s, SelectionColor);
            Line(lines, p - Vector3.UnitZ * s, p + Vector3.UnitZ * s, SelectionColor);
        }
    }

    /// <summary>A zone's edges: always there (it has nothing else to see), faint, stronger when selected, and orange while the game runs and something is inside.</summary>
    static void AddZone(List<ColoredVertex> lines, Entity entity, Zone zone, bool selected)
    {
        var world = entity.Transform.WorldMatrix();
        var color = (zone.Inside.Count > 0 ? new Vector4(1f, .62f, .2f, 1) : new Vector4(.35f, .8f, 1f, 1)) with { W = selected ? 1 : .4f };
        Vector3 P(Vector3 local) => Vector3.Transform(local, world);
        if (zone.Shape == ZoneShape.Ball)
        {
            Circle(lines, P, Vector3.UnitX, Vector3.UnitY, zone.Radius, Vector3.Zero, color);
            Circle(lines, P, Vector3.UnitY, Vector3.UnitZ, zone.Radius, Vector3.Zero, color);
            Circle(lines, P, Vector3.UnitZ, Vector3.UnitX, zone.Radius, Vector3.Zero, color);
            return;
        }
        var corners = new BoundingBox(-zone.Size / 2, zone.Size / 2).Corners().Select(P).ToArray();
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], color);
    }

    /// <summary>Wireframes of an entity's colliders, in their real (scaled) shapes: green, faint for triggers.</summary>
    static void AddColliders(List<ColoredVertex> lines, Entity entity)
    {
        var world = entity.Transform.WorldMatrix();
        Matrix4x4.Decompose(world, out var scale, out var rotation, out var position);
        scale = Vector3.Abs(scale);
        foreach (var collider in entity.Components.OfType<Collider>().Where(c => c.Enabled))
        {
            var color = collider.IsTrigger ? TriggerColor : ColliderColor;
            var center = position + Vector3.Transform(collider.Center * scale, rotation);
            Vector3 P(Vector3 local) => center + Vector3.Transform(local, rotation);
            // Capsules and cylinders are drawn standing along Y, then turned to their axis.
            var turn = collider.Orientation;
            Vector3 Q(Vector3 local) => P(Vector3.Transform(local, turn));
            var (along, across) = collider.Direction switch
            {
                Axis.X => (scale.X, MathF.Max(scale.Y, scale.Z)),
                Axis.Z => (scale.Z, MathF.Max(scale.X, scale.Y)),
                _ => (scale.Y, MathF.Max(scale.X, scale.Z)),
            };
            switch (collider.Shape)
            {
                case ColliderShape.Box:
                {
                    var half = collider.Size * scale / 2;
                    var corners = Enumerable.Range(0, 8).Select(i => P(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z))).ToArray();
                    for (var i = 0; i < 8; i++)
                        for (var bit = 1; bit < 8; bit <<= 1)
                            if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], color);
                    break;
                }
                case ColliderShape.Sphere:
                {
                    var r = collider.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
                    Circle(lines, P, Vector3.UnitX, Vector3.UnitY, r, Vector3.Zero, color);
                    Circle(lines, P, Vector3.UnitY, Vector3.UnitZ, r, Vector3.Zero, color);
                    Circle(lines, P, Vector3.UnitZ, Vector3.UnitX, r, Vector3.Zero, color);
                    break;
                }
                case ColliderShape.Capsule:
                {
                    var r = collider.Radius * across;
                    var half = MathF.Max(0, collider.Height * along / 2 - r);
                    var top = Vector3.UnitY * half;
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, top, color);
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, -top, color);
                    foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                        Line(lines, Q(top + side * r), Q(-top + side * r), color);
                    // Rounded ends: half circles over the top and under the bottom.
                    Arc(lines, Q, Vector3.UnitX, Vector3.UnitY, r, top, 0, MathF.PI, color);
                    Arc(lines, Q, Vector3.UnitZ, Vector3.UnitY, r, top, 0, MathF.PI, color);
                    Arc(lines, Q, Vector3.UnitX, Vector3.UnitY, r, -top, MathF.PI, MathF.Tau, color);
                    Arc(lines, Q, Vector3.UnitZ, Vector3.UnitY, r, -top, MathF.PI, MathF.Tau, color);
                    break;
                }
                case ColliderShape.Mesh:
                case ColliderShape.ConvexHull:
                {
                    foreach (var (a,b) in collider.PreviewSegments())
                        Line(lines,P(a*scale),P(b*scale),color);
                    break;
                }
                case ColliderShape.Cylinder:
                {
                    var r = collider.Radius * across;
                    var top = Vector3.UnitY * (collider.Height * along / 2);
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, top, color);
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, -top, color);
                    foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                        Line(lines, Q(top + side * r), Q(-top + side * r), color);
                    break;
                }
            }
        }
    }

    static readonly Vector4 ProbeColor = new(1f, 0.85f, 0.35f, 0.9f);

    /// <summary>A reflection probe's box (world axes), the fading edge inside it, and a small diamond at its centre.</summary>
    static void AddProbe(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<ReflectionProbe>() is not { Enabled: true } probe) return;
        var center = entity.Transform.WorldPosition();
        void Box(Vector3 half, Vector4 color)
        {
            var corners = Enumerable.Range(0, 8).Select(i => center + new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z)).ToArray();
            for (var i = 0; i < 8; i++)
                for (var bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], color);
        }
        var half = Vector3.Abs(probe.Size) / 2;
        Box(half, ProbeColor);
        if (probe.BlendDistance > 0) Box(Vector3.Max(half - new Vector3(probe.BlendDistance), Vector3.Zero), ProbeColor with { W = 0.3f });
        const float S = 0.2f;
        foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, center - d * S, center + d * S, ProbeColor);
    }

    static readonly Vector4 WaterBodyColor = new(0.3f, 0.8f, 1f, 0.9f);

    /// <summary>A lake's box, its surface and the outline of where the water meets the ground.</summary>
    static void AddWaterBody(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<WaterBody>() is not { Enabled: true } body) return;
        var (min, max) = body.Bounds;
        var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z)).ToArray();
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], WaterBodyColor with { W = 0.45f });
        // The surface: the box's cross-section at the water's level.
        var level = body.Level;
        Vector3[] ring = [new(min.X, level, min.Z), new(max.X, level, min.Z), new(max.X, level, max.Z), new(min.X, level, max.Z)];
        for (var i = 0; i < 4; i++) Line(lines, ring[i], ring[(i + 1) % 4], WaterBodyColor);
        // Where the water meets the ground (a long perimeter is thinned so a huge lake stays cheap to draw).
        var shore = body.Shore;
        var step = Math.Max(1, shore.Count / 4000);
        for (var i = 0; i < shore.Count; i += step) Line(lines, shore[i].A, shore[i].B, new Vector4(1f, 1f, 1f, 0.9f));
    }

    static readonly Vector4 CharacterColor = new(0.35f, 0.9f, 0.85f, 0.95f);

    /// <summary>A character controller's capsule (always upright), and its step height as a ring at its feet.</summary>
    static void AddCharacter(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<CharacterController>() is not { Enabled: true } controller) return;
        var center = controller.WorldCenter;
        float r = MathF.Max(controller.Radius, 0.01f), half = MathF.Max(controller.Height / 2 - r, 0);
        Func<Vector3, Vector3> world = p => p;
        var top = Vector3.UnitY * half;
        Circle(lines, world, Vector3.UnitX, Vector3.UnitZ, r, center + top, CharacterColor);
        Circle(lines, world, Vector3.UnitX, Vector3.UnitZ, r, center - top, CharacterColor);
        foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            Line(lines, center + top + side * r, center - top + side * r, CharacterColor);
        Arc(lines, world, Vector3.UnitX, Vector3.UnitY, r, center + top, 0, MathF.PI, CharacterColor);
        Arc(lines, world, Vector3.UnitZ, Vector3.UnitY, r, center + top, 0, MathF.PI, CharacterColor);
        Arc(lines, world, Vector3.UnitX, Vector3.UnitY, r, center - top, MathF.PI, MathF.Tau, CharacterColor);
        Arc(lines, world, Vector3.UnitZ, Vector3.UnitY, r, center - top, MathF.PI, MathF.Tau, CharacterColor);
        if (controller.StepHeight > 0)
            Circle(lines, world, Vector3.UnitX, Vector3.UnitZ, r * 1.25f, controller.Feet + Vector3.UnitY * controller.StepHeight, CharacterColor with { W = 0.4f });
    }

    static readonly Vector4 BoneColor = new(1f, 0.82f, 0.3f, 1f);

    /// <summary>A selected animated object's bones (in the pose it is in now) as lines from each joint to its parent, with a small cross at each joint.</summary>
    static readonly Vector4 TyreColor = new(0.95f, 0.8f, 0.3f, 1f), SuspensionColor = new(0.4f, 0.9f, 0.95f, 1f);

    /// <summary>A selected tyre: its tread as two circles, and the spring's reach, from full droop to full squash.</summary>
    static void AddTyre(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Tyre>() is not { Enabled: true } tyre) return;
        var world = entity.Transform.WorldMatrix();
        static Vector3 Axis(Matrix4x4 m, Vector3 v) { var a = Vector3.TransformNormal(v, m); return a.LengthSquared() > 1e-10f ? Vector3.Normalize(a) : v; }
        Vector3 up = Axis(world, Vector3.UnitY), right = Axis(world, Vector3.UnitX), forward = Axis(world, -Vector3.UnitZ);
        var centre = tyre.WheelCentre;
        Func<Vector3, Vector3> same = p => p;
        foreach (var side in new[] { -0.5f, 0.5f })
            Circle(lines, same, forward, up, tyre.Radius, centre + right * (tyre.Width * side), TyreColor);
        Line(lines, centre - right * (tyre.Width / 2), centre + right * (tyre.Width / 2), TyreColor);
        // The spring: from its top down to the lowest the wheel's bottom can reach.
        var mount = world.Translation + up * (tyre.SuspensionTravel * 0.5f);
        Line(lines, mount, mount - up * (tyre.SuspensionTravel + tyre.Radius), SuspensionColor);
        Line(lines, mount - right * 0.08f, mount + right * 0.08f, SuspensionColor);
        var bottom = mount - up * (tyre.SuspensionTravel + tyre.Radius);
        Line(lines, bottom - right * 0.08f, bottom + right * 0.08f, SuspensionColor);
    }

    /// <summary>A selected bullet: where it is headed in a twentieth of a second, and how thick it is.</summary>
    static void AddBullet(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Bullet>() is not { Enabled: true } bullet) return;
        var world = entity.Transform.WorldMatrix();
        var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
        var origin = world.Translation;
        Line(lines, origin, origin + forward * MathF.Max(bullet.Speed * 0.05f, 0.2f), TyreColor);
        if (bullet.Radius > 0.001f)
        {
            var side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY) is { } c && c.LengthSquared() > 1e-6f ? c : Vector3.UnitX);
            Circle(lines, p => p, side, Vector3.Normalize(Vector3.Cross(side, forward)), bullet.Radius, origin, TyreColor);
        }
    }

    static readonly Vector4 GridColor = new(0.55f, 0.8f, 1f, 0.45f), GridOriginColor = new(1f, 0.85f, 0.3f, 0.9f);

    /// <summary>A selected grid's cells: the outline of each cell in its block, and a cross in the middle of the first.</summary>
    static void AddGrid(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Grid>() is not { Enabled: true, ShowGrid: true } grid) return;
        var (columns, rows) = (Math.Clamp(grid.Columns, 0, 100), Math.Clamp(grid.Rows, 0, 100));
        foreach (var cell in grid.Rectangle(columns, rows))
        {
            var corners = grid.CornersWorld(cell);
            for (var i = 0; i < corners.Length; i++) Line(lines, corners[i], corners[(i + 1) % corners.Length], GridColor);
        }
        if (columns > 0 && rows > 0)
        {
            var origin = grid.CellToWorld(grid.FromOffset(0, 0));
            var step = grid.CellSize * 0.12f;
            var (u, v, _) = grid.Axes;
            var world = entity.Transform.WorldMatrix();
            u = Vector3.Normalize(Vector3.TransformNormal(u, world));
            v = Vector3.Normalize(Vector3.TransformNormal(v, world));
            Line(lines, origin - u * step, origin + u * step, GridOriginColor);
            Line(lines, origin - v * step, origin + v * step, GridOriginColor);
        }
    }

    static readonly Vector4 SplineColor = new(1f, 0.72f, 0.25f, 1f);

    /// <summary>A selected spline's curve.</summary>
    static void AddSpline(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Spline>() is not { Enabled: true } spline) return;
        Vector3? last = null;
        foreach (var point in SplineTools.CurvePoints(spline))
        {
            if (last is { } from) Line(lines, from, point, SplineColor);
            last = point;
        }
    }

    static readonly Vector4 IkColor = new(1f, 0.55f, 0.15f, 1f);

    // What a rig is doing: a cross where each foot found ground and a line from the ankle to it, and a line from the head or a hand to what it is looking or reaching at.
    static void AddIk(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<IKRig>() is not { Enabled: true } rig) return;
        foreach (var (ankle, ground, found) in rig.Feet)
        {
            if (!found) continue;
            Line(lines, ankle, ground, IkColor);
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitZ }) Line(lines, ground - d * 0.08f, ground + d * 0.08f, IkColor);
        }
        foreach (var target in new[] { rig.LookTarget, rig.LeftHandTarget, rig.RightHandTarget })
        {
            if (target is null) continue;
            var at = target.Transform.WorldPosition();
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, at - d * 0.06f, at + d * 0.06f, IkColor);
        }
    }

    static readonly Vector4 RagdollColor = new(0.9f, 0.35f, 0.9f, 1f);
    static readonly Vector4 RagdollDownColor = new(1f, 0.25f, 0.2f, 1f);

    // The parts of a playing ragdoll as the physics has them (capsules, boxes, balls), where the weight is and where it would come down, and the spot a stepping foot is sent to.
    static void AddRagdoll(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Ragdoll>() is not { Enabled: true, Active: true } ragdoll) return;
        var size = Vector3.TransformNormal(Vector3.UnitY, entity.Transform.WorldMatrix()).Length();
        var color = ragdoll.State is RagdollState.Standing ? RagdollColor : RagdollDownColor;
        foreach (var (part, position, rotation) in ragdoll.Pieces)
        {
            Vector3 P(Vector3 local) => position + Vector3.Transform(local * size, rotation);
            var centre = part.ShapeCenter;
            var turn = part.ShapeTurn;
            Vector3 Q(Vector3 local) => P(centre + Vector3.Transform(local, turn));
            switch (part.Shape)
            {
                case RagdollShape.Box:
                {
                    var half = part.BoxHalf;
                    var corners = Enumerable.Range(0, 8).Select(i => Q(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z))).ToArray();
                    for (var i = 0; i < 8; i++)
                        for (var bit = 1; bit < 8; bit <<= 1)
                            if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], color);
                    break;
                }
                case RagdollShape.Sphere:
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitY, part.Radius, Vector3.Zero, color);
                    Circle(lines, Q, Vector3.UnitY, Vector3.UnitZ, part.Radius, Vector3.Zero, color);
                    Circle(lines, Q, Vector3.UnitZ, Vector3.UnitX, part.Radius, Vector3.Zero, color);
                    break;
                default:
                {
                    var top = Vector3.UnitY * part.HalfCylinder;
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, part.Radius, top, color);
                    Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, part.Radius, -top, color);
                    foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                        Line(lines, Q(top + side * part.Radius), Q(-top + side * part.Radius), color);
                    Arc(lines, Q, Vector3.UnitX, Vector3.UnitY, part.Radius, top, 0, MathF.PI, color);
                    Arc(lines, Q, Vector3.UnitZ, Vector3.UnitY, part.Radius, top, 0, MathF.PI, color);
                    Arc(lines, Q, Vector3.UnitX, Vector3.UnitY, part.Radius, -top, MathF.PI, MathF.Tau, color);
                    Arc(lines, Q, Vector3.UnitZ, Vector3.UnitY, part.Radius, -top, MathF.PI, MathF.Tau, color);
                    break;
                }
            }
        }
        if (ragdoll.Balance is { } balance)
        {
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, balance.Centre - d * 0.05f, balance.Centre + d * 0.05f, color);
            Line(lines, balance.Centre, balance.Capture, color);
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitZ }) Line(lines, balance.Capture - d * 0.08f, balance.Capture + d * 0.08f, color);
        }
        if (ragdoll.StepTarget is { } step)
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitZ }) Line(lines, step - d * 0.1f, step + d * 0.1f, IkColor);
    }

    static void AddSkeleton(List<ColoredVertex> lines, Entity entity)
    {
        AddIk(lines, entity);
        AddRagdoll(lines, entity);
        if (entity.Get<SpringBones>() is { Enabled: true } springs)
            foreach (var (from, to, radius) in springs.Links)
            {
                Line(lines, from, to, ClothColor);
                foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, to - d * radius, to + d * radius, ClothColor);
            }
        if (entity.Get<Animator>() is not { Enabled: true } animator) return;
        foreach (var (from, to) in animator.BoneLines())
        {
            Line(lines, from, to, BoneColor);
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, to - d * 0.03f, to + d * 0.03f, BoneColor);
        }
    }

    static readonly Vector4 NavMeshColor = new(0.25f, 1f, 0.45f, 1f);
    static readonly Vector4 NavPathColor = new(1f, 0.62f, 0.2f, 1f);
    static readonly Vector4 NavLinkColor = new(0.3f, 0.75f, 1f, 1f);
    static readonly Vector4 NavShutColor = new(1f, 0.35f, 0.3f, 1f);
    static readonly Vector4 NavAreaColor = new(0.25f, 1f, 0.45f, 0.45f);

    /// <summary>A selected surface's baked ground (the preview, or the game's while playing) as polygon outlines, and a selected agent's path.</summary>
    static void AddNavigation(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<NavMeshSurface>() is { Enabled: true } surface && (NavMesh.Active ?? surface.Preview) is { } mesh)
        {
            var lift = Vector3.UnitY * 0.03f;
            foreach (var polygon in mesh.Polygons)
                for (var i = 0; i < polygon.Length; i++)
                    Line(lines, polygon[i] + lift, polygon[(i + 1) % polygon.Length] + lift, NavMeshColor);
            foreach (var crossing in mesh.Crossings) NavCrossingLines(lines, crossing.From, crossing.To, crossing.Kind, crossing.BothWays, crossing.Lets(null) ? NavLinkColor : NavShutColor);
        }
        if (entity.Get<NavLink>() is { } link) NavCrossingLines(lines, link.Start, link.End, link.Kind, link.BothWays, link.Enabled ? NavLinkColor : NavShutColor);
        // The part of the world a surface with an Area Size bakes (its height is the mesh's own when the area has none).
        if (entity.Get<NavMeshSurface>() is { Enabled: true } limited && (NavMesh.Active ?? limited.Preview)?.Settings.Area is { } area)
        {
            var (low, high) = (area.Min, area.Max);
            if (high.Y > 1e5f && (NavMesh.Active ?? limited.Preview) is { } baked) (low.Y, high.Y) = (baked.Bounds.Min.Y, baked.Bounds.Max.Y + 2);
            for (var i = 0; i < 8; i++)
                foreach (var bit in new[] { 1, 2, 4 })
                    if ((i & bit) == 0)
                    {
                        Vector3 Corner(int k) => new((k & 1) == 0 ? low.X : high.X, (k & 2) == 0 ? low.Y : high.Y, (k & 4) == 0 ? low.Z : high.Z);
                        Line(lines, Corner(i), Corner(i | bit), NavAreaColor);
                    }
        }
        if (entity.Get<NavAgent>() is { Enabled: true, HasPath: true } agent && agent.Path.Count > 0)
        {
            var feet = entity.Transform.WorldPosition() - Vector3.UnitY * agent.BaseOffset;
            var from = feet + Vector3.UnitY * 0.05f;
            for (var i = Math.Max(agent.PathIndex, 0); i < agent.Path.Count; i++)
            {
                var to = agent.Path[i] + Vector3.UnitY * 0.05f;
                Line(lines, from, to, NavPathColor);
                foreach (var d in new[] { Vector3.UnitX, Vector3.UnitZ }) Line(lines, to - d * 0.15f, to + d * 0.15f, NavPathColor);
                from = to;
            }
        }
    }

    /// <summary>A way across: an arc for a jump, a line for the rest, with an arrow head at each end it can be gone to.</summary>
    static void NavCrossingLines(List<ColoredVertex> lines, Vector3 from, Vector3 to, NavLinkKind kind, bool bothWays, Vector4 color)
    {
        var lift = Vector3.UnitY * 0.06f;
        var rise = kind is NavLinkKind.Jump or NavLinkKind.Vault or NavLinkKind.Drop ? .5f + Vector3.Distance(from, to) * .08f : 0;
        Vector3 At(float t) => Vector3.Lerp(from, to, t) + lift + Vector3.UnitY * (rise * 4 * t * (1 - t));
        const int Steps = 12;
        for (var i = 0; i < Steps; i++) Line(lines, At((float)i / Steps), At((i + 1f) / Steps), color);
        void Head(Vector3 tip, Vector3 back)
        {
            var way = back - tip;
            if (way.LengthSquared() < 1e-8f) return;
            way = Vector3.Normalize(way);
            var side = MathF.Abs(way.Y) > .9f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(way, Vector3.UnitY));
            Line(lines, tip, tip + (way + side * .5f) * .25f, color);
            Line(lines, tip, tip + (way - side * .5f) * .25f, color);
        }
        Head(At(1), At(.9f));
        if (bothWays) Head(At(0), At(.1f));
    }

    static readonly Vector4 ClothColor = new(1f, 0.8f, 0.25f, 1f);

    /// <summary>Where a selected cloth is held: a small cross at each held point.</summary>
    static void AddCloth(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Cloth>() is not { Enabled: true } cloth) return;
        foreach (var at in cloth.HeldPoints)
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, at - d * 0.015f, at + d * 0.015f, ClothColor);
        var world = entity.Transform.WorldMatrix();
        foreach (var point in cloth.HoldPoints)
        {
            Circle(lines, p => Vector3.Transform(p, world), Vector3.UnitX, Vector3.UnitY, point.Radius, point.Position, ClothColor);
            Circle(lines, p => Vector3.Transform(p, world), Vector3.UnitY, Vector3.UnitZ, point.Radius, point.Position, ClothColor);
            Circle(lines, p => Vector3.Transform(p, world), Vector3.UnitZ, Vector3.UnitX, point.Radius, point.Position, ClothColor);
        }
    }

    /// <summary>A selected decal's box, with an arrow the way it points and a bar along the top of its picture.</summary>
    /// <summary>The pieces something breakable would come apart into, and how far something explosive reaches.</summary>
    static void AddCracks(List<ColoredVertex> lines, Entity entity)
    {
        if (BreakableInspector.ShowCracks && entity.Get<Breakable>() is { Enabled: true, IsBroken: false } thing)
        {
            var color = new Vector4(1f, 0.62f, 0.2f, 0.85f);
            foreach (var (a, b) in thing.CrackLines(BreakableInspector.Apart)) Line(lines, a, b, color);
        }
        if (entity.Get<Explosive>() is { Enabled: true } charge)
        {
            var (at, color) = (entity.Transform.WorldPosition(), new Vector4(1f, 0.35f, 0.2f, 0.8f));
            Vector3 P(Vector3 local) => at + local;
            Circle(lines, P, Vector3.UnitX, Vector3.UnitY, charge.Radius, Vector3.Zero, color);
            Circle(lines, P, Vector3.UnitY, Vector3.UnitZ, charge.Radius, Vector3.Zero, color);
            Circle(lines, P, Vector3.UnitZ, Vector3.UnitX, charge.Radius, Vector3.Zero, color);
        }
    }

    static void AddDecal(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Decal>() is not { Enabled: true } decal) return;
        var box = decal.Box();
        Vector3 At(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), box);
        var color = new Vector4(0.45f, 0.85f, 1f, 0.9f);
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0)
                {
                    Vector3 Corner(int k) => At((k & 1) != 0 ? 0.5f : -0.5f, (k & 2) != 0 ? 0.5f : -0.5f, (k & 4) != 0 ? 0.5f : -0.5f);
                    Line(lines, Corner(i), Corner(i | bit), color);
                }
        Line(lines, At(0, 0.5f, 0), At(0, -0.5f, 0), color);
        Line(lines, At(0, -0.5f, 0), At(0.07f, -0.3f, 0), color);
        Line(lines, At(0, -0.5f, 0), At(-0.07f, -0.3f, 0), color);
        Line(lines, At(-0.2f, 0.5f, -0.42f), At(0.2f, 0.5f, -0.42f), color);
    }

    static readonly Vector4 ParticleColor = new(1f, 0.7f, 0.3f, 0.9f);

    /// <summary>Where a selected particle system's particles are born: its ball, cone, box or disc.</summary>
    static void AddParticleShape(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<ParticleSystem>() is not { Enabled: true } system) return;
        var world = entity.Transform.WorldMatrix();
        Vector3 Q(Vector3 p) => Vector3.Transform(p, world);
        var r = MathF.Max(system.ShapeRadius, 0.01f);
        switch (system.Shape)
        {
            case ParticleEmitterShape.Point:
                foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, Q(-d * 0.15f), Q(d * 0.15f), ParticleColor);
                break;
            case ParticleEmitterShape.Sphere:
            case ParticleEmitterShape.Hemisphere:
                Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, Vector3.Zero, ParticleColor);
                Arc(lines, Q, Vector3.UnitX, Vector3.UnitY, r, Vector3.Zero, 0, system.Shape == ParticleEmitterShape.Sphere ? MathF.Tau : MathF.PI, ParticleColor);
                Arc(lines, Q, Vector3.UnitZ, Vector3.UnitY, r, Vector3.Zero, 0, system.Shape == ParticleEmitterShape.Sphere ? MathF.Tau : MathF.PI, ParticleColor);
                break;
            case ParticleEmitterShape.Circle:
                Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, Vector3.Zero, ParticleColor);
                break;
            case ParticleEmitterShape.Cone:
            {
                Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r, Vector3.Zero, ParticleColor);
                var length = 1.5f;
                var spread = MathF.Tan(float.DegreesToRadians(Math.Clamp(system.ShapeAngle, 0, 89))) * length;
                Circle(lines, Q, Vector3.UnitX, Vector3.UnitZ, r + spread, Vector3.UnitY * length, ParticleColor with { W = 0.5f });
                foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                    Line(lines, Q(side * r), Q(side * (r + spread) + Vector3.UnitY * length), ParticleColor with { W = 0.5f });
                break;
            }
            case ParticleEmitterShape.Box:
            {
                var half = Vector3.Abs(system.ShapeSize) / 2;
                var corners = Enumerable.Range(0, 8).Select(i => Q(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z))).ToArray();
                for (var i = 0; i < 8; i++)
                    for (var bit = 1; bit < 8; bit <<= 1)
                        if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], ParticleColor);
                break;
            }
        }
    }

    static readonly Vector4 SoundColor = new(0.9f, 0.45f, 0.65f, 0.9f);

    /// <summary>A positional sound's reach: a ring at its full-volume distance and a fainter one where it goes silent.</summary>
    static void AddSound(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<AudioSource>() is not { Enabled: true, Spatial: true } source) return;
        var center = entity.Transform.WorldPosition();
        Func<Vector3, Vector3> world = p => p;
        foreach (var (radius, color) in new[] { (source.MinDistance, SoundColor), (source.MaxDistance, SoundColor with { W = 0.35f }) })
        {
            Circle(lines, world, Vector3.UnitX, Vector3.UnitZ, radius, center, color);
            Circle(lines, world, Vector3.UnitX, Vector3.UnitY, radius, center, color);
            Circle(lines, world, Vector3.UnitY, Vector3.UnitZ, radius, center, color);
        }
    }

    static readonly Vector4 VolumeColor = new(0.55f, 0.8f, 1f, 0.9f);

    /// <summary>A local volume's box, and (fainter) how far outside it still reaches.</summary>
    static void AddVolume(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Volume>() is not { Enabled: true, IsGlobal: false } volume) return;
        var world = entity.Transform.WorldMatrix();
        Matrix4x4.Decompose(world, out var scale, out _, out _);
        void Box(Vector3 half, Vector4 color)
        {
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Transform(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z), world)).ToArray();
            for (var i = 0; i < 8; i++)
                for (var bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0) Line(lines, corners[i], corners[i | bit], color);
        }
        var half = Vector3.Abs(volume.Size) / 2;
        Box(half, VolumeColor);
        if (volume.BlendDistance > 0)
        {
            var s = Vector3.Max(Vector3.Abs(scale), new Vector3(1e-4f));
            Box(half + new Vector3(volume.BlendDistance) / s, VolumeColor with { W = 0.3f });
        }
    }

    static readonly Vector4 JointColor = new(1f, 0.55f, 0.85f, 1f);

    /// <summary>Joints: a line from the anchor to the other end, the hinge or slide axis, and a small cross at the anchor.</summary>
    static void AddJoints(List<ColoredVertex> lines, Entity entity)
    {
        foreach (var joint in entity.Components.OfType<Joint>().Where(j => j.Enabled))
        {
            var world = entity.Transform.WorldMatrix();
            var anchor = Vector3.Transform(joint.Anchor, world);
            var other = joint.ConnectedBody;
            var end = !joint.AutoConnectedAnchor
                ? other is not null ? Vector3.Transform(joint.ConnectedAnchor, other.Transform.WorldMatrix()) : joint.ConnectedAnchor
                : joint.Kind is JointKind.Spring or JointKind.Rope && other is not null ? other.Transform.WorldPosition() : anchor;
            if (Vector3.DistanceSquared(anchor, end) > 1e-6f) Line(lines, anchor, end, JointColor);
            const float S = 0.12f;
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, anchor - d * S, anchor + d * S, JointColor);
            if (joint.Kind is JointKind.Hinge or JointKind.Slider && joint.Axis.LengthSquared() > 1e-8f)
            {
                var axis = Vector3.Normalize(Vector3.TransformNormal(joint.Axis, world));
                Line(lines, anchor - axis * 0.6f, anchor + axis * 0.6f, JointColor);
            }
        }
    }

    static void Circle(List<ColoredVertex> lines, Func<Vector3, Vector3> toWorld, Vector3 u, Vector3 v, float radius, Vector3 center, Vector4 color) =>
        Arc(lines, toWorld, u, v, radius, center, 0, MathF.Tau, color);

    static void Arc(List<ColoredVertex> lines, Func<Vector3, Vector3> toWorld, Vector3 u, Vector3 v, float radius, Vector3 center, float from, float to, Vector4 color)
    {
        const int Segments = 32;
        var count = Math.Max(2, (int)MathF.Ceiling(Segments * (to - from) / MathF.Tau));
        var previous = toWorld(center + (u * MathF.Cos(from) + v * MathF.Sin(from)) * radius);
        for (var i = 1; i <= count; i++)
        {
            var angle = from + (to - from) * i / count;
            var next = toWorld(center + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius);
            Line(lines, previous, next, color);
            previous = next;
        }
    }

    static void Line(List<ColoredVertex> lines, Vector3 a, Vector3 b, Vector4 color)
    {
        lines.Add(new ColoredVertex(a, color));
        lines.Add(new ColoredVertex(b, color));
    }

    /// <summary>The world-space ray under a point in a viewport (pixels from its top-left).</summary>
    public static Ray ScreenRay(Vector2 point, Vector2 viewportSize, Matrix4x4 viewProjection)
    {
        var ndc = new Vector2(2 * point.X / viewportSize.X - 1, 1 - 2 * point.Y / viewportSize.Y);
        Matrix4x4.Invert(viewProjection, out var inverse);
        var near = Vector4.Transform(new Vector4(ndc, 0, 1), inverse);
        var far = Vector4.Transform(new Vector4(ndc, 1, 1), inverse);
        var origin = new Vector3(near.X, near.Y, near.Z) / near.W;
        var end = new Vector3(far.X, far.Y, far.Z) / far.W;
        return new Ray(origin, Vector3.Normalize(end - origin));
    }

    /// <summary>The nearest active entity with a mesh under the ray, or null.</summary>
    public static Entity? Pick(Scene scene, Ray ray) =>
        Nearest(scene, ray)?.Entity is { } hit ? hit.Get<LevelBlockSurface>() is not null && hit.Parent?.Get<LevelBlock>() is not null ? hit.Parent : hit : null;   // (a painted part of a block is the block)

    /// <summary>How far along a ray (of unit length) the first mesh or ground is, or null when it meets nothing.</summary>
    public static float? PickDistance(Scene scene, Ray ray) => Nearest(scene, ray)?.Distance;

    /// <summary>The first surface along a ray, passing through <paramref name="except"/>.</summary>
    public static SurfaceHit? Surface(Scene scene, Ray ray, IReadOnlySet<Entity>? except = null)
    {
        if (Nearest(scene, ray, except) is not { } hit) return null;
        var point = ray.At(hit.Distance);
        var normal = Vector3.UnitY;
        if (hit.Entity.Get<Terrain>() is not null)
        {
            // The slope over half a metre, not of one small triangle.
            float Height(float x, float z) => TerrainRenderer.Pick(scene, new Ray(point + new Vector3(x, 50, z), -Vector3.UnitY)) is { } ground ? 50 - ground.Distance : 0;
            normal = Vector3.Normalize(new Vector3(Height(-0.25f, 0) - Height(0.25f, 0), 0.5f, Height(0, -0.25f) - Height(0, 0.25f)));
        }
        else if (hit.Entity.Get<MeshRenderer>() is { } renderer && Matrix4x4.Invert(renderer.DrawMatrix(), out var inverse) && renderer.Mesh().Raycast(ray.Transform(inverse), out _, out var local))
        {
            normal = Vector3.TransformNormal(local, Matrix4x4.Transpose(inverse));
            normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
        }
        return new SurfaceHit(hit.Entity, point, normal);
    }

    static (Entity Entity, float Distance)? Nearest(Scene scene, Ray ray, IReadOnlySet<Entity>? except = null)
    {
        Entity? nearest = null;
        var nearestDistance = float.MaxValue;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer || except?.Contains(entity) == true) continue;
            if (entity.Get<MeshInstances>() is { Enabled: true }) continue; // its mesh isn't drawn at the object: pick it in the Hierarchy
            var world = renderer.DrawMatrix();
            if (!Matrix4x4.Invert(world, out var inverse)) continue; // e.g. zero scale

            var local = ray.Transform(inverse);
            if (!renderer.Mesh().Raycast(local, out var t)) continue;
            var distance = Vector3.Distance(ray.Origin, Vector3.Transform(local.At(t), world));
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = entity;
            }
        }
        if (TerrainRenderer.Pick(scene, ray) is { } ground && ground.Distance < nearestDistance && except?.Contains(ground.Entity) != true) (nearest, nearestDistance) = ground;
        return nearest is null ? null : (nearest, nearestDistance);
    }

    /// <summary>World-space box around an entity's mesh, terrain or water (or a small box at its position).</summary>
    public static BoundingBox WorldBounds(Entity entity)
    {
        if (entity.Get<Terrain>() is { } land)
        {
            var (half, matrix) = (land.Size * 0.5f, entity.Transform.WorldMatrix());
            return BoundingBox.FromPoints(new BoundingBox(new Vector3(-half.X, 0, -half.Z), new Vector3(half.X, land.Size.Y, half.Z)).Corners().Select(c => Vector3.Transform(c, matrix)));
        }
        if (entity.Get<WaterBody>() is { } lake)
        {
            var (min, max) = lake.Bounds;
            return new BoundingBox(min, max);
        }
        if (entity.Get<Water>() is { } water)
        {
            var at = entity.Transform.WorldPosition();
            var half = water.Infinite ? new Vector3(60, 5, 60) : new Vector3(water.Size.X * 0.5f, 1, water.Size.Y * 0.5f);   // an ocean has no size: a patch of it
            return new BoundingBox(at - half, at + half);
        }
        var world = entity.Get<MeshRenderer>()?.DrawMatrix() ?? entity.Transform.WorldMatrix();
        return entity.Get<MeshRenderer>() is { } renderer
            ? BoundingBox.FromPoints(renderer.Mesh().Bounds.Corners().Select(c => Vector3.Transform(c, world)))
            : new BoundingBox(world.Translation - new Vector3(0.5f), world.Translation + new Vector3(0.5f));
    }
}
