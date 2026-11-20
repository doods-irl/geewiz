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

    [ThreadStatic] static Scene? _lastScene;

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
        if (!ReferenceEquals(_lastScene, scene))
        {
            _lastScene = scene;
            if (context.ResetHistory()) ForgetReflectionCaptures();
        }
        RenderScene(context, scene, view);
    }

    [ThreadStatic] static bool _previewing;

    /// <summary>
    /// Draws a small scene made for a preview (a material ball in the Inspector) without disturbing the real scene's drawing: it doesn't count
    /// as "a different scene" (which would forget the real one's reflections and history every frame) and takes no part in reflection captures.
    /// Shiny surfaces therefore reflect a flat ambient colour in a preview.
    /// </summary>
    public static void RenderPreview(IRenderContext context, Scene scene, in SceneView view)
    {
        var captured = Captured;
        _previewing = true;
        try { RenderScene(context, scene, view); }
        finally { _previewing = false; Captured = captured; }
    }

    static void RenderScene(IRenderContext context, Scene scene, in SceneView view)
    {
        Atmosphere.ApplySun(scene);
        var cameraPosition = view.Eye ?? RenderView.CameraPositionOf(view.ViewProjection);
        var post = view.PostProcessing ? PostSettings.Blend(scene, cameraPosition, view.Antialiasing) : new PostSettings();
        var hdr = !post.IsNeutral;
        var background = new Vector3(view.Background.X, view.Background.Y, view.Background.Z);
        context.Clear(new Vector4(hdr ? Atmosphere.Linear(background) : background, view.Background.W));
        if (view.Sky) DrawSky(context, scene, view.ViewProjection, !hdr ? SkyOutput.Display : post.TonemapsSky ? SkyOutput.Raw : SkyOutput.Linear);
        var (drawn, solids) = DrawScene(context, scene, view.ViewProjection, view.Fog, hdr ? post : null, view.Eye, view.EyeViewProjection);
        if (hdr) context.PostProcess(post, drawn, solids);
    }

    /// <summary>The scene's objects. With <paramref name="post"/>, drawn as light for post-processing to finish.</summary>
    static (RenderView View, OutlineObject[] Solids) DrawScene(IRenderContext context, Scene scene, Matrix4x4 viewProjection, bool fog, PostSettings? post,
        Vector3? eye = null, Matrix4x4? eyeViewProjection = null)
    {
        Atmosphere.ApplySun(scene); // the sun follows the time of day, if the environment says so
        var cameraPosition = eye ?? RenderView.CameraPositionOf(viewProjection);
        // Far from the world's centre a float cannot hold a position to better than centimetres, then metres. So the frame is drawn relative to a
        // nearby origin: the view without the camera's position in it, world matrices and shadows all taken relative to that origin.
        var origin = RenderView.OriginFor(cameraPosition);
        Matrix4x4? relative = eyeViewProjection is { } fromEye ? Matrix4x4.CreateTranslation(origin - cameraPosition) * fromEye : null;
        var relativeViewProjection = relative ?? Matrix4x4.CreateTranslation(origin) * viewProjection;
        var rawSky = post?.TonemapsSky == true;
        var lighting = Lighting.From(scene, rawSky);
        RenderLocalShadows(context, scene, lighting, cameraPosition, origin);
        var time = Seconds;
        var view = new RenderView(viewProjection, cameraPosition, lighting, time,
            RenderShadows(context, scene, relativeViewProjection, cameraPosition, origin), fog ? FogView.From(scene.Environment, lighting, rawSky) : null,
            CloudView.From(scene.Environment, lighting, time, GraphicsSettings.Current), Hdr: post is not null, Reflections: post?.Reflections ?? 0,
            Origin: origin, RelativeViewProjection: relative);

        // Solid objects (ink lines, ambient occlusion and screen-space reflections all use them).
        var (solids, inked) = CollectSolids(scene, cameraPosition);
        if (view.Reflections > 0) context.PrepareScreenReflections(view, solids, post!);

        // Reflections: the sky and probes are captured now, while this frame's shadows are ready to reuse.
        var probes = ReflectionProbe.In(scene);
        var reflective = !_previewing && scene.All().Any(e => e.IsActiveInHierarchy() && e.Get<MeshRenderer>() is { Enabled: true } r && ShaderOf(r).UsesReflections);
        var skyCaptured = reflective && CaptureReflections(context, scene, view, probes, rawSky ? SkyOutput.Raw : SkyOutput.Linear);

        DrawObjects(context, scene, view, probes, skyCaptured);
        if (inked) context.DrawOutlines(view, solids);
        DrawParticles(context, scene, view);
        return (view, solids);
    }

    /// <summary>The particles of every active system that has some alive: far systems first, so they blend in order.</summary>
    static void DrawParticles(IRenderContext context, Scene scene, RenderView view)
    {
        var (right, up) = CameraAxes(view.ViewProjection);
        var tints = new List<(ParticleBatch Batch, float Distance)>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var system in entity.Components.OfType<ParticleSystem>())
            {
                if (!system.Enabled || system.ParticleCount == 0) continue;
                if (system.Gather(view.CameraPosition, right, up, LitTint(system, view.Lighting)) is { } batch)
                    tints.Add((batch, Vector3.DistanceSquared(entity.Transform.WorldPosition(), view.CameraPosition)));
            }
        }
        foreach (var (batch, _) in tints.OrderByDescending(t => t.Distance)) context.DrawParticles(batch, view);
    }

    /// <summary>What light does to a lit system's colours: its ambient and the main light, so smoke at night is dark.</summary>
    public static Vector3 LitTint(ParticleSystem system, Lighting lighting)
    {
        if (!system.Lit) return Vector3.One;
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
    static void DrawObjects(IRenderContext context, Scene scene, RenderView view, IReadOnlyList<ReflectionProbe>? probes, bool skyCaptured)
    {
        var blended = new List<(Entity Entity, MeshRenderer Renderer, Shader Shader, Matrix4x4 World)>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
            var shader = ShaderOf(renderer);
            var world = renderer.DrawMatrix();
            if (shader.Blend != ShaderBlend.Opaque) { blended.Add((entity, renderer, shader, world)); continue; }
            if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, world.Translation, skyCaptured));
            Draw(context, renderer, shader, world, view);
        }
        TerrainRenderer.Draw(context, scene, view);
        foreach (var (_, renderer, shader, world) in blended.OrderByDescending(b => Vector3.DistanceSquared(b.World.Translation, view.CameraPosition)))
        {
            if (shader.UsesReflections) context.UseProbe(ProbeFor(probes, world.Translation, skyCaptured));
            Draw(context, renderer, shader, world, view);
        }
    }

    /// <summary>The reflections for something at <paramref name="position"/>: the probe it's most inside (if any) over the sky's.</summary>
    static ProbeUse ProbeFor(IReadOnlyList<ReflectionProbe>? probes, Vector3 position, bool skyCaptured)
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
        public long SkyTicks;
        public readonly ReflectionProbe?[] Owners = new ReflectionProbe?[1 + ReflectionProbe.Maximum];
        public readonly int[] Signatures = new int[1 + ReflectionProbe.Maximum];
        public readonly long[] Ticks = new long[1 + ReflectionProbe.Maximum];
    }

    static CaptureState Captured = new();

    /// <summary>Forgets what's been captured, so the sky and every probe are captured again next frame (tests, or after the GPU context is recreated).</summary>
    public static void ForgetReflectionCaptures() => Captured = new CaptureState();

    /// <summary>How often the sky's reflection is refreshed (the sun moves, clouds drift), in milliseconds.</summary>
    public const long SkyRefreshMilliseconds = 250;

    /// <summary>Probes captured in one frame at most: the rest wait their turn, so a scene full of probes doesn't stall.</summary>
    public const int ProbeCapturesPerFrame = 2;

    /// <summary>Captures the sky's reflection (when it's due) and each probe that wants refreshing. True when the sky's reflection exists.</summary>
    static bool CaptureReflections(IRenderContext context, Scene scene, RenderView view, IReadOnlyList<ReflectionProbe> probes, SkyOutput skyOutput)
    {
        var now = Environment.TickCount64;
        var skyView = SkyView.From(scene, view.Lighting, view.Time, skyOutput);
        var main = view;
        if (Captured.SkyTicks == 0 || now - Captured.SkyTicks >= SkyRefreshMilliseconds)
        {
            Captured.SkyTicks = Math.Max(now, 1);
            context.CaptureProbe(0, main.CameraPosition, 128, 2000, face =>
            {
                context.Clear(Vector4.Zero);
                context.DrawSky(skyView, face);
            });
        }

        var budget = ProbeCapturesPerFrame;
        for (var i = 0; i < probes.Count && budget > 0; i++)
        {
            var (probe, slot) = (probes[i], i + 1);
            var due = Captured.Owners[slot] != probe || Captured.Signatures[slot] != probe.Signature || probe.Refresh switch
            {
                ProbeRefresh.Once => false,
                ProbeRefresh.Timed => now - Captured.Ticks[slot] >= probe.Interval * 1000,
                _ => true,
            };
            if (!due || probe.Entity is not { } entity) continue;
            budget--;
            (Captured.Owners[slot], Captured.Signatures[slot], Captured.Ticks[slot]) = (probe, probe.Signature, now);
            var position = entity.Transform.WorldPosition();
            context.CaptureProbe(slot, position, (int)probe.Resolution, probe.FarClip, face =>
            {
                // This direction, seen from the probe: the sky, then the scene as light (reusing this frame's shadows).
                context.Clear(Vector4.Zero);
                context.DrawSky(skyView, face);
                context.UseProbe(new ProbeUse(Sky: true));
                DrawObjects(context, scene, main with { ViewProjection = face, CameraPosition = position, Hdr = true, Reflections = 0, RelativeViewProjection = null }, null, skyCaptured: true);
            });
        }
        return true;
    }

    /// <summary>
    /// The scene's solid objects with their ink settings (every solid object takes part so lines are hidden behind
    /// it), and whether any has an Outline.
    /// </summary>
    static (OutlineObject[] Solids, bool Inked) CollectSolids(Scene scene, Vector3 cameraPosition)
    {
        var inked = false;
        var objects = new List<OutlineObject>();
        var nextId = 1;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
            if (ShaderOf(renderer).Blend != ShaderBlend.Opaque) continue;
            var outline = Outline.For(entity);
            var shaderInk = outline is null ? ShaderInk(renderer) : null; // an Outline component wins over the shader's own settings
            inked |= outline is not null || shaderInk is not null;
            var id = (nextId++ - 1) % 255 + 1;
            var world = renderer.DrawMatrix();
            objects.Add(outline is not null
                ? new OutlineObject(renderer.Mesh(), world, outline.Color, Math.Clamp(outline.Width, 0.5f, 16), Math.Clamp(outline.Strength, 0, 1),
                    Math.Clamp(outline.CreaseAngle, 1, 180), Math.Clamp(outline.DepthSensitivity, 0, 1), outline.InnerLines, outline.ThinWithDistance,
                    // One id for everything under the same Outline: a model's parts are one object to ink.
                    outline.Entity is { } owner && owner != entity ? (owner.Id.GetHashCode() & 0x7fffffff) % 255 + 1 : id)
                : shaderInk is { } ink
                    ? new OutlineObject(renderer.Mesh(), world, ink.Color, ink.Width, 1, ink.Crease, 0.5f, ink.Inner, true, id)
                    : new OutlineObject(renderer.Mesh(), world, default, 0, 0, 180, 0, false, false, id));
        }
        TerrainRenderer.AddSolids(objects, scene, cameraPosition, ref nextId); // ground hides things behind it from ambient occlusion and fog
        return ([.. objects], inked);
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

    /// <summary>
    /// The main directional light's shadow, if it casts one: cascades (Project Settings > Graphics) fitted to
    /// what the camera sees, up to the light's shadow distance; opaque renderers with Cast Shadows on block light.
    /// </summary>
    /// <param name="relativeViewProjection">The view-projection for positions relative to <paramref name="origin"/>: the cascades are fitted, and the casters drawn, in that space.</param>
    static ShadowView? RenderShadows(IRenderContext context, Scene scene, Matrix4x4 relativeViewProjection, Vector3 cameraPosition, Vector3 origin)
    {
        var light = Lighting.ShadowCaster(scene);
        ShadowView? shadow = light is not null
            ? ShadowFor(light, relativeViewProjection, GraphicsSettings.Current)
            : UniverseSky.DirectionToSun(scene) is { } towardsSun
                ? ShadowFor(-towardsSun, relativeViewProjection, GraphicsSettings.Current)
                : null;
        if (shadow is null) return null;

        var casters = new List<ShadowCaster>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true, CastShadows: true } renderer) continue;
            if (ShaderOf(renderer).Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply) continue; // see-through things don't block light
            casters.Add(new ShadowCaster(renderer.Mesh(), renderer.DrawMatrix()));
        }
        TerrainRenderer.AddCasters(casters, scene, cameraPosition);
        for (var i = 0; i < casters.Count; i++) casters[i] = casters[i] with { World = Rebase(casters[i].World, origin) };
        context.RenderShadowMap(shadow.Value, [.. casters]);
        return shadow;
    }

    /// <summary>
    /// All-around shadow maps for the point, spot, area and mesh lights that cast shadows: drawn from each light's
    /// centre, with everything that blocks light except the light's own object.
    /// </summary>
    /// <summary>The cascades and look of a directional light's shadow seen through a camera.</summary>
    public static ShadowView ShadowFor(Light light, Matrix4x4 viewProjection, GraphicsSettings settings)
    {
        var resolution = (int)light.ShadowResolution;
        var distance = Math.Clamp(light.ShadowDistance, 1f, 1000f);
        var ends = settings.CascadeEnds().Select(e => e * distance).ToArray();
        var cascades = ShadowView.FitCascades(light.Entity!.Transform.Forward(), viewProjection, ends, resolution, MathF.Max(0, light.ShadowBias),
            reach: MathF.Max(50f, distance * 0.5f));
        var taps = settings.SoftShadowFilter switch { ShadowFilter.Low => 2, ShadowFilter.High => 6, _ => 4 };
        return new ShadowView(cascades, resolution, Math.Clamp(light.ShadowStrength, 0, 1), light.Shadows == ShadowMode.Soft,
            Blend: Math.Clamp(settings.CascadeBlend, 0, 0.5f), FadeStart: distance * (1 - Math.Clamp(settings.ShadowFadeOut, 0, 1)), Taps: taps);
    }

    /// <summary>A Universe star's default soft cascaded shadow, without requiring a hand-placed scene light.</summary>
    public static ShadowView ShadowFor(Vector3 lightDirection, Matrix4x4 viewProjection, GraphicsSettings settings)
    {
        const int resolution = (int)ShadowResolution.High;
        const float distance = 120, bias = .05f;
        var ends = settings.CascadeEnds().Select(e => e * distance).ToArray();
        var cascades = ShadowView.FitCascades(lightDirection, viewProjection, ends, resolution, bias, reach: 60);
        var taps = settings.SoftShadowFilter switch { ShadowFilter.Low => 2, ShadowFilter.High => 6, _ => 4 };
        return new ShadowView(cascades, resolution, .85f, Soft: true,
            Blend: Math.Clamp(settings.CascadeBlend, 0, .5f), FadeStart: distance * (1 - Math.Clamp(settings.ShadowFadeOut, 0, 1)), Taps: taps);
    }

    static void RenderLocalShadows(IRenderContext context, Scene scene, Lighting lighting, Vector3 cameraPosition, Vector3 origin)
    {
        var shadowed = lighting.Locals.Where(l => l.ShadowIndex >= 0).OrderBy(l => l.ShadowIndex).ToList();
        var blockers = new List<(Guid Entity, ShadowCaster Caster)>();
        if (shadowed.Count > 0)
            foreach (var entity in scene.All())
            {
                if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true, CastShadows: true } renderer) continue;
                if (ShaderOf(renderer).Blend is ShaderBlend.Transparent or ShaderBlend.Additive or ShaderBlend.Multiply) continue;
                blockers.Add((entity.Id, new ShadowCaster(renderer.Mesh(), renderer.DrawMatrix())));
            }
        context.RenderLocalShadows(
            [.. shadowed.Select(l => l.Position - origin)], // drawn relative to the render origin, like everything else
            [.. shadowed.Select(l => l.Range)],
            // Farther lights get smaller maps (Project Settings > Graphics > Local Shadow LOD Distance).
            [.. shadowed.Select(l => GraphicsSettings.Current.LocalShadowResolution(l.ShadowResolution, MathF.Max(0, Vector3.Distance(l.Position, cameraPosition) - l.Range * 0.5f)))],
            [.. shadowed.Select(l =>
            {
                var casters = blockers.Where(b => b.Entity != l.Entity).Select(b => b.Caster).ToList();
                TerrainRenderer.AddCasters(casters, scene, cameraPosition, l.Position, l.Range);
                return casters.Select(c => c with { World = Rebase(c.World, origin) }).ToArray();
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

    /// <summary>A base shader or layer's shader, or the magenta error shader when it can't be found or read.</summary>
    public static Shader ShaderOf(IShaderSettings settings) => Shaders.Find(settings.Shader) is { Error: null } shader ? shader : Shaders.Error;

    /// <summary>The base shader, then each enabled layer over it (same geometry, so layers pass the depth test exactly where the base is).</summary>
    static void Draw(IRenderContext context, MeshRenderer renderer, Shader shader, Matrix4x4 world, in RenderView view)
    {
        var mesh = renderer.Mesh();
        DrawPass(context, mesh, renderer, shader, world, view, renderer.ReceiveShadows);
        foreach (var layer in renderer.Layers)
            if (layer.Enabled) DrawPass(context, mesh, layer, ShaderOf(layer), world, view, renderer.ReceiveShadows);
    }

    static void DrawPass(IRenderContext context, Mesh mesh, IShaderSettings settings, Shader shader, Matrix4x4 world, in RenderView view, bool receiveShadows)
    {
        var properties = shader.Properties;
        Span<Vector4> values = stackalloc Vector4[properties.Count];
        var textures = new string?[properties.Count];
        for (var i = 0; i < properties.Count; i++)
        {
            values[i] = settings.Value(properties[i]);
            if (properties[i].Kind == ShaderPropertyKind.Texture) textures[i] = settings.Textures.GetValueOrDefault(properties[i].Name);
        }
        context.DrawMesh(mesh, world, shader, values, view, receiveShadows, textures);
    }

    /// <summary>Wireframe hints for things with no mesh (cameras, lights) and an outline around selected entities.</summary>
    public static void DrawGizmos(IRenderContext context, Scene scene, IEnumerable<Entity> selected, Matrix4x4 viewProjection)
    {
        var lines = new List<ColoredVertex>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            if (entity.Get<Camera>() is { } camera) AddCamera(lines, entity, camera);
            if (entity.Get<Light>() is { } light)
            {
                if (light.Kind == LightType.Directional) AddLight(lines, entity);
                else AddLocalLight(lines, entity, light, selected.Contains(entity));
            }
        }
        foreach (var entity in selected)
        {
            AddOutline(lines, entity);
            AddColliders(lines, entity);
            AddJoints(lines, entity);
            AddVolume(lines, entity);
            AddProbe(lines, entity);
            AddSound(lines, entity);
            AddParticleShape(lines, entity);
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
        var halfHeight = depth * MathF.Tan(float.DegreesToRadians(camera.FieldOfView) / 2);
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
    static void AddLocalLight(List<ColoredVertex> lines, Entity entity, Light light, bool selected)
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
            var corners = renderer.Mesh().Bounds.Corners().Select(c => Vector3.Transform(c, world)).ToArray();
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

    static void AddSkeleton(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<Animator>() is not { Enabled: true } animator) return;
        foreach (var (from, to) in animator.BoneLines())
        {
            Line(lines, from, to, BoneColor);
            foreach (var d in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) Line(lines, to - d * 0.03f, to + d * 0.03f, BoneColor);
        }
    }

    static readonly Vector4 NavMeshColor = new(0.25f, 1f, 0.45f, 1f);
    static readonly Vector4 NavPathColor = new(1f, 0.62f, 0.2f, 1f);

    /// <summary>A selected surface's baked ground (the preview, or the game's while playing) as polygon outlines, and a selected agent's path.</summary>
    static void AddNavigation(List<ColoredVertex> lines, Entity entity)
    {
        if (entity.Get<NavMeshSurface>() is { Enabled: true } surface && (NavMesh.Active ?? surface.Preview) is { } mesh)
        {
            var lift = Vector3.UnitY * 0.03f;
            foreach (var polygon in mesh.Polygons)
                for (var i = 0; i < polygon.Length; i++)
                    Line(lines, polygon[i] + lift, polygon[(i + 1) % polygon.Length] + lift, NavMeshColor);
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
    public static Entity? Pick(Scene scene, Ray ray)
    {
        Entity? nearest = null;
        var nearestDistance = float.MaxValue;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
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
        if (TerrainRenderer.Pick(scene, ray) is { } ground && ground.Distance < nearestDistance) nearest = ground.Entity;
        return nearest;
    }

    /// <summary>World-space box around an entity's mesh (or a small box at its position).</summary>
    public static BoundingBox WorldBounds(Entity entity)
    {
        var world = entity.Get<MeshRenderer>()?.DrawMatrix() ?? entity.Transform.WorldMatrix();
        return entity.Get<MeshRenderer>() is { } renderer
            ? BoundingBox.FromPoints(renderer.Mesh().Bounds.Corners().Select(c => Vector3.Transform(c, world)))
            : new BoundingBox(world.Translation - new Vector3(0.5f), world.Translation + new Vector3(0.5f));
    }
}
