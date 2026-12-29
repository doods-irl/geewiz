using System.Numerics;
using Geewiz.Core;
using Geewiz.Vulkan;

namespace Geewiz.Editor;

/// <summary>A view's last frame for motion blur: whether there was one, its view (relative to its origin), its origin, and when it was.</summary>
internal sealed class MotionState
{
    public bool Has;
    public Matrix4x4 ViewProjection;
    public Vector3 Origin;
    public long At;
}

/// <summary>A view's objects as last drawn (by the key the scene gives each, such as its renderer): their world matrices and the frame they were drawn in.</summary>
internal sealed class ObjectMotion
{
    public readonly Dictionary<object, (Matrix4x4 World, long Frame, Mesh Mesh, int Version)> Last = new(ReferenceEqualityComparer.Instance);
    public long Frame;
    public VkMotionInstance[] CrowdScratch = [];
}

internal sealed class ReflectionState
{
    public Matrix4x4 ViewProjection;
    public int Width, Height;
    public long At;
    public bool Valid;
}

internal sealed class ScreenLightState
{
    public Matrix4x4 RelativeViewProjection;
    public Vector3 Origin, Eye, Forward;
    public int Width, Height;
    public float Bounce, Contact;
    public long MadeAt, Frame;
    public bool Valid;
}

internal sealed partial class VulkanContext(int width, int height, VkSceneRenderer? renderer = null, Host.Graphics.CloudFrameState? history = null,
    Host.Graphics.TemporalHistory? temporal = null, ScreenLightState? screenLight = null, ReflectionState? reflections = null, MotionState? motion = null,
    ObjectMotion? objects = null) : IRenderContext
{
    // Only the synchronous render target opts in. Standalone frame recorders retain their copies.
    public sealed class InstanceScratch : IDisposable
    {
        readonly List<Matrix4x4[]> _rented = [];
        /// <summary>Room for at least so many, lent until this is disposed of.</summary>
        public Matrix4x4[] Rent(int count)
        {
            var data = System.Buffers.ArrayPool<Matrix4x4>.Shared.Rent(count);
            _rented.Add(data);
            return data;
        }
        public Matrix4x4[] Snapshot(ReadOnlySpan<Matrix4x4> source)
        {
            var data = Rent(source.Length);
            source.CopyTo(data);
            return data;
        }
        // Clustered light buffers (LightClusters), lent for one render: everything in them has been copied to the frame's memory by the time it ends.
        static readonly Stack<uint[]> LightBuffers = new();
        readonly List<uint[]> _lights = [];
        public uint[] RentLights()
        {
            uint[]? buffer;
            lock (LightBuffers) LightBuffers.TryPop(out buffer);
            _lights.Add(buffer ??= new uint[LightClusters.Entries * 4]);
            return buffer;
        }
        public void Dispose()
        {
            foreach (var data in _rented) System.Buffers.ArrayPool<Matrix4x4>.Shared.Return(data);
            _rented.Clear();
            lock (LightBuffers)
                foreach (var buffer in _lights) if (LightBuffers.Count < 16) LightBuffers.Push(buffer);
            _lights.Clear();
        }
    }
    internal InstanceScratch? Scratch { get; init; }

    // Every view's clustered light buffer is this size, so one descriptor size fits all of them.
    static VulkanContext() => VkSceneRenderer.LightClusterBytes = LightClusters.Bytes;
    public bool UsesSceneDepth => renderer != null;
    readonly List<VkDraw> _draws = [];
    readonly List<VkMaterialDraw> _materials = [];
    // A context records one view. Resolve file timestamps once per view, even when
    // hundreds of terrain tiles share the same paint, rock and canopy maps.
    readonly Dictionary<string, Texture?> _materialImages = new(StringComparer.Ordinal);
    Texture? MaterialImage(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (!_materialImages.TryGetValue(path, out var image))
            _materialImages[path] = image = Textures.Load(path);
        return image;
    }
    static readonly HashSet<string> _reported = [];
    Matrix4x4? _viewProjection;
    Lighting _lighting = Lighting.Default;
    Vector4 _clear = new(0, 0, 0, 1);
    bool _hdr;
    PostSettings? _post;
    readonly List<VkShadowMap> _maps = [];

    VulkanContext? _capture;
    VkPlanar? _planar;
    ProbeData? _probes;
    VkProbeLight? _probeLight;

    public bool CanRelightProbes(ProbeData data) => renderer?.SupportsProbeRelight(data) == true;

    bool UseGrid(ProbeGridView? grid, Lighting lighting)
    {
        if (grid == null || renderer == null || !renderer.SupportsProbeGrid(grid.Data)) return false;
        if (grid.GpuRelight && CanRelightProbes(grid.Data))
            _probeLight ??= new VkProbeLight(ProbeCombine.SkyOf(lighting), lighting.Color);
        else if (grid.Data.Combined == null) ProbeCombine.Tick(grid.Data, lighting);
        _probes = grid.Data;
        return true;
    }

    static void GridBounds(SpirvBlockWriter f, ProbeData data)
    {
        f.Set("uProbeMin", [data.Min.X,data.Min.Y,data.Min.Z,data.Spacing]);
        f.Set("uProbeSize", [data.Nx,data.Ny,data.Nz+1,data.Nz]);
    }
    float? _clipHeight;
    bool _usePlanar;

    public bool CapturePlanar(float clipHeight, Action draw)
    {
        if (renderer == null || _capture != null || _clipHeight.HasValue || !float.IsFinite(clipHeight)) return false;
        int divisor = GraphicsSettings.Current.LowResolutionReflections ? 4 : 2;
        int w = Math.Max(64, width / divisor), h = Math.Max(64, height / divisor);
        // SceneRenderer calls back through this same context. Keep the main view and its
        // temporal state untouched, and share the already recorded shadow maps.
        var mirror = new VulkanContext(w, h, renderer) { _clipHeight = clipHeight, _hdr = true, Scratch = Scratch };
        mirror._maps.AddRange(_maps);
        mirror._pendingSizes = _pendingSizes;
        _capture = mirror;
        try { draw(); }
        finally { _capture = null; }
        _planar = new VkPlanar(w, h, mirror.Frame());
        return true;
    }

    public void UsePlanar(bool on) => _usePlanar = on && _capture == null && _planar != null;

    public int Width => _capture?.Width ?? width;
    public int Height => _capture?.Height ?? height;

    public VkFrame Frame()
    {
        if (_sky == null && history != null) history.Valid = history.Drawn = false;
        // Colours given to Clear are as shown (sRGB) unless the frame is drawn as light (HDR), where they are linear already.
        var background = _hdr ? new Vector3(_clear.X, _clear.Y, _clear.Z) : Atmosphere.Linear(new Vector3(_clear.X, _clear.Y, _clear.Z));
        return new VkFrame(_draws, _viewProjection ?? Matrix4x4.Identity, _lighting.Direction, _lighting.Color, _lighting.Ambient, _lighting.AmbientBelow ?? _lighting.Ambient * 0.4f,
            new Vector4(background, 1)) { Reflections = _reflections, Probes = _probes, ProbeLight = _probeLight, Fog = _fog, Planar = _planar, Materials = _materials, Shadows = _maps, Post = _post, Sky = _sky, SkyFog = _skyFog, Clouds = _clouds.HasValue, Storms = _clouds?.Storms?.Texture,
            Temporal = _temporal, HistoryKey = history, Particles = _particles, ScreenPasses = _screens, DepthSheets = _sheets,
            ScreenLight = _closeLight, ReadsScreenLight = _readsCloseLight, Occlusion = _occlusion, Cavity = _cavity, Shafts = _shafts,
            ReflectionCapture = _reflectionCapture, ReadsReflections = _readsReflections, DepthOfField = _focus, Ink = _ink,
            Flares = _flares, Distortions = _distortions, MotionBlur = _motionBlur, Motion = MotionFor() }.WithLines(_lines);
    }

    public void Clear(Vector4 color) => (_capture ?? this)._clear = color;

    readonly List<VkLineBatch> _lines = [];

    public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) => DrawLines(vertices, viewProjection, true);

    public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection, bool depthTest)
    {
        if (vertices.Length < 2) return;
        _lines.Add(new VkLineBatch(System.Runtime.InteropServices.MemoryMarshal.Cast<ColoredVertex, VkLineVertex>(vertices).ToArray(), viewProjection, depthTest));
    }

    public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting)
    {
        if (_capture != null) { _capture.DrawMesh(mesh, world, viewProjection, color, lighting); return; }
        _viewProjection ??= viewProjection;
        _lighting = lighting;
        _draws.Add(new VkDraw(mesh, world, new Vector3(color.X, color.Y, color.Z)));
    }

    public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) =>
        Record(mesh, [world], shader, values, view, textures, instanced: false, receiveShadows);

    public void DrawMeshInstanced(Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) =>
        Record(mesh, worlds, shader, values, view, textures, instanced: true, receiveShadows);

    void Record(Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, ReadOnlySpan<string?> textures, bool instanced, bool receiveShadows)
    {
        if (_capture != null)
        {
            _capture.Record(mesh, worlds, shader, values, view, textures, instanced, receiveShadows);
            return;
        }
        _viewProjection ??= view.ViewProjection;
        if (_viewProjection != view.ViewProjection) return;
        _lighting = view.Lighting;
        _hdr |= view.Hdr;
        if (renderer is not null)
        {
            DrawMaterial(renderer, mesh, worlds, shader, values, view, textures, instanced, receiveShadows);
            return;
        }
        // (No renderer: the M1 recorder, opaque surfaces in their base colour.)
        if (shader.Blend != ShaderBlend.Opaque) return;
        var albedo = AlbedoOf(shader, values);
        foreach (var world in worlds)
        {
            // Components tuck three numbers of their own into a copy's unused corner (Shader's InstanceData): not part of where it is.
            var placed = world;
            (placed.M14, placed.M24, placed.M34, placed.M44) = (0, 0, 0, 1);
            _draws.Add(new VkDraw(mesh, placed, albedo));
        }
    }

    /// <summary>
    /// Keep material lighting in linear space when the scene requests HDR.
    /// </summary>
    void DrawMaterial(VkSceneRenderer renderer, Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, ReadOnlySpan<string?> textures, bool instanced, bool receiveShadows)
    {
        if (mesh.Indices.Count == 0 || worlds.Length == 0) return;
        if (renderer.Material(shader, out var error) is not { } material)
        {
            if (error is null) return; // still compiling in the background: drawn once it's ready
            lock (_reported)
                if (_reported.Add(shader.Reference)) Log.Warning($"Vulkan: {shader.Name} can't be drawn yet: {error}");
            return;
        }
        if (view.Clouds is { } clouds) _clouds = clouds;
        var template = TemplateFor(material, shader, worlds, values, view, instanced, receiveShadows);
        var origin = view.Origin;
        var world = instanced ? Matrix4x4.Identity : worlds[0];
        var normal = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        var properties = shader.Properties;
        var own = new Vector4[properties.Count];
        for (var i = 0; i < own.Length; i++) own[i] = i < values.Length ? values[i] : properties[i].Default;

        // The material's textures: a property's picture, or its fallback colour; the other slots get their stand-ins.
        var slots = material.Samplers;
        var pictures = new VkTextureSource?[slots.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            var property = slots[i].Property;
            if (property < 0)
            {
                if (slots[i].Sampler.Name == "uAirPaths" && view.AirPaths != null)
                    pictures[i] = new VkTextureSource(view.AirPaths, Vector4.Zero);
                if (slots[i].Sampler.Name == "uDecalSheet" && view.Lighting.Decals is { } decals)
                    pictures[i] = new VkTextureSource(decals.Sheet, Vector4.Zero);
                if (slots[i].Sampler.Name == "uLightPictures")
                    pictures[i] = new VkTextureSource(view.Lighting.Pictures ?? LightPictures.Blank, Vector4.One);
                if (slots[i].Sampler.Name == "uLandLight" && view.LandLight != null)
                    pictures[i] = new VkTextureSource(view.LandLight, Vector4.Zero);
                if (slots[i].Sampler.Name == "uCanopySky" && view.CanopySky != null)
                    pictures[i] = new VkTextureSource(view.CanopySky, Vector4.One);
                if (slots[i].Sampler.Name == "uCanopyMap" && view.Canopy != null)
                    pictures[i] = new VkTextureSource(view.Canopy, Vector4.One);
                continue;
            }
            var path = property < textures.Length ? textures[property] : null;
            var texture = MaterialImage(path);
            pictures[i] = new VkTextureSource(texture, properties[property].Fallback ?? Vector4.One);
        }

        // Snapshot the field's scratch data. The upload or compute pass rebases it once.
        var copies = instanced ? Scratch?.Snapshot(worlds) ?? worlds.ToArray() : null;
        _materials.Add(new VkMaterialDraw(material, mesh, template.Vertex, template.Fragment, copies, pictures)
        {
            InstanceOrigin = origin, InstanceCount = instanced ? worlds.Length : 0,
            CullProjection = shader.Blend == ShaderBlend.Opaque &&
                (instanced ? (mesh.IsSkinned && shader.Reference is "Lit" or "PBR" or "Character") || shader.Reference is "Grass" or "Cover" or "Foliage" or "Leaves"
                           : shader.Reference is "Terrain" or "TerrainLayers")
                && ReferenceEquals(shader, Shaders.Find(shader.Reference)) ? view.RelativeVP : null,
            ReflectionSlot = template.ReflectionSlot,
            Lights = template.Lights,
            Mirror = _usePlanar,
            Patch = new VkDrawPatch(instanced, view.Rebase(world), normal, view.LevelFade, own),
        });
    }

    /// <summary>
    /// A material's uniforms as everything but the draw itself decides them (the view, lights, shadows, weather, fog, probes): filled once and shared by every draw
    /// that agrees on those, each draw then writing only its own part (<see cref="VkDrawPatch"/>) into a copy. Made again when the view or the context's state changes.
    /// </summary>
    sealed record Template(byte[] Vertex, byte[] Fragment, int ReflectionSlot, uint[]? Lights = null);

    uint[]? _lightsData;
    (LocalLight[]? Locals, DecalView? Decals, Vector3 Origin, Vector3 Camera, int Maps) _lightsKey;

    /// <summary>The view's clustered lights (<see cref="LightClusters"/>), built once and shared while the lights, origin, camera and shadow maps stay the same.</summary>
    uint[] LightsFor(Lighting lighting, Vector3 origin, Vector3 camera)
    {
        var key = (lighting.Locals, lighting.Decals, origin, camera, _maps.Count);
        if (_lightsData is not null && ReferenceEquals(key.Locals, _lightsKey.Locals) && ReferenceEquals(key.Decals, _lightsKey.Decals) && key.origin == _lightsKey.Origin && key.camera == _lightsKey.Camera && key.Count == _lightsKey.Maps)
            return _lightsData;
        _lightsKey = key;
        return _lightsData = LightClusters.Build(lighting.Locals, origin, camera, l => _maps.Any(m => m.Slot == l.ShadowIndex) ? l.ShadowIndex : -1, Scratch?.RentLights(), lighting.Decals);
    }

    readonly Dictionary<(VkMaterial, bool, bool, ProbeUse), Template> _templates = [];
    RenderView _templateView;
    (bool Planar, int Maps, int Sizes) _templateState;
    bool _hasTemplateView;

    /// <summary>Off: every draw fills all its uniforms itself (to check that sharing changes nothing).</summary>
    internal static bool ShareTemplates = true;

    /// <summary>How many templates were made this frame and how many draws used one already made (for the profiler).</summary>
    internal int TemplatesMade, TemplatesReused;

    Template TemplateFor(VkMaterial material, Shader shader, ReadOnlySpan<Matrix4x4> worlds, ReadOnlySpan<Vector4> values, in RenderView view, bool instanced, bool receiveShadows)
    {
        // A draw's level-of-detail fade is its own (see VkDrawPatch); the rest of the view is shared.
        var shared = view with { LevelFade = default, NoDecals = false };
        var state = (_usePlanar, _maps.Count, _pendingSizes.Count);
        if (!_hasTemplateView || state != _templateState || !shared.Equals(_templateView))
        {
            _templates.Clear();
            (_templateView, _templateState, _hasTemplateView) = (shared, state, true);
        }
        var key = (material, receiveShadows, view.NoDecals, _probe);
        if (ShareTemplates && _templates.TryGetValue(key, out var made))
        {
            TemplatesReused++;
            return made;
        }
        TemplatesMade++;
        return _templates[key] = BuildTemplate(material, shader, worlds, values, view, instanced, receiveShadows);
    }

    Template BuildTemplate(VkMaterial material, Shader shader, ReadOnlySpan<Matrix4x4> worlds, ReadOnlySpan<Vector4> values, in RenderView view, bool instanced, bool receiveShadows)
    {
        var vertex = material.VertexWriter();
        var fragment = material.FragmentWriter();
        void Set(string name, ReadOnlySpan<float> v, int start = 0)
        {
            vertex.Set(name, v, start);
            fragment.Set(name, v, start);
        }
        static ReadOnlySpan<float> V3(Vector3 v) => new[] { v.X, v.Y, v.Z };
        static ReadOnlySpan<float> V4(Vector4 v) => new[] { v.X, v.Y, v.Z, v.W };
        static ReadOnlySpan<float> M4(Matrix4x4 m) => System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new[] { m });

        var world = instanced ? Matrix4x4.Identity : worlds[0];
        var normal = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        var origin = view.Origin;
        var lighting = view.Lighting;
        if (_clipHeight is float clip) Set("uPlanarClip", [1, clip]);
        if (_usePlanar)
        {
            Set("uPlanarOn", [1]);
            Set("uSsrViewProjection", M4(view.ViewProjection));
        }
        Set("uHdr", [view.Hdr ? 1 : 0]);
        Set("uReceiveShadows", [receiveShadows ? 1 : 0]);
        Set("uWetness", [view.Wetness]);
        if (view.NoDecals) Set("uNoDecals", [1]);
        if (view.Clouds is { } cloud)
        {
            Weather(fragment, cloud, receiveShadows ? cloud.ShadowStrength : 0);
        }
        if (receiveShadows && view.Shadow is { } sun && sun.Cascades.Length > 0 && _maps.Any(m => m.Slot == -1))
        {
            int count = Math.Min(4, sun.Cascades.Length);
            Span<float> ends = stackalloc float[4], sizes = stackalloc float[4], biases = stackalloc float[4];
            for (int i = 0; i < count; i++)
            {
                var c = sun.Cascades[i];
                Set("uShadowMatrix", M4(c.LightViewProjection), i);
                ends[i] = c.End;
                sizes[i] = c.TexelWorldSize;
                biases[i] = c.Bias;
            }
            Set("uCascadeEnd", ends);
            Set("uCascadeTexel", sizes);
            Set("uCascadeBias", biases);
            Set("uCascadeCount", [count]);
            Set("uCascadeBlend", [sun.Blend]);
            Set("uShadowFade", [Math.Min(sun.FadeStart,ends[count-1]), ends[count-1]]);
            Set("uShadowOn", [1]);
            Set("uShadowStrength", [sun.Strength]);
            Set("uShadowSoft", [sun.Soft ? 1 : 0]);
            Set("uShadowTexel", [1f / Math.Max(1,sun.Resolution)]);
            Set("uShadowTaps", [sun.Taps]);
            if (sun.Terrain is { Length: > 0 } terrain)
            {
                int height = 0;
                foreach (var level in terrain) height += level.Size;
                Set("uTerrainShadows", [terrain.Length]);
                int row = 0;
                for (int i = 0; i < terrain.Length; i++)
                {
                    var t = terrain[i];
                    Set("uTerrainShadowRect", [t.Min.X, t.Min.Y, 1f/t.Extent.X, 1f/t.Extent.Y], i);
                    Set("uTerrainShadowRange", [t.Low, 1f/t.Range, t.Bias, t.Soft], i);
                    Set("uTerrainShadowGrid", [t.Size, row, 1f/terrain[0].Size, 1f/height], i);
                    row += t.Size;
                }
            }
        }
        Set("uInstanced", [instanced ? 1 : 0]);
        Set("uLevelFade", V4(view.LevelFade));
        Set("uWorld", M4(view.Rebase(world)));
        Set("uViewProjection", M4(view.RelativeVP * VkSceneRenderer.FromOpenGLClip));
        Set("uRenderOrigin", V3(origin));
        if (view.Probes is { } grid && UseGrid(grid, lighting))
        {
            GridBounds(fragment, grid.Data);
            fragment.Set("uProbeBlend", [grid.Strength,grid.Fade]);
            if (!_clipHeight.HasValue && renderer != null && renderer.SupportsProbeDistances(grid.Data) && grid.Data.DistanceTexture() != null)
                fragment.Set("uProbeSees", [1]);
        }
        Set("uNormalMatrix", [normal.M11, normal.M12, normal.M13, normal.M21, normal.M22, normal.M23, normal.M31, normal.M32, normal.M33]);
        Set("uLightDirection", V3(lighting.Direction));
        Set("uLightColor", V3(lighting.Color));
        if (view.AirPaths != null)
        {
            Set("uAirOn", [1]);
            Set("uAirSun", V3(view.AirSun));
            Set("uAirNight", V3(view.AirNight));
            Set("uAirPhase", V4(view.AirPhase));
        }
        Set("uCanopyOn", [view.Canopy != null ? 1 : 0]);
        if (view.Canopy != null) Set("uCanopyRect", V4(view.CanopyRect));
        if (view.LandLight != null)
        {
            Set("uLandBounds", V4(view.LandBounds));
            Set("uLandStrength", [view.LandStrength]);
        }
        if (view.CanopySky != null)
        {
            Set("uCanopySkyBounds", V4(view.CanopySkyBounds));
            Set("uCanopySkyStrength", [view.CanopySkyStrength]);
        }
        Set("uAmbient", V3(lighting.Ambient));
        Set("uAmbientBelow", V3(lighting.AmbientBelow ?? lighting.Ambient * 0.4f));
        if (lighting.AmbientSh is { Length: SkyIrradiance.Count } sh)
        {
            var packed = new float[SkyIrradiance.Count * 3];
            for (var i = 0; i < SkyIrradiance.Count; i++) (packed[i * 3], packed[i * 3 + 1], packed[i * 3 + 2]) = (sh[i].X, sh[i].Y, sh[i].Z);
            Set("uAmbientSh", packed);
            Set("uAmbientShOn", [1]);
        }
        if (view.Fog is { } fog)
        {
            Set("uFogMode", [(float)fog.Mode]);
            Set("uFogColor", V3(fog.Color));
            Set("uFogStart", [fog.Start]);
            Set("uFogEnd", [fog.End]);
            Set("uFogDensity", [fog.Density]);
            Set("uFogExtinction", V3(fog.Extinction));
            Set("uFogSunColor", V3(fog.SunColor));
            Set("uFogSunDirection", V3(fog.SunDirection));
            Set("uFogScaleHeight", [fog.ScaleHeight]);
            Set("uFogFloor", [fog.Floor]);
            if (fog.Falloff is { } falloff) Set("uFogFalloff", falloff);
        }
        Set("uFogBlend", [shader.Blend switch { ShaderBlend.Additive => 1f, ShaderBlend.Multiply => 2f, ShaderBlend.Premultiplied => 3f, _ => 0f }]);
        Set("uCameraPosition", V3(view.CameraPosition));
        Set("uCameraRelative", V3(view.CameraPosition - origin));
        Set("uTime", [view.Time]);
        if (view.Underwater is { } water)
        {
            Set("uUnderwater", [1, water.Level, water.Caustics, 0]);
            Set("uWaterAbsorb", V3(water.Absorption));
        }
        if (shader.Vertex.Length > 0)
        {
            var benders = view.Benders ?? [];
            var count = Math.Min(benders.Length, GrassBender.Most);
            Set("uBenders", [count]);
            for (var i = 0; i < count; i++)
            {
                Set("uBender", [benders[i].Position.X, benders[i].Position.Y, benders[i].Position.Z, benders[i].Radius], i);
                Set("uBenderPush", [benders[i].Strength], i);
            }
            var w = view.Wind ?? new WindView(new Vector3(0, 0, -1), 0, 0, 0);
            Set("uWindDirection", V3(w.Direction));
            Set("uWind", [w.Strength, w.Speed, w.Gustiness, 0]);
        }
        var suns = lighting.Suns;
        var sunCount = Math.Min(suns.Length, Shaders.MaxExtraSuns);
        Set("uSunCount", [sunCount]);
        for (var i = 0; i < sunCount; i++)
        {
            Set("uSunDirection", V3(suns[i].Direction), i);
            Set("uSunColor", V3(suns[i].Color), i);
        }
        var clustered = material.HasLights ? LightsFor(lighting, origin, view.CameraPosition) : null;
        if (receiveShadows || DebugViews.Current == DebugView.LinearDepth) Set("uCameraForward", V3(RenderView.ForwardOf(view.ViewProjection)));
        if (DebugViews.Current == DebugView.GeometryLod) Set("uGeometryLevel", [view.DebugLevel]);
        Set("uDebugView", [(float)DebugViews.Current + (DebugViews.Current == DebugView.Lit ? 0 : DebugViews.Slide * .49f)]);
        Set("uSkyTop", V3(lighting.SkyTop));
        Set("uSkyHorizon", V3(lighting.SkyHorizon));
        Set("uSkyGround", V3(lighting.SkyGround));
        var properties = shader.Properties;
        for (var i = 0; i < properties.Count; i++)
        {
            var value = i < values.Length ? values[i] : properties[i].Default;
            if (properties[i].Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle) Set("p_" + properties[i].Name, [value.X]);
            else Set("p_" + properties[i].Name, V4(value));
        }

        if (LastReflections(view) is { } traced && !_usePlanar)
        {
            Set("uSsrViewProjection", M4(traced));
            Set("uSsrPreviousViewProjection", M4(traced));
            Set("uSsr", [Math.Clamp(view.Reflections, 0, 1)]);
            Set("uSsrDistance", [_reflectionDistance]);
            var forward = RenderView.ForwardOf(view.ViewProjection);
            Set("uCameraForward", [forward.X, forward.Y, forward.Z]);
        }
        if (LastScreenLight(view) is { } close)
        {
            Set("uSsOn", [close.Bounce, close.Contact, 1]);
            Set("uSsPrevious", M4(close.Previous));
        }
        int slot = shader.UsesReflections ? ReflectionUniforms(fragment, origin) : 0;
        return new Template(vertex.Data, fragment.Data, slot, clustered);
    }

    /// <summary>A surface's colour: its "Color" property, else its first colour property, else grey; colour properties are written as shown (sRGB), so made linear.</summary>
    internal static Vector3 AlbedoOf(Shader shader, ReadOnlySpan<Vector4> values)
    {
        var properties = shader.Properties;
        var index = -1;
        for (var i = 0; i < properties.Count && i < values.Length; i++)
        {
            if (properties[i].Kind != ShaderPropertyKind.Color) continue;
            if (properties[i].Name == "Color") { index = i; break; }
            if (index < 0) index = i;
        }
        if (index < 0) return new Vector3(0.6f);
        var v = values[index];
        return Atmosphere.Linear(new Vector3(v.X, v.Y, v.Z));
    }

    // Near() returns reusable instance arrays. Snapshot only the live prefix
    // before the next light or the main camera repopulates them.
    VkBlocker[] Snapshot(ReadOnlySpan<ShadowCaster> casters)
    {
        var result = new List<VkBlocker>(casters.Length);
        var copying = new List<(Matrix4x4[] From, Matrix4x4[] To, int Count)>();
        foreach (var c in casters)
        {
            Matrix4x4[] worlds;
            if (c.Instances is { } copies)
            {
                if (c.InstanceCount == 0) continue;
                worlds = Scratch?.Rent(c.InstanceCount) ?? GC.AllocateUninitializedArray<Matrix4x4>(c.InstanceCount);
                copying.Add((copies, worlds, c.InstanceCount));
            }
            else worlds = [c.World];
            var card = c.Card is { } from && MaterialImage(from.Views) is { } views && MaterialImage(from.Shape) is { } shape ? new VkSunCard(views, shape, from.Grid, from.Middle) : null;
            result.Add(new(c.Mesh, worlds, MaterialImage(c.Mask), c.Faces, card) { Count = c.Instances is null ? 1 : c.InstanceCount });
        }
        if (copying.Sum(c => (long)c.Count) > 4096) Parallel.ForEach(copying, c => c.From.AsSpan(0, c.Count).CopyTo(c.To));
        else foreach (var (from, to, count) in copying) from.AsSpan(0, count).CopyTo(to);
        return result.ToArray();
    }

    public bool HoldsSunShadow(int face, long stamp) => renderer?.HoldsShadow(-1, face, stamp) == true;

    public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters)
    {
        _maps.RemoveAll(m => m.Slot == -1);
        if (shadow.Cascades.Length == 0) return;
        _maps.Add(new(-1, Math.Max(1, shadow.Resolution), shadow.Cascades.Take(4).Select(c => c.LightViewProjection).ToArray(), Snapshot(casters), default, shadow.Terrain, shadow.Cascades.Take(4).Select(c => c.Slice).ToArray()) { Stamps = shadow.Stamps });
    }

    public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters)
    {
        _maps.RemoveAll(m => m.Slot >= 0);
        var x = Vector3.UnitX;
        var y = Vector3.UnitY;
        var z = Vector3.UnitZ;
        (Vector3 Look, Vector3 Up)[] faces = [(x,-y),(-x,-y),(y,z),(-y,-z),(z,-y),(-z,-y)];
        for (int i = 0; i < Math.Min(4, positions.Length); i++)
        {
            if (ranges[i] <= .02f) continue;
            var p = positions[i];
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI/2, 1, .02f, ranges[i]);
            var matrices = faces.Select(f => Matrix4x4.CreateLookAt(p, p + f.Look, f.Up) * projection).ToArray();
            _maps.Add(new(i, Math.Max(1, resolutions[i]), matrices, Snapshot(casters[i]), new Vector4(p, ranges[i])));
        }
    }

    VkInk? _ink;

    /// <summary>
    /// Ink lines (GlGraphics.DrawOutlines): every solid surface with its ink packed as the OpenGL renderer packs it (colour, strength × 0.49 + 0.5 when lines thin
    /// with distance; width / 16, crease cosine, sensitivity × 0.49 + 0.5 for inner lines, id).
    /// </summary>
    public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects)
    {
        if (objects.Length == 0 || _capture is not null) return;
        var surfaces = new List<VkInkSurface>(objects.Length);
        var maxWidth = 0f;
        foreach (var o in objects)
        {
            if (o.Mesh.Indices.Count == 0) continue;
            if (o.Strength > 0) maxWidth = MathF.Max(maxWidth, o.Width);
            surfaces.Add(new VkInkSurface(o.Mesh, view.Rebase(o.World),
                new Vector4(o.Color.X, o.Color.Y, o.Color.Z, o.Strength * 0.49f + (o.ThinWithDistance ? 0.5f : 0)),
                new Vector4(Math.Clamp(o.Width / 16, 0, 1), MathF.Cos(float.DegreesToRadians(o.CreaseAngle)) * 0.5f + 0.5f,
                    o.DepthSensitivity * 0.49f + (o.InnerLines ? 0.5f : 0), o.Id / 255f)));
        }
        _ink = new VkInk(surfaces, view.RelativeVP, view.Origin, view.CameraPosition, RenderView.ForwardOf(view.ViewProjection),
            Math.Clamp((int)MathF.Ceiling(maxWidth * 0.5f + 1), 1, 8), view.Hdr);
    }
    public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids)
    {
        _hdr = true;
        _post = settings;
        _fog = FogFor(settings, view);
        _temporal = TemporalFor(settings, view);
        _screens = ScreenPassesFor(settings, view);
        _sheets = SheetsFor(view);
        _closeLight = CloseLightFor(settings, view);
        // Ambient occlusion (GlGraphics.PostProcess, step 3): on the main view, where there are solid surfaces to darken.
        _occlusion = _capture == null && renderer is not null && settings.AmbientOcclusion > 0 && (_materials.Any(d => d.Material.Shader.Blend == ShaderBlend.Opaque) || _sheets.Count > 0 || solids.Length > 0) && Matrix4x4.Invert(view.ViewProjection, out var inverse)
            ? new VkOcclusion(Host.Graphics.RenderShaders.PostOcclusionFragment, Host.Graphics.RenderShaders.PostBlurFragment, view.ViewProjection, inverse, view.CameraPosition,
                RenderView.ForwardOf(view.ViewProjection), settings.AmbientOcclusionRadius, settings.AmbientOcclusion, settings.HorizonSampling)
            : null;
        _cavity = _capture == null && settings.HasCavity && Matrix4x4.Invert(view.ViewProjection, out var cavityInverse)
            ? new VkCavity(cavityInverse, view.CameraPosition, RenderView.ForwardOf(view.ViewProjection), settings.CavityRidge, settings.CavityValley, settings.CavityWidth, settings.CavityDistance)
            : null;
        _shafts = ShaftsFor(settings, view);
        _reflectionCapture = ReflectionCaptureFor(settings, view);
        // Depth of field (GlGraphics.PostProcess, step 1c): a focus range, or a physical lens's.
        _focus = _capture == null && renderer is not null && settings.BlurSize > 0 && Matrix4x4.Invert(view.ViewProjection, out var focusInverse)
            ? new VkDepthOfField(Host.Graphics.RenderShaders.DofPrepFragment, Host.Graphics.RenderShaders.DofGatherFragment, Host.Graphics.RenderShaders.DofFragment,
                focusInverse, view.CameraPosition, RenderView.ForwardOf(view.ViewProjection), settings.FocusDistance, settings.FocusRange, settings.BlurSize,
                settings.Lens is { DepthOfField: true } lens ? new Vector3(lens.FocalLengthMm / 1000f, lens.Aperture, lens.SensorHeightMm / 1000f) : new Vector3(0, 1, 1),
                settings.Lens is { DepthOfField: true, Blades: >= 3 } blades ? new Vector2(blades.Blades, float.DegreesToRadians(blades.BladeRotation)) : Vector2.Zero)
            { Bokeh = (Host.Graphics.RenderShaders.BokehVertex, Host.Graphics.RenderShaders.BokehFragment) }
            : null;
        _flares = FlaresFor(settings, view);
        _distortions = DistortionsFor(settings, view);
        _motionBlur = MotionBlurFor(settings, view);
    }

    VkFlares? _flares;
    VkDistortions? _distortions;
    VkMotionBlur? _motionBlur;

    // This frame's number for the view's object motion (one context a frame), and the objects that moved, with the view each was drawn with.
    readonly long _motionFrame = objects is null ? 0 : ++objects.Frame;
    readonly List<(VkMotionDraw Draw, Matrix4x4 ViewProjection)> _moved = [];
    Matrix4x4? _temporalView;

    /// <summary>
    /// An object drawn this frame: when it was also drawn last frame, somewhere else, its motion is kept for the temporal resolve (only draws with the main
    /// view's camera count: a probe's or a mirror's are passed over in <see cref="Frame"/>).
    /// </summary>
    public void DrawMotion(object key, Mesh mesh, Matrix4x4 world, in RenderView view)
    {
        if (objects is null || _capture != null) return;
        var had = objects.Last.TryGetValue(key, out var last);
        objects.Last[key] = (world, _motionFrame,mesh,mesh.Version);
        if (!had || last.Frame != _motionFrame - 1 || last.Mesh!=mesh) return;
        bool posed=mesh.IsSkinned && last.Version!=mesh.Version;
        if (!posed && last.World==world) return;
        var now = view.Rebase(world);
        _moved.Add((new VkMotionDraw(mesh, now, view.Rebase(last.World) - now)
            { PreviousPose=posed ? last.Version : -1 }, view.RelativeVP));
    }

    public void DrawCrowdMotion(AnimatedCrowd crowd,Mesh mesh,ReadOnlySpan<Matrix4x4> worlds,in RenderView view)
    {
        if (objects==null || _capture!=null) return;
        // Reuse staging storage across batches and frames. The recorded draw owns
        // its final compact array until Vulkan has consumed the frame.
        int count=0;
        int previous=-1;
        foreach (var world in worlds)
        {
            if (crowd.MotionKey(world,mesh) is not { } key) continue;
            bool had=objects.Last.TryGetValue(key,out var last);
            objects.Last[key]=(world,_motionFrame,mesh,mesh.Version);
            if (!had || last.Frame!=_motionFrame-1 || last.Mesh!=mesh) continue;
            if (mesh.IsSkinned && last.Version!=mesh.Version) previous=last.Version;
            else if (world==last.World) continue;
            if (count==objects.CrowdScratch.Length)
                Array.Resize(ref objects.CrowdScratch,Math.Max(8,count*2));
            objects.CrowdScratch[count++]=new(view.Rebase(world),view.Rebase(last.World));
        }
        if (count>0)
            _moved.Add((new VkMotionDraw(mesh,default,default) { Instances=objects.CrowdScratch[..count],PreviousPose=previous },view.RelativeVP));
    }

    VkMotion? MotionFor()
    {
        if (objects is null) return null;
        // Objects not drawn for a while are forgotten (one coming back has no last frame to move from).
        if (_motionFrame % 120 == 0)
            foreach (var key in objects.Last.Where(o => o.Value.Frame < _motionFrame - 2).Select(o => o.Key).ToList()) objects.Last.Remove(key);
        if (_temporalView is not { } vp || _moved.Count == 0) return null;
        var draws = _moved.Where(m => m.ViewProjection == vp).Select(m => m.Draw).ToList();
        return draws.Count > 0 ? new VkMotion(draws, vp) : null;
    }

    /// <summary>The bent air in view, on the picture. Null when there is none.</summary>
    VkDistortions? DistortionsFor(PostSettings settings, in RenderView view)
    {
        if (settings.Distortions.Length == 0 || _capture != null) return null;
        var (places, looks, ripples) = (new List<Vector4>(), new List<Vector4>(), new List<Vector4>());
        var vp = view.RelativeVP;
        var aspect = Width / (float)Math.Max(Height, 1);
        foreach (var air in settings.Distortions)
        {
            if (places.Count == Distortion.Most) break;
            var relative = air.Middle - view.Origin;
            var toCamera = view.CameraPosition - air.Middle;
            var distance = toCamera.Length();
            var clip = Vector4.Transform(new Vector4(relative, 1), vp);
            if (clip.W <= .05f || distance < 1e-3f) continue;
            toCamera /= distance;
            var ndc = new Vector2(clip.X, clip.Y) / clip.W;
            // How long a metre is on the picture there, in picture heights.
            var side = Vector3.Normalize(Vector3.Cross(toCamera, MathF.Abs(toCamera.Y) < .99f ? Vector3.UnitY : Vector3.UnitX));
            var beside = Vector4.Transform(new Vector4(relative + side * .1f, 1), vp);
            if (beside.W <= .05f) continue;
            var metre = ((new Vector2(beside.X, beside.Y) / beside.W - ndc) * new Vector2(aspect, 1)).Length() * .5f / .1f;
            // From above, a column is as high as it is wide.
            var up = MathF.Abs(toCamera.Y);
            var high = air.HalfHeight * MathF.Sqrt(MathF.Max(1 - up * up, 0)) + air.HalfWidth * up;
            var size = new Vector2(air.HalfWidth, high) * metre;
            if (MathF.Abs(ndc.X) - size.X * 2 / aspect > 1 || MathF.Abs(ndc.Y) - size.Y * 2 > 1) continue;
            var inside = Math.Clamp((distance - .2f) / MathF.Max(air.HalfWidth, .3f), 0, 1);         // fading as the camera goes into it
            var near = Vector4.Transform(new Vector4(relative + toCamera * MathF.Min(air.HalfWidth * .5f, distance * .5f), 1), vp);
            places.Add(new Vector4(ndc.X * .5f + .5f, .5f - ndc.Y * .5f, MathF.Max(size.X, 1e-4f), MathF.Max(size.Y, 1e-4f)));
            looks.Add(new Vector4((int)air.Kind, air.Strength * inside, air.Phase % 1000, near.W > 0 ? near.Z / near.W * .5f + .5f : 0));
            ripples.Add(new Vector4(MathF.Max(air.Ripples * metre, 1e-4f), 0, 0, 0));
        }
        return places.Count == 0 ? null : new VkDistortions([.. places], [.. looks], [.. ripples]);
    }

    /// <summary>
    /// The flaring lights in view (GlGraphics.RenderFlares): a sun's disc and how big it is on the picture, or a lamp's place, the light it sends into the lens over its
    /// reach, and the depth of its bulb's near side (to see how much of it is hidden). Null when none is.
    /// </summary>
    VkFlares? FlaresFor(PostSettings settings, in RenderView view)
    {
        if (settings.Flares.Length == 0 || _capture != null || renderer is null) return null;
        var sources = new List<Vector4>();
        var lamps = new List<Vector4>();
        var places = new List<Vector4>();
        var parts = new List<Vector4>();
        var vp = view.RelativeVP;
        foreach (var flare in settings.Flares)
        {
            if (sources.Count == LensEffects.MaxFlares) break;
            Vector2 ndc;
            float radius;
            Vector4 source, lamp;
            if (flare.Directional)
            {
                var clip = Vector4.Transform(new Vector4(flare.Vector, 0), vp);
                if (clip.W <= 1e-4f) continue;                   // behind the camera
                ndc = new Vector2(clip.X, clip.Y) / clip.W;
                // The disc's radius on the picture: the direction turned by its angular radius, projected too.
                var side = Vector3.Normalize(Vector3.Cross(flare.Vector, MathF.Abs(flare.Vector.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX));
                var edge = Vector4.Transform(new Vector4(flare.Vector * MathF.Cos(flare.Radius) + side * MathF.Sin(flare.Radius), 0), vp);
                radius = edge.W > 1e-4f ? Vector2.Distance(new Vector2(edge.X, edge.Y) / edge.W, ndc) * 0.5f : 0.01f;
                source = new Vector4(ndc * 0.5f + new Vector2(0.5f), Math.Clamp(radius * 1.15f, 0.5f / height, 0.2f), 0);
                lamp = Vector4.Zero;
            }
            else
            {
                var relative = flare.Vector - view.Origin;
                var clip = Vector4.Transform(new Vector4(relative, 1), vp);
                if (clip.W <= 0.05f) continue;
                ndc = new Vector2(clip.X, clip.Y) / clip.W;
                var toCamera = view.CameraPosition - flare.Vector;
                var distance = toCamera.Length();
                if (distance < 1e-3f) continue;
                var near = Vector4.Transform(new Vector4(relative + toCamera / distance * MathF.Min(flare.Radius * 2 + 0.05f, distance * 0.5f), 1), vp);
                var side = Vector3.Normalize(Vector3.Cross(toCamera, MathF.Abs(toCamera.Y) < 0.99f * distance ? Vector3.UnitY : Vector3.UnitX));
                var edge = Vector4.Transform(new Vector4(relative + side * flare.Radius, 1), vp);
                radius = edge.W > 0 ? Vector2.Distance(new Vector2(edge.X, edge.Y) / edge.W, ndc) * 0.5f : 0.002f;
                source = new Vector4(ndc * 0.5f + new Vector2(0.5f), Math.Clamp(radius, 1.5f / height, 0.1f), 1);
                // A lamp's light into the lens falls with distance across its reach, as its light on things does.
                var fade = 1 / (1 + distance * distance / (flare.Range * flare.Range));
                lamp = new Vector4(flare.Color * (0.00025f * fade), near.W > 0 ? near.Z / near.W * 0.5f + 0.5f : 0);
            }
            if (MathF.Abs(ndc.X) > 1.5f || MathF.Abs(ndc.Y) > 1.5f) continue;     // well outside the picture
            sources.Add(source);
            lamps.Add(lamp);
            places.Add(new Vector4(ndc, 0, 0));
            parts.Add(new Vector4(flare.Ghosts, flare.Halo, flare.Starburst, flare.Veil) * flare.Strength);
        }
        if (sources.Count == 0) return null;
        var ghosts = LensEffects.Ghosts;
        var blades = settings.Lens is { } lens ? lens.Blades : 6;          // an ordinary camera: the hexagons most lenses make
        return new VkFlares(Host.Graphics.RenderShaders.FlareSourceFragment, Host.Graphics.RenderShaders.FlareFragment, [.. sources], [.. lamps], [.. places], [.. parts],
            ghosts.Select(g => new Vector4(g.Along, g.Size, g.Brightness, 0)).ToArray(), ghosts.Select(g => g.Tint).ToArray(),
            blades, float.DegreesToRadians(settings.Lens?.BladeRotation ?? 0), LensEffects.StarburstPoints(blades),
            // Closed down, the blades' edges diffract more of the light into longer spikes.
            0.25f * Math.Clamp((settings.Lens?.Aperture ?? 8) / 8f, 0.4f, 2.5f));
    }

    /// <summary>
    /// Motion blur (GlGraphics.RenderMotionBlur): last frame's view of this view, moved to this frame's origin, and the share of the motion the shutter saw. None on
    /// a first frame or after a pause; the view is kept for the next frame either way.
    /// </summary>
    VkMotionBlur? MotionBlurFor(PostSettings settings, in RenderView view)
    {
        if (motion is null || _capture != null || renderer is null) return null;
        if (settings.Lens is not { MotionBlur: true })
        {
            motion.Has = false;
            return null;
        }
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var seconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(motion.At, now).TotalSeconds;
        var (had, previous, previousOrigin) = (motion.Has, motion.ViewProjection, motion.Origin);
        (motion.Has, motion.ViewProjection, motion.Origin, motion.At) = (true, view.RelativeVP, view.Origin, now);
        var share = LensEffects.MotionBlurShare(settings.Lens.ShutterSeconds, seconds);
        if (!had || seconds > 0.25f || share <= 0 || !Matrix4x4.Invert(view.RelativeVP, out var inverse)) return null;
        // Last frame's view, for positions relative to this frame's origin (the origin moves in whole steps, so this is exact).
        var before = Matrix4x4.CreateTranslation(view.Origin - previousOrigin) * previous;
        return new VkMotionBlur(Host.Graphics.RenderShaders.MotionBlurFragment, inverse, before, share);
    }

    VkDepthOfField? _focus;

    VkSsrCapture? _reflectionCapture;

    VkOcclusion? _occlusion;
    VkCavity? _cavity;
    VkShafts? _shafts;

    /// <summary>Sunbeams (GlGraphics.RenderShafts): none when the sun is behind the camera, below the horizon or far off the picture; fading towards those.</summary>
    VkShafts? ShaftsFor(PostSettings settings, in RenderView view)
    {
        if (_capture != null || renderer is null || settings.ShaftIntensity <= 0) return null;
        var sun = -Vector3.Normalize(view.Lighting.Direction);
        if (sun.Y < -0.05f) return null;
        var clip = Vector4.Transform(new Vector4(sun, 0), view.RelativeVP);
        if (clip.W <= 1e-4f) return null;
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        var off = MathF.Max(MathF.Abs(ndc.X), MathF.Abs(ndc.Y));
        var facing = (1 - Math.Clamp((off - 1) / 0.8f, 0, 1)) * Math.Clamp((sun.Y + 0.05f) / 0.1f, 0, 1);
        if (facing <= 0) return null;
        var color = new Vector3(settings.ShaftTint.X, settings.ShaftTint.Y, settings.ShaftTint.Z) * settings.ShaftIntensity * facing;
        return new VkShafts(Host.Graphics.RenderShaders.ShaftFragment, ndc * 0.5f + new Vector2(0.5f), width / (float)height, Math.Clamp(settings.ShaftLength, 0, 1), color);
    }

    VkScreenLight? _closeLight;
    bool _readsCloseLight;

    /// <summary>
    /// Last frame's close-range light for this frame's main view (GlGraphics.SetScreenLightUniforms): how much bounce and contact shadow to take, and last frame's
    /// view moved to this frame's render origin. Null where it may not be read: too old, another size, a mirror or probe, or too far from where it was made.
    /// </summary>
    (float Bounce, float Contact, Matrix4x4 Previous)? LastScreenLight(in RenderView view)
    {
        if (screenLight is not { Valid: true } s || _capture != null || _clipHeight.HasValue || _cubeFace) return null;
        if (Environment.TickCount64 - s.MadeAt > 250 || s.Width != width || s.Height != height) return null;
        if (Vector3.Distance(s.Eye + s.Origin, view.CameraPosition) > 2 || Vector3.Dot(s.Forward, RenderView.ForwardOf(view.ViewProjection)) < 0.9f) return null;
        _readsCloseLight = true;
        return (s.Bounce, s.Contact, Matrix4x4.CreateTranslation(view.Origin - s.Origin) * s.RelativeViewProjection);
    }

    /// <summary>This frame's close-range light pass (GlGraphics.RenderScreenLight), with the uniforms it sets; the state is moved on for the next frame.</summary>
    VkScreenLight? CloseLightFor(PostSettings settings, in RenderView view)
    {
        if (screenLight is not { } s || _capture != null || renderer is null) return null;
        if (settings.ScreenBounce <= 0 && settings.ContactShadows <= 0 && !(settings.IndirectOcclusion && settings.AmbientOcclusion > 0)) { s.Valid = false; return null; }
        s.Frame++;
        var viewProjection = view.RelativeVP;
        Matrix4x4.Invert(viewProjection, out var inverse);
        var eye = view.CameraPosition - view.Origin;
        var forward = RenderView.ForwardOf(view.ViewProjection);
        var frame = (float)(s.Frame % 4096);
        var usable = s.Valid && s.Bounce > 0 && s.Width == width && s.Height == height
            && Environment.TickCount64 - s.MadeAt <= 250 && Vector3.Dot(s.Forward, forward) >= 0.9f
            && Vector3.Distance(s.Eye + s.Origin, view.CameraPosition) < 2;
        var previous = usable ? Matrix4x4.CreateTranslation(view.Origin - s.Origin) * s.RelativeViewProjection : viewProjection;
        var toSun = -Vector3.Normalize(view.Lighting.Direction);
        var (length, radius) = (settings.ContactLength, settings.ScreenBounceRadius);
        var (w, h) = (width, height);
        static float[] M(Matrix4x4 m) => System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in m)).ToArray();
        var light = new VkScreenLight(
            Host.Graphics.RenderShaders.ScreenLightContactSource,
            settings.ScreenBounce > 0 ? Host.Graphics.RenderShaders.ScreenLightGiSource : null,
            f =>
            {
                f.Set("uViewProjection", M(viewProjection));
                f.Set("uInverse", M(inverse));
                f.Set("uCameraRelative", [eye.X, eye.Y, eye.Z]);
                f.Set("uForward", [forward.X, forward.Y, forward.Z]);
                f.Set("uFullTexel", [1f / w, 1f / h]);
                f.Set("uFrame", [frame]);
            },
            f =>
            {
                f.Set("uToSun", [toSun.X, toSun.Y, toSun.Z]);
                f.Set("uLength", [settings.ContactShadows > 0 ? length : 0]);
            },
            f =>
            {
                f.Set("uPrevious", M(previous));
                f.Set("uHistoryOn", [usable ? 1 : 0]);
                f.Set("uRadius", [radius]);
            });
        (s.RelativeViewProjection, s.Origin, s.Eye, s.Forward, s.Width, s.Height) = (viewProjection, view.Origin, eye, forward, width, height);
        (s.Bounce, s.Contact, s.MadeAt, s.Valid) = (settings.ScreenBounce, Math.Clamp(settings.ContactShadows, 0, 1), Environment.TickCount64, true);
        return light;
    }

    IReadOnlyList<VkMaterialDraw> _sheets = [];

    /// <summary>See-through water's surfaces, for the scene's depth (as GlGraphics.CopyDepth adds them to its copy).</summary>
    IReadOnlyList<VkMaterialDraw> SheetsFor(in RenderView view)
    {
        if (renderer is null || _capture != null || view.Sheets is not { Length: > 0 } sheets) return [];
        var material = renderer.SheetMaterial;
        var vp = view.RelativeVP * VkSceneRenderer.FromOpenGLClip;
        var draws = new List<VkMaterialDraw>();
        foreach (var sheet in sheets)
        {
            if (sheet.Mesh.Indices.Count == 0) continue;
            var v = material.VertexWriter();
            var world = view.Rebase(sheet.World);
            v.Set("uWorld", System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in world)));
            v.Set("uViewProjection", System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in vp)));
            draws.Add(new VkMaterialDraw(material, sheet.Mesh, v.Data, null, null, []));
        }
        return draws;
    }

    IReadOnlyList<VkScreenPass> _screens = [];

    /// <summary>The camera's screen shaders, with the uniforms and images the OpenGL renderer gives them (GlGraphics.RunScreenShaders).</summary>
    IReadOnlyList<VkScreenPass> ScreenPassesFor(PostSettings settings, in RenderView view)
    {
        if (renderer is null || _capture != null || !settings.ScreenShaders.Any()) return [];
        Matrix4x4.Invert(view.RelativeVP, out var inverse);
        var cameraRelative = view.CameraPosition - view.Origin;
        var forward = RenderView.ForwardOf(view.ViewProjection);
        var passes = new List<VkScreenPass>();
        foreach (var pass in settings.ScreenShaders)
        {
            if (renderer.ScreenMaterial(pass.Shader) is not { } material) continue;
            var f = material.FragmentWriter();
            f.Set("uHasDepth", [1]);
            f.Set("uScreenSize", [width, height]);
            f.Set("uTime", [view.Time]);
            f.Set("uInverseViewProjection", System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in inverse)));
            if (settings.Bend is { } bend)
            {
                f.Set("uLensBend", bend.BendUniform(Width / (float)Math.Max(Height, 1)));
                f.Set("uLensShape", bend.ShapeUniform);
            }
            f.Set("uCameraRelative", [cameraRelative.X, cameraRelative.Y, cameraRelative.Z]);
            f.Set("uOrigin", [view.Origin.X, view.Origin.Y, view.Origin.Z]);
            f.Set("uForward", [forward.X, forward.Y, forward.Z]);
            var properties = pass.Shader.Properties;
            for (var i = 0; i < properties.Count; i++)
            {
                var value = i < pass.Values.Length ? pass.Values[i] : properties[i].Default;
                if (properties[i].Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle) f.Set("p_" + properties[i].Name, [value.X]);
                else f.Set("p_" + properties[i].Name, [value.X, value.Y, value.Z, value.W]);
            }
            var slots = material.Samplers;
            var pictures = new VkTextureSource?[slots.Count];
            for (var i = 0; i < slots.Count; i++)
            {
                var property = slots[i].Property;
                if (property < 0) continue;
                var path = property < pass.Textures.Length ? pass.Textures[property] : null;
                var image = string.IsNullOrEmpty(path) ? null : Textures.Load(path);
                pictures[i] = new VkTextureSource(image, properties[property].Fallback ?? Vector4.One);
            }
            passes.Add(new VkScreenPass(material, f.Data, pictures));
        }
        return passes;
    }

    VkTemporal? _temporal;

    /// <summary>The scene's sub-pixel jitter for temporal anti-aliasing (the main view only: mirrors and captures are drawn steady).</summary>
    public Vector2 TemporalJitter(Guid camera) => _capture == null && temporal != null ? temporal.Next(camera) : Vector2.Zero;

    /// <summary>
    /// This frame's temporal resolve, as the OpenGL renderer decides and sets it up (GlGraphics.ResolveTemporal): only when TAA is on and the scene was jittered for it,
    /// with last frame's view moved to this frame's render origin, and history kept only while the camera moves smoothly.
    /// </summary>
    VkTemporal? TemporalFor(PostSettings settings, in RenderView view)
    {
        if (temporal is not { Requested: true } h || settings.Antialiasing != Antialiasing.TAA || !Matrix4x4.Invert(view.RelativeVP, out var inverse)) return null;
        var now = Environment.TickCount64;
        var reuse = h.Accept(view.RelativeVP, view.CameraPosition, now);
        Profiler.Counter("Vulkan: TAA history kept", reuse ? 1 : 0);
        var previous = Matrix4x4.CreateTranslation(view.Origin - h.Origin) * h.VP;
        var delta = h.Jitter - h.LastJitter;
        _temporalView = view.RelativeVP;
        var result = new VkTemporal(inverse, previous, new Vector2(delta.X / width, delta.Y / height), new Vector2(h.Jitter.X / width, h.Jitter.Y / height), reuse);
        h.LastJitter = h.Jitter;
        h.VP = view.RelativeVP;
        h.Origin = view.Origin;
        h.Eye = view.CameraPosition;
        h.Time = now;
        h.Valid = h.Drawn = true;
        return result;
    }
    /// <summary>The scene's reflection settings, for its surfaces (they trace against last frame's kept surfaces and light: see LastReflections).</summary>
    public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) =>
        _reflectionDistance = settings.ReflectionDistance;

    float _reflectionDistance;
    bool _readsReflections;

    /// <summary>Last frame's view for this frame's reflecting surfaces, or null where they may not trace (a mirror or probe view, none kept, too old, another size).</summary>
    Matrix4x4? LastReflections(in RenderView view)
    {
        if (reflections is not { Valid: true } r || _capture != null || _clipHeight.HasValue || _cubeFace || view.Reflections <= 0) return null;
        if (Environment.TickCount64 - r.At > 250 || r.Width != width || r.Height != height) return null;
        _readsReflections = true;
        return r.ViewProjection;
    }

    /// <summary>This frame kept for the next frame's reflections (GlGraphics keeps them where Reflections is above 0).</summary>
    VkSsrCapture? ReflectionCaptureFor(PostSettings settings, in RenderView view)
    {
        if (reflections is not { } r || _capture != null || renderer is null) return null;
        if (settings.Reflections <= 0 || !Matrix4x4.Invert(view.ViewProjection, out var inverse)) { r.Valid = false; return null; }
        (r.ViewProjection, r.Width, r.Height, r.At, r.Valid) = (view.ViewProjection, width, height, Environment.TickCount64, true);
        return new VkSsrCapture(inverse, view.CameraPosition, RenderView.ForwardOf(view.ViewProjection));
    }

    readonly List<VkParticleDraw> _particles = [];

    /// <summary>
    /// A particle system's particles, drawn with the OpenGL renderer's particle shaders and the uniforms it sets (GlGraphics.DrawParticles). Systems simulated on the
    /// graphics card go to <see cref="DrawGpuParticles"/>.
    /// </summary>
    public void DrawParticles(ParticleBatch batch, in RenderView view)
    {
        if (_capture != null) { _capture.DrawParticles(batch, view); return; }
        if (renderer is null || batch.Count == 0) return;
        _viewProjection ??= view.ViewProjection;
        if (_viewProjection != view.ViewProjection) return;
        if (batch.Gpu is { } work) { DrawGpuParticles(batch, work, view); return; }
        var material = renderer.ParticleMaterial(batch.Blend == ParticleBlend.Additive, Host.Graphics.RenderShaders.ParticleVertex, Host.Graphics.RenderShaders.ParticleFragment);
        var texture = string.IsNullOrEmpty(batch.Texture) ? null : Textures.Load(batch.Texture);
        var sprite = texture is not null ? (texture.HasAlpha ? 3f : 4f) : batch.Sprite switch { ParticleSprite.Soft => 0f, ParticleSprite.Circle => 1f, _ => 2f };
        var vertex = material.VertexWriter();
        var fragment = material.FragmentWriter();
        void Set(string name, ReadOnlySpan<float> v)
        {
            vertex.Set(name, v);
            fragment.Set(name, v);
        }
        var vp = view.RelativeVP * VkSceneRenderer.FromOpenGLClip;
        Set("uViewProjection", System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in vp)));
        Set("uRenderOrigin", [view.Origin.X, view.Origin.Y, view.Origin.Z]);
        Set("uRight", [batch.Right.X, batch.Right.Y, batch.Right.Z]);
        Set("uUp", [batch.Up.X, batch.Up.Y, batch.Up.Z]);
        Set("uCamera", [view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z]);
        Set("uStretch", [batch.Stretch]);
        Set("uStretched", [batch.Facing == ParticleFacing.Stretched ? 1 : 0]);
        Set("uGrid", [batch.Columns, batch.Rows]);
        Set("uSprite", [sprite]);
        Set("uHdr", [view.Hdr ? 1 : 0]);
        Set("uIntensity", [batch.Intensity]);
        var pictures = new VkTextureSource?[material.Samplers.Count];
        for (var i = 0; i < pictures.Length; i++)
            if (material.Samplers[i].Sampler.Name == "uTexture") pictures[i] = new VkTextureSource(texture, Vector4.One);
        _particles.Add(new VkParticleDraw(material, vertex.Data, fragment.Data, batch.Instances.AsSpan(0, batch.Count).ToArray(), pictures));
    }

    // Each GPU system's colour and size over life, 64 steps of each (a 64 × 2 float picture, made again only when they change).
    /// <summary>A line or trail, through the particles' pipeline (its pieces are the same size) with shaders of its own.</summary>
    public void DrawRibbon(RibbonBatch batch, in RenderView view)
    {
        if (_capture != null) { _capture.DrawRibbon(batch, view); return; }
        if (renderer is null || batch.Pieces.Length == 0) return;
        _viewProjection ??= view.ViewProjection;
        if (_viewProjection != view.ViewProjection) return;
        var material = renderer.ParticleMaterial(batch.Blend == ParticleBlend.Additive, Host.Graphics.RenderShaders.RibbonVertex, Host.Graphics.RenderShaders.RibbonFragment);
        var texture = batch.Texture is { } path ? Textures.Load(path) : null;
        var vertex = material.VertexWriter();
        var fragment = material.FragmentWriter();
        var vp = view.RelativeVP * VkSceneRenderer.FromOpenGLClip;
        vertex.Set("uViewProjection", System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in vp)));
        vertex.Set("uRenderOrigin", [view.Origin.X, view.Origin.Y, view.Origin.Z]);
        fragment.Set("uPictured", [texture is null ? 0 : texture.HasAlpha || batch.Blend == ParticleBlend.Alpha ? 1 : 2]);
        fragment.Set("uSoftness", [batch.Softness]);
        fragment.Set("uHdr", [view.Hdr ? 1 : 0]);
        fragment.Set("uIntensity", [batch.Intensity]);
        var pictures = new VkTextureSource?[material.Samplers.Count];
        for (var i = 0; i < pictures.Length; i++)
            if (material.Samplers[i].Sampler.Name == "uTexture") pictures[i] = new VkTextureSource(texture, Vector4.One);
        _particles.Add(new VkParticleDraw(material, vertex.Data, fragment.Data,
            System.Runtime.InteropServices.MemoryMarshal.Cast<RibbonPiece, ParticleInstance>(batch.Pieces).ToArray(), pictures));
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GpuParticleWork, Texture> _lifeTables = new();

    /// <summary>
    /// A system the graphics card simulates (GlGraphics.DrawGpuParticles): its step this frame (newborns and time, taken once from the work by whichever view draws
    /// it first) and its draw with the OpenGL renderer's GPU-particle shaders.
    /// </summary>
    void DrawGpuParticles(ParticleBatch batch, GpuParticleWork work, in RenderView view)
    {
        VkParticleStep? step = null;
        if (work.Births.Count > 0 || work.Seconds > 0)
        {
            step = new VkParticleStep(work.Capacity, work.Generation, [.. work.Births], work.Seconds, Math.Clamp((int)MathF.Ceiling(work.Seconds / 0.05f), 1, 8), work.Drag,
                work.Turbulence, work.TurbulenceFrequency, work.Time, float.IsNegativeInfinity(work.WaterLevel) ? -1e30f : work.WaterLevel, work.Gravity);
            work.Taken();
        }
        else step = new VkParticleStep(work.Capacity, work.Generation, [], 0, 1, 0, 0, 0, 0, 0, default);

        var life = new float[64 * 2 * 4];
        Array.Copy(work.ColorOverLife, life, Math.Min(work.ColorOverLife.Length, 256));
        for (var i = 0; i < 64 && i < work.SizeOverLife.Length; i++) life[256 + i * 4] = work.SizeOverLife[i];
        var table = _lifeTables.GetValue(work, _ => Texture.OfFloats("particle life", 64, 2, new float[64 * 2 * 4]));
        if (table.Floats is { } pixels && !pixels.AsSpan().SequenceEqual(life))
        {
            life.CopyTo(pixels, 0);
            table.Touch();
        }

        var material = renderer!.ParticleMaterial(batch.Blend == ParticleBlend.Additive, Host.Graphics.RenderShaders.GpuParticleVertex, Host.Graphics.RenderShaders.ParticleFragment);
        var texture = string.IsNullOrEmpty(batch.Texture) ? null : Textures.Load(batch.Texture);
        var sprite = texture is not null ? (texture.HasAlpha ? 3f : 4f) : batch.Sprite switch { ParticleSprite.Soft => 0f, ParticleSprite.Circle => 1f, _ => 2f };
        var vertex = material.VertexWriter();
        var fragment = material.FragmentWriter();
        void Set(string name, ReadOnlySpan<float> v)
        {
            vertex.Set(name, v);
            fragment.Set(name, v);
        }
        static float[] M(Matrix4x4 m) => System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in m)).ToArray();
        Set("uViewProjection", M(view.RelativeVP * VkSceneRenderer.FromOpenGLClip));
        Set("uWorld", M(work.World));
        Set("uRenderOrigin", [view.Origin.X, view.Origin.Y, view.Origin.Z]);
        Set("uRight", [batch.Right.X, batch.Right.Y, batch.Right.Z]);
        Set("uUp", [batch.Up.X, batch.Up.Y, batch.Up.Z]);
        Set("uCamera", [view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z]);
        Set("uTint", [work.Tint.X, work.Tint.Y, work.Tint.Z]);
        Set("uEndColor", [work.EndColor.X, work.EndColor.Y, work.EndColor.Z, work.EndColor.W]);
        Set("uStretch", [batch.Stretch]);
        Set("uStretched", [batch.Facing == ParticleFacing.Stretched ? 1 : 0]);
        Set("uFadeIn", [work.FadeIn]);
        Set("uAnimate", [work.AnimateFrames ? 1 : 0]);
        Set("uMultiply", [work.MultiplyColor ? 1 : 0]);
        Set("uGrid", [batch.Columns, batch.Rows]);
        Set("uSprite", [sprite]);
        Set("uHdr", [view.Hdr ? 1 : 0]);
        Set("uIntensity", [batch.Intensity]);
        var pictures = new VkTextureSource?[material.Samplers.Count];
        for (var i = 0; i < pictures.Length; i++)
            pictures[i] = material.Samplers[i].Sampler.Name switch
            {
                "uTexture" => new VkTextureSource(texture, Vector4.One),
                "uLife" => new VkTextureSource(table, Vector4.One),
                _ => null,
            };
        _particles.Add(new VkParticleDraw(material, vertex.Data, fragment.Data, [], pictures) { Gpu = work, Step = step });
    }

}
