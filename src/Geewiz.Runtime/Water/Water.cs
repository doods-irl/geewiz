using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How finely the water's surface is cut up (more triangles show smaller waves and cost more).</summary>
public enum WaterQuality { Low, Medium, High }

/// <summary>How the waves are made: a spectrum of thousands (an FFT ocean: the look of a real sea) or the five Gerstner waves of old (simple, a regular swell).</summary>
public enum WaveModel { Spectral, Gerstner }

/// <summary>
/// A body of water: a lake or pool (a rectangle at the object's height) or an ocean that follows the camera and never ends. The surface is shaped by waves in the
/// vertex shader (five Gerstner waves, run by the scene's wind), coloured by how deep the water is over the ground (a picture of the terrain's depth is made for it, so
/// shallows are clear and turquoise, the deep dark, and the shore has a wash of foam instead of a hard line), reflects the sky with a Fresnel falloff, and glitters in the sun.
/// Scripts and <see cref="Buoyant"/> bodies can ask where the surface is. The water is see-through (blended) and casts no shadows.
/// </summary>
public class Water : Component, IInstanceLayers, IWaterSurface
{
    // ---------------------------------------------------------------- what it covers

    /// <summary>An ocean: it follows the camera and goes on to the horizon, whatever the camera's far clip. Off: a lake or pool of <see cref="Size"/>.</summary>
    public bool Infinite { get; set; }

    /// <summary>A lake or pool's width and depth, in metres, centred on the object (it turns with the object).</summary>
    public Vector2 Size { get; set; } = new(60, 60);

    /// <summary>How far from the camera an ocean's waves have their full shape, in metres. Beyond it the sea goes on to the horizon as a flat sheet that keeps its colour, glitter and reflections.</summary>
    public float Radius { get; set; } = 900;

    public WaterQuality Quality { get; set; } = WaterQuality.Medium;

    // ---------------------------------------------------------------- waves

    /// <summary>Spectral: thousands of waves of every length and direction, each travelling at the speed its length gives, with crests that sharpen and foam where they break (an FFT ocean). Gerstner: five waves added together.</summary>
    public WaveModel Model { get; set; } = WaveModel.Spectral;

    /// <summary>Which sea the spectral waves make: the same number always makes the same sea, on every machine, so a multiplayer world can agree on where the waves are.</summary>
    public int Seed { get; set; } = 1;

    /// <summary>How high the biggest wave is, from the still level to its crest, in metres (the wind makes it bigger or smaller: see <see cref="UseWind"/>).</summary>
    public float WaveHeight { get; set; } = 0.5f;

    /// <summary>The distance between the biggest waves' crests, in metres. The others are shorter and lower.</summary>
    public float WaveLength { get; set; } = 16;

    /// <summary>How sharp the crests are: 0 rolling hills, 1 peaks with the troughs flattened between them.</summary>
    public float Choppiness { get; set; } = 0.55f;

    /// <summary>1 is the speed waves of that length really move at; more is faster.</summary>
    public float WaveSpeed { get; set; } = 1;

    /// <summary>Take the waves' direction and size from the scene's wind (Window > Environment > Wind): they run the way it blows and grow with its strength.</summary>
    public bool UseWind { get; set; } = true;

    /// <summary>Which way the waves run when they are not taking the wind's, in degrees (0 towards −Z, 90 towards +X).</summary>
    public float Direction { get; set; }

    // ---------------------------------------------------------------- look

    /// <summary>The colour of thin water over a bright bottom, and of deep water.</summary>
    public Vector4 ShallowColor { get; set; } = new(0.2f, 0.62f, 0.66f, 1);
    public Vector4 DeepColor { get; set; } = new(0.02f, 0.14f, 0.22f, 1);

    /// <summary>Foam on the crests and at the shore.</summary>
    public Vector4 FoamColor { get; set; } = new(0.95f, 0.97f, 1, 1);

    /// <summary>How deep you can see, in metres: water this deep over the ground is mostly deep colour.</summary>
    public float Clarity { get; set; } = 5;

    /// <summary>How solid the deep water looks (1 hides everything under it).</summary>
    public float Opacity { get; set; } = 0.93f;

    /// <summary>How far from the shore, in metres of depth, the water becomes clear and see-through (so there is no hard edge where it meets the sand).</summary>
    public float ShoreFade { get; set; } = 0.45f;

    /// <summary>How much foam: on the crests of the waves and in a wash along the shore. 0 none.</summary>
    public float FoamAmount { get; set; } = 0.6f;

    /// <summary>How deep, in metres, the shore's foam reaches.</summary>
    public float FoamShoreWidth { get; set; } = 0.8f;

    public bool PersistentSurf { get; set; } = true;
    public float FoamLifetime { get; set; } = 2.4f;
    public float ShoreDryingTime { get; set; } = 18;
    CoastalWash? _coast;

    /// <summary>Advance the shared shoreline once per water tick, independent of the number of views.</summary>
    public CoastalWash? CoastAt(float clock)
    {
        if (!Infinite || !PersistentSurf) return null;
        PrepareDepth();
        if (_coast is not { Active: true }) return null;
        _coast.Update(clock, Waves, FoamShoreWidth, FoamLifetime, ShoreDryingTime, this);
        return _coast;
    }

    /// <summary>
    /// How strongly the sun's focused lines (caustics) show on what lies under the surface, when the camera is under water (0 none). Under water everything is also tinted and dimmed with depth by the
    /// colours above and <see cref="Clarity"/>, the sky is gone and the surface is seen from below.
    /// </summary>
    public float Caustics { get; set; } = 1;

    /// <summary>How much of the sky shows in the surface (more at a low angle: Fresnel). 0 none.</summary>
    public float Reflection { get; set; } = 1;

    /// <summary>How far away, in metres, things can be and still show in the water's reflection.</summary>
    public float ReflectionDistance { get; set; } = 600;

    /// <summary>
    /// Mirror the scene properly, by drawing it a second time from under the surface, so things off screen or behind other things show too (one water per view: the nearest below
    /// the camera). It costs about a second drawing of the scene without grass. Off: only what is already on screen is reflected, fading towards the picture's edges.
    /// </summary>
    public bool PlanarReflections { get; set; } = true;

    // ---------------------------------------------------------------- the shallows

    /// <summary>How much the waves die away as the water gets shallow, so they don't run unchanged into the beach: 0 not at all, 1 almost flat at the water's edge.</summary>
    public float Shoaling { get; set; } = 1;

    /// <summary>The still depth, in metres, from which the waves are at their full height.</summary>
    float ShoalDepth => MathF.Max(Waves.Amplitude * 5, 1.5f);

    /// <summary>How much of the waves' height is left at a point (x, z) of the world: 1 in deep water. The shader works out the same from the same depth picture.</summary>
    public float WaveShare(float x, float z)
    {
        if (Shoaling <= 0) return 1;
        PrepareDepth();
        var depth = StillDepth(x, z);
        var full = ShoalDepth;
        if (depth >= full) return 1;
        return 1 - Math.Clamp(Shoaling, 0, 1) * 0.9f * (1 - Maths.SmoothStep(0, full, depth));
    }

    /// <summary>The still water's depth from the depth picture, read as the shader reads it.</summary>
    float StillDepth(float x, float z)
    {
        if (_depth is null) return DeepestDepth;
        var u = (x - _mapRect.X) / MathF.Max(_mapRect.Z, 0.001f);
        var v = (z - _mapRect.Y) / MathF.Max(_mapRect.W, 0.001f);
        if (u < 0 || v < 0 || u > 1 || v > 1) return DeepestDepth;
        int width = _depth.Width, height = _depth.Height;
        float gx = Math.Clamp(u * width - 0.5f, 0, width - 1), gz = Math.Clamp(v * height - 0.5f, 0, height - 1);
        int i = (int)gx, j = (int)gz, i1 = Math.Min(i + 1, width - 1), j1 = Math.Min(j + 1, height - 1);
        float fx = gx - i, fz = gz - j;
        float Mix(int channel)
        {
            float At(int a, int b) => _depth.Pixels[(b * width + a) * 4 + channel] / 255f;
            return (At(i, j) * (1 - fx) + At(i1, j) * fx) * (1 - fz) + (At(i, j1) * (1 - fx) + At(i1, j1) * fx) * fz;
        }
        var fine = Mix(0);
        return fine < 0.97f ? fine * 4 : Mix(1) * DeepestDepth;
    }

    // ---------------------------------------------------------------- wakes

    /// <summary>Floating things (<see cref="Buoyant"/>) leave rings and foam behind them when they move, and other floating things feel the rings.</summary>
    public bool Wakes { get; set; } = true;

    /// <summary>How hard a moving hull disturbs the water (0 not at all, 1 usual).</summary>
    public float WakeStrength { get; set; } = 1;

    Wake? _wake;

    /// <summary>The wake window, once something has moved on this water.</summary>
    [JsonIgnore, Hide] public Wake? Wake => Wakes ? _wake : null;

    /// <summary>One physics step of the wakes. Called by the engine with the scene's floating things.</summary>
    internal void StepWake(IReadOnlyList<Buoyant> floaters, float dt)
    {
        if (!Wakes) { _wake = null; return; }
        if (_wake is null && floaters.Count == 0) return;
        (_wake ??= Wake.Create()).Step(this, floaters, dt);
    }

    // ---------------------------------------------------------------- level of detail

    /// <summary>More (above 1) or fewer points in the surface's grid than <see cref="Quality"/> gives (on top of Project Settings > Graphics > water detail).</summary>
    public float DetailScale { get; set; } = 1;

    /// <summary>How far out, in metres, the fine ripples are drawn.</summary>
    public float RippleDistance { get; set; } = 260;

    /// <summary>How strongly the sun glitters, and how tight its highlights are (0 to 1).</summary>
    public float Glitter { get; set; } = 1;

    /// <summary>Fine wind-driven ripples that break the reflection into pieces and make the glitter sparkle (0 none; they fade out with distance).</summary>
    public float Ripples { get; set; } = 0.6f;

    /// <summary>How much the sun glows through the thin tops of waves, in the shallow colour (0 none).</summary>
    public float Scatter { get; set; } = 0.6f;
    public float Smoothness { get; set; } = 0.9f;

    // ---------------------------------------------------------------- what is under it

    /// <summary>
    /// Show the sea floor through the water the way light really passes through it: the ground's own colour (the terrain's paint, so sand, weed and rock all show) with the red
    /// taken out first as it gets deeper, until the water's own colour is all that is left. Off: the water is a colour that goes from see-through to solid with depth.
    /// </summary>
    public bool Seabed { get; set; } = true;

    /// <summary>How murky the water is everywhere, 0 (clear) to 1 (soup): it cuts how deep you can see and turns the water towards <see cref="MurkColor"/>. <see cref="WaterZone"/>s add to this where they lie.</summary>
    public float Murk { get; set; }

    /// <summary>The colour of murky water (silt, algae).</summary>
    public Vector4 MurkColor { get; set; } = new(0.34f, 0.42f, 0.22f, 1);

    // ---------------------------------------------------------------- depth

    /// <summary>The width and depth, in metres, of the area round the object that a depth picture is made of (beyond it the water is deep). Smaller is sharper at the shore.</summary>
    public Vector2 DepthArea { get; set; } = new(240, 240);

    /// <summary>The depth, in metres, that counts as the deepest (the depth picture can tell shallows from deeps up to this).</summary>
    public float MaxDepth { get; set; } = 48;

    // ---------------------------------------------------------------- the clock

    static readonly long StartTicks = Environment.TickCount64;

    /// <summary>The time the waves are at, in seconds: the same for every water and for the shader, so what is drawn and what a boat feels agree. Tests may set it.</summary>
    public static float Clock { get => ClockOverride ?? _held ?? (Environment.TickCount64 - StartTicks) / 1000f; }

    [ThreadStatic] static float? _held;

    /// <summary>
    /// Stops the clock, for this thread, until the result is disposed. A picture is drawn with it held, so everything in the picture sees the waves at one moment and they are worked out
    /// once, not again each time the clock ticks over while drawing.
    /// </summary>
    public static HeldClock HoldClock()
    {
        var before = _held;
        _held ??= Clock;
        return new HeldClock(before);
    }

    /// <summary>What <see cref="HoldClock"/> gives: disposing it lets the clock go on.</summary>
    public readonly ref struct HeldClock(float? before)
    {
        public void Dispose() => _held = before;
    }

    /// <summary>When set, the waves are frozen at this time (null: real time).</summary>
    public static float? ClockOverride { get; set; }

    // ---------------------------------------------------------------- asking about the surface

    /// <summary>The still level: the object's height in the world.</summary>
    [JsonIgnore, Hide] public virtual float Level => Entity?.Transform.WorldPosition().Y ?? 0;

    /// <summary>The waves as they are now: the settings and the scene's wind combined.</summary>
    [JsonIgnore, Hide]
    public WaveSettings Waves
    {
        get
        {
            var environment = Entity?.Scene?.Environment;
            if (!UseWind || environment is null) return new WaveSettings(WaveHeight, WaveLength, Choppiness, WaveSpeed, Direction);
            // A calm day gives low waves and a gale high ones; the wind's direction is the waves'.
            return new WaveSettings(WaveHeight * (0.3f + 0.7f * Math.Min(MathF.Round(MathF.Max(environment.WindStrength, 0) * 20) / 20, 2)), WaveLength, Choppiness, WaveSpeed, environment.WindDirection);
        }
    }

    /// <summary>Whether a point of the world is over this water (always, for an ocean).</summary>
    public virtual bool Contains(Vector3 world)
    {
        if (Infinite) return true;
        if (Entity is null || !Matrix4x4.Invert(Entity.Transform.WorldMatrix(), out var inverse)) return false;
        var local = Vector3.Transform(world, inverse);
        return MathF.Abs(local.X) <= Size.X / 2 && MathF.Abs(local.Z) <= Size.Y / 2;
    }

    /// <summary>The sea of spectral waves as it is now (shared with every other water of the same settings), moved to the clock's time.</summary>
    [JsonIgnore, Hide]
    public Ocean Sea
    {
        get
        {
            var ocean = Ocean.For(Waves, Seed, Quality == WaterQuality.Low ? 64 : 128);
            ocean.Update(Clock);
            return ocean;
        }
    }

    /// <summary>The height of the surface (world Y) above or below a point's x and z, waves and all.</summary>
    public float HeightAt(Vector3 world) => Level + Surface(world.X, world.Z).Height + (Wake?.At(world.X, world.Z).Height ?? 0);

    (float Height, Vector3 Normal) Surface(float x, float z)
    {
        if (Waves.Amplitude <= 1e-5f) return (0, Vector3.UnitY);                       // no waves: dead flat, not the spectrum's smallest
        var share = WaveShare(x, z);
        return Model == WaveModel.Spectral ? Sea.SurfaceAt(x, z, share) : WaterWaves.SurfaceAt(x, z, Clock, Waves, share);
    }

    /// <summary>How the water looks from inside, from its colours and clarity.</summary>
    [JsonIgnore, Hide] public WaterLook Look => WaterLook.From(ShallowColor, DeepColor, Clarity, Caustics);

    /// <summary>Still water has no current.</summary>
    public Vector3 FlowAt(Vector3 world) => Vector3.Zero;

    /// <summary>Which way the surface faces at a point's x and z (straight up on a calm sea).</summary>
    public Vector3 NormalAt(Vector3 world) => Surface(world.X, world.Z).Normal;

    /// <summary>The first enabled water in the scene that is over a point, or null.</summary>
    public static Water? At(Scene scene, Vector3 world) =>
        scene.Active<Water>().FirstOrDefault(w => w.Enabled && w.Contains(world));

    /// <summary>How deep the water is over the ground at a point (0 where it is dry or the point is above the surface).</summary>
    public virtual float DepthAt(Vector3 world)
    {
        var ground = GroundHeight(world.X, world.Z, Entity?.Scene);
        return ground is null ? MaxDepth : MathF.Max(0, HeightAt(world) - ground.Value);
    }

    /// <summary>Makes the depth picture again at once (after sculpting the shore).</summary>
    public void Rebuild()
    {
        _depthSignature = 0;
        _depthCheckedAt = 0; // the next look at the picture makes it, not the one after the ten-a-second pause
    }

    // ---------------------------------------------------------------- the surface mesh and depth picture

    static readonly Dictionary<int, Mesh> Grids = [];
    readonly WaterField _field;
    Texture? _depth;
    string? _depthKey;
    int _depthSignature;
    long _depthCheckedAt;
    Vector4 _mapRect;

    /// <summary>Where the depth picture is, in the world: x and z of its corner, then its width and depth.</summary>
    protected Vector4 MapRect => _mapRect;

    public Water() => _field = new WaterField(this);

    /// <summary>The surface: a flat grid with this many cells a side, from −0.5 to 0.5 in x and z.</summary>
    internal static Mesh Grid(int cells)
    {
        lock (Grids)
        {
            if (Grids.TryGetValue(cells, out var cached)) return cached;
            var builder = new MeshBuilder();
            for (var j = 0; j <= cells; j++)
                for (var i = 0; i <= cells; i++) builder.AddVertex(new Vector3((float)i / cells - 0.5f, 0, (float)j / cells - 0.5f), Vector3.UnitY, new Vector2((float)i / cells, (float)j / cells));
            for (var j = 0; j < cells; j++)
                for (var i = 0; i < cells; i++)
                {
                    int a = j * (cells + 1) + i, b = a + 1, c = a + cells + 1, d = c + 1;
                    builder.AddTriangle(a, c, b);
                    builder.AddTriangle(b, c, d);
                }
            return Grids[cells] = builder.ToMesh($"Water grid {cells}");
        }
    }

    internal int Cells => Math.Clamp((int)MathF.Round((Quality switch { WaterQuality.Low => 64, WaterQuality.High => 192, _ => 128 })
        * Math.Clamp(DetailScale * GraphicsSettings.Current.WaterDetail, 0.25f, 3f) / 16) * 16, 16, 512);

    /// <summary>The ground's height (world Y) at a point from the terrains of the scene, or null where there is none.</summary>
    static float? GroundHeight(float x, float z, Scene? scene)
    {
        if (scene is null) return null;
        float? best = null;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<Terrain>() is not { Enabled: true } terrain) continue;
            var probe = new Vector3(x, 0, z);
            if (!terrain.Contains(probe)) continue;
            var h = terrain.HeightAt(probe);
            if (best is null || h > best) best = h;
        }
        return best;
    }

    /// <summary>
    /// The depth picture: for each place in <see cref="DepthArea"/>, how deep the water is over the ground (red: 0 to 4 m in fine steps for the shallows; green: 0 to
    /// <see cref="MaxDepth"/>), so the shader can colour the water by depth and wash the shore with foam without a depth buffer.
    /// </summary>
    protected virtual void BuildDepth()
    {
        using var timed = Profiler.Scope("Water depth map");
        var scene = Entity?.Scene;
        var centre = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        // Fine enough that its squares don't show: about a point every two metres over a big water, within limits.
        var resolution = Math.Clamp((int)(MathF.Max(DepthArea.X, DepthArea.Y) / 1.5f), 256, 768);
        var area = new Vector2(MathF.Max(DepthArea.X, 1), MathF.Max(DepthArea.Y, 1));
        _mapRect = new Vector4(centre.X - area.X / 2, centre.Z - area.Y / 2, area.X, area.Y);
        var pixels = new byte[resolution * resolution * 4];
        var terrains = scene?.Active<Terrain>().Where(t => t.Enabled).ToArray() ?? [];
        var inverses = terrains.Select(t => Matrix4x4.Invert(t.Entity!.Transform.WorldMatrix(), out var inv) ? inv : Matrix4x4.Identity).ToArray();
        var worlds = terrains.Select(t => t.Entity!.Transform.WorldMatrix()).ToArray();
        var level = centre.Y;
        var signed = Infinite && PersistentSurf && terrains.Length > 0 ? new float[resolution * resolution] : null;
        var rect = _mapRect;
        // Rows side by side on several threads (reading heights is safe from any thread).
        Parallel.For(0, resolution, j =>
        {
            for (var i = 0; i < resolution; i++)
            {
                var x = rect.X + (i + 0.5f) / resolution * area.X;
                var z = rect.Y + (j + 0.5f) / resolution * area.Y;
                float? ground = null;
                for (var t = 0; t < terrains.Length; t++)
                {
                    var local = Vector3.Transform(new Vector3(x, level, z), inverses[t]);
                    if (MathF.Abs(local.X) > terrains[t].Size.X / 2 || MathF.Abs(local.Z) > terrains[t].Size.Z / 2) continue;
                    var h = Vector3.Transform(new Vector3(local.X, terrains[t].HeightAtLocal(local.X, local.Z), local.Z), worlds[t]).Y;
                    if (ground is null || h > ground) ground = h;
                }
                if (signed is not null) signed[j * resolution + i] = ground.HasValue ? level - ground.Value : float.PositiveInfinity;
                var depth = ground is null ? MaxDepth : MathF.Max(0, level - ground.Value);
                var p = (j * resolution + i) * 4;
                pixels[p] = (byte)MathF.Round(Math.Clamp(depth / 4, 0, 1) * 255);
                pixels[p + 1] = (byte)MathF.Round(Math.Clamp(depth / MathF.Max(MaxDepth, 1), 0, 1) * 255);
                pixels[p + 3] = 255;
            }
        });
        if (signed is null) _coast = null;
        else (_coast ??= new()).Build(signed, resolution, _mapRect, level);
        StoreDepth(resolution, pixels, _mapRect);
    }

    /// <summary>Puts a finished depth picture (RGBA bytes, <paramref name="resolution"/> square) where the shader reads it, over the world rectangle <paramref name="rect"/>.</summary>
    protected void StoreDepth(int resolution, byte[] pixels, Vector4 rect)
    {
        _mapRect = rect;
        BuildLook(resolution, rect, pixels);
        if (_depth is null || _depth.Width != resolution || _depth.Height != resolution)
        {
            if (_depthKey is not null) Textures.RemoveEmbedded(_depthKey);
            _depth = new Texture("water depth", resolution, resolution, pixels);
            _depthKey = $"water:{Guid.NewGuid():N}";
            Textures.AddEmbedded(_depthKey, _depth);
        }
        else
        {
            Buffer.BlockCopy(pixels, 0, _depth.Pixels, 0, pixels.Length);
            _depth.Touch();
        }
    }

    Texture? _maps;
    string? _mapsKey;

    /// <summary>The pictures (and the coast's wash) are the original's, this being a copy for Play mode: never written into, replaced if they need making again.</summary>
    bool _sharedPictures;
    bool _adoptSignature;

    /// <summary>
    /// A copy for Play mode starts with the depth and look pictures its original already made, instead of sampling the ground again (about
    /// three quarters of a second for a dozen lakes). Anything that changes while playing makes it build its own.
    /// </summary>
    protected internal override void CopiedFrom(Component source)
    {
        if (source is not Water original || original._depth is null || original._maps is null) return;
        (_depth, _depthKey, _maps, _mapsKey, _mapRect, _coast) = (original._depth, original._depthKey, original._maps, original._mapsKey, original._mapRect, original._coast);
        (_sharedPictures, _adoptSignature) = (true, true);
        CopiedFromWater(original);
    }

    /// <summary>What a kind of water carries over from its original besides the pictures (see <see cref="CopiedFrom"/>).</summary>
    protected virtual void CopiedFromWater(Water original) { }

    /// <summary>
    /// The pictures of what is under and in the water, over the same area as the depth picture: the colour of the ground (from the terrain's paint; alpha says where there is ground),
    /// and the <see cref="WaterZone"/>s (their colour, with how murky they make the water in alpha).
    /// </summary>
    void BuildLook(int resolution, Vector4 rect, byte[] depthPixels)
    {
        var scene = Entity?.Scene;
        var terrains = scene?.Active<Terrain>().Where(t => t.Enabled).ToArray() ?? [];
        var inverses = terrains.Select(t => Matrix4x4.Invert(t.Entity!.Transform.WorldMatrix(), out var inv) ? inv : Matrix4x4.Identity).ToArray();
        var worlds = terrains.Select(t => t.Entity!.Transform.WorldMatrix()).ToArray();
        var zones = scene?.Active<WaterZone>().Where(z => z.Enabled).ToArray() ?? [];
        var level = Entity?.Transform.WorldPosition().Y ?? 0;
        var bottom = new byte[resolution * resolution * 4];
        var murk = new byte[resolution * resolution * 4];
        // Where a river has the water: it fills its bed to about this water's level near the mouth, and only one of the two is to be seen.
        var rivers = FlowingWater.In(scene).Waters;
        var river = new byte[resolution * resolution * 4];
        var bank = MathF.Max(6, rect.Z / resolution * 1.6f);
        // Rows side by side on several threads: each reads the terrain and the zones and writes only its own pixels.
        Parallel.For(0, resolution, j =>
        {
            Span<float> weights = stackalloc float[32];
            for (var i = 0; i < resolution; i++)
            {
                var x = rect.X + (i + 0.5f) / resolution * rect.Z;
                var z = rect.Y + (j + 0.5f) / resolution * rect.W;
                var p = (j * resolution + i) * 4;
                foreach (var water in rivers)
                {
                    var fresh = water.FreshAt(new Vector3(x, level, z));
                    // The river's banks are its own too, or the sea would break in a line of surf all the way up them.
                    if (fresh <= 0) for (var k = 0; k < 24 && fresh <= 0; k++) fresh = water.FreshAt(new Vector3(x + MathF.Cos(k * MathF.PI / 6) * bank * (k < 12 ? .5f : 1), level, z + MathF.Sin(k * MathF.PI / 6) * bank * (k < 12 ? .5f : 1))) >= .99f ? 1 : 0;
                    river[p] = Math.Max(river[p], (byte)MathF.Round(Maths.SmoothStep(.5f, 1, fresh) * 255));
                }
                // The ground: the highest terrain there (the one the water would be over), and its paint's colour.
                (Terrain Terrain, float Height, Vector3 Local)? top = null;
                for (var t = 0; t < terrains.Length; t++)
                {
                    var local = Vector3.Transform(new Vector3(x, level, z), inverses[t]);
                    if (MathF.Abs(local.X) > terrains[t].Size.X / 2 || MathF.Abs(local.Z) > terrains[t].Size.Z / 2) continue;
                    var h = Vector3.Transform(new Vector3(local.X, terrains[t].HeightAtLocal(local.X, local.Z), local.Z), worlds[t]).Y;
                    if (top is null || h > top.Value.Height) top = (terrains[t], h, local);
                }
                if (top is { } ground)
                {
                    var count = ground.Terrain.WeightsAtLocal(ground.Local.X, ground.Local.Z, weights);
                    var colour = Grass.GroundColour(ground.Terrain, weights[..count]);
                    if (colour != Vector3.Zero)
                    {
                        bottom[p] = (byte)Math.Round(Math.Clamp(colour.X, 0, 1) * 255); bottom[p + 1] = (byte)Math.Round(Math.Clamp(colour.Y, 0, 1) * 255); bottom[p + 2] = (byte)Math.Round(Math.Clamp(colour.Z, 0, 1) * 255);
                        bottom[p + 3] = 255;
                    }
                }
                // The zones: colours weighted by how murky each makes the water there, the strongest murk the picture's alpha.
                float total = 0, strongest = 0;
                Vector3 tint = Vector3.Zero;
                foreach (var zone in zones)
                {
                    var amount = zone.StrengthAt(x, z) * Math.Clamp(zone.Murk, 0, 1);
                    if (amount <= 0) continue;
                    tint += new Vector3(zone.Color.X, zone.Color.Y, zone.Color.Z) * amount;
                    total += amount;
                    strongest = MathF.Max(strongest, amount);
                }
                if (total > 0)
                {
                    tint /= total;
                    murk[p] = (byte)Math.Round(Math.Clamp(tint.X, 0, 1) * 255); murk[p + 1] = (byte)Math.Round(Math.Clamp(tint.Y, 0, 1) * 255); murk[p + 2] = (byte)Math.Round(Math.Clamp(tint.Z, 0, 1) * 255);
                    murk[p + 3] = (byte)Math.Round(Math.Clamp(strongest, 0, 1) * 255);
                }
            }
        });
        // The ground's colour eased between its neighbours: painted ground changes in hard steps, which read through the water as squares.
        for (var pass = 0; pass < 2; pass++)
        {
            var was = (byte[])bottom.Clone();
            for (var j = 1; j < resolution - 1; j++)
                for (var i = 1; i < resolution - 1; i++)
                {
                    var p = (j * resolution + i) * 4;
                    if (was[p + 3] == 0 || was[p - 4 + 3] == 0 || was[p + 4 + 3] == 0 || was[p - resolution * 4 + 3] == 0 || was[p + resolution * 4 + 3] == 0) continue;
                    for (var c = 0; c < 3; c++) bottom[p + c] = (byte)((was[p + c] * 4 + was[p - 4 + c] + was[p + 4 + c] + was[p - resolution * 4 + c] + was[p + resolution * 4 + c] + 4) / 8);
                }
        }
        // The shader has too few texture slots to spare for four pictures, so they share one: depth top left, the ground's colour top right, the zones bottom left, the rivers' places bottom right.
        var width = resolution * 2;
        var atlas = new byte[width * width * 4];
        void Copy(byte[] source, int panelX, int panelY)
        {
            for (var row = 0; row < resolution; row++)
                Buffer.BlockCopy(source, row * resolution * 4, atlas, ((panelY * resolution + row) * width + panelX * resolution) * 4, resolution * 4);
        }
        Copy(depthPixels, 0, 0);
        Copy(bottom, 1, 0);
        Copy(murk, 0, 1);
        Copy(river, 1, 1);
        if (_maps is null || _maps.Width != width)
        {
            if (_mapsKey is not null) Textures.RemoveEmbedded(_mapsKey);
            _maps = new Texture("water maps", width, width, atlas);
            _mapsKey = $"water:{Guid.NewGuid():N}";
            Textures.AddEmbedded(_mapsKey, _maps);
        }
        else
        {
            Buffer.BlockCopy(atlas, 0, _maps.Pixels, 0, atlas.Length);
            _maps.Touch();
        }
    }

    /// <summary>What, besides the terrains, the depth picture depends on: when any of it changes the picture is made again.</summary>
    protected virtual void AddToDepthSignature(ref HashCode h)
    {
        h.Add(Infinite); h.Add(PersistentSurf); h.Add(DepthArea); h.Add(MaxDepth); h.Add(Entity?.Transform.WorldPosition() ?? Vector3.Zero);
    }

    /// <summary>The depth picture, made again when the water, the terrain under it or the area changed (looked at ten times a second).</summary>
    void PrepareDepth()
    {
        var now = Environment.TickCount64;
        if (_depth is not null && now - _depthCheckedAt < 100) return;
        _depthCheckedAt = now;
        var h = new HashCode();
        AddToDepthSignature(ref h);
        h.Add(FlowingWater.In(Entity?.Scene).Version);
        if (Entity?.Scene is { } scene)
            foreach (var entity in scene.All())
            {
                if (entity.IsActiveInHierarchy() && entity.Get<Terrain>() is { Enabled: true } terrain) { h.Add(terrain.Version); h.Add(entity.Transform.WorldMatrix()); }
                if (entity.IsActiveInHierarchy() && entity.Get<WaterZone>() is { } zone) h.Add(zone.Signature());
            }
        var signature = h.ToHashCode() | 1;
        if (_adoptSignature)
        {
            // A copy for Play mode, made a moment ago from water whose pictures were made: they are this water's as it is now.
            _adoptSignature = false;
            if (_depth is not null) { _depthSignature = signature; return; }
        }
        if (_depth is not null && signature == _depthSignature) return;
        _depthSignature = signature;
        if (_sharedPictures)
        {
            // Changed since it was copied: it makes pictures of its own (the original's are left exactly as they are, and stay registered).
            (_depth, _depthKey, _maps, _mapsKey, _coast, _sharedPictures) = (null, null, null, null, null, false);
        }
        BuildDepth();
    }

    /// <summary>The picture's texture (for tests and the Inspector).</summary>
    [JsonIgnore, Hide] public Texture? DepthPicture { get { PrepareDepth(); return _depth; } }

    /// <summary>The three pictures the shader reads, in one (depth top left, the ground's colour top right, the zones bottom left), for tests and the Inspector.</summary>
    [JsonIgnore, Hide] public Texture? MapsPicture { get { PrepareDepth(); return _maps; } }

    // ---------------------------------------------------------------- drawing

    /// <summary>Where the surface mesh is for a camera at <paramref name="camera"/>: a matrix and the box round it (waves included).</summary>
    internal virtual (Matrix4x4 World, Vector3 Min, Vector3 Max) Placement(Vector3 camera)
    {
        var world = Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;
        var reach = Waves.Amplitude * 2 + 2;
        if (Infinite)
        {
            // The shader puts the vertices round the camera itself; the matrix only says how high the water is.
            var at = new Vector3(camera.X, world.Translation.Y, camera.Z);
            return (Matrix4x4.CreateTranslation(at), at - new Vector3(Radius, reach, Radius), at + new Vector3(Radius, reach, Radius));
        }
        var scaled = Matrix4x4.CreateScale(Size.X, 1, Size.Y) * world;
        var corners = new[] { new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f), new Vector3(-.5f, 0, .5f), new Vector3(.5f, 0, .5f) }.Select(c => Vector3.Transform(c, scaled)).ToArray();
        return (scaled, corners.Aggregate(Vector3.Min) - new Vector3(reach), corners.Aggregate(Vector3.Max) + new Vector3(reach));
    }

    /// <summary>How far an ocean's surface goes on: past the horizon as it looks from <paramref name="camera"/> (its edge is within a fifth of a degree of level).</summary>
    internal float Horizon(Vector3 camera) => MathF.Max(MathF.Max(Radius, 100_000), MathF.Abs(camera.Y - Level) * 300);

    /// <summary>
    /// The surface as a flat sheet at the still level (a lake's rectangle, or for an ocean a square round the camera out to the horizon): what ambient occlusion, fog and depth of
    /// field see of the water. The surface is see-through, so without this they would take the sea floor, tens of metres further down, for what you are looking at.
    /// </summary>
    public (Mesh Mesh, Matrix4x4 World) Sheet(Vector3 camera)
    {
        var (matrix, _, _) = Placement(camera);
        if (Infinite) matrix = Matrix4x4.CreateScale(Horizon(camera) * 2, 1, Horizon(camera) * 2) * matrix;
        return (Grid(1), matrix);
    }

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        PrepareDepth();
        var waves = Waves;
        var p = new Dictionary<string, float[]>
        {
            ["Amplitude"] = [waves.Amplitude], ["WaveLength"] = [waves.Length], ["Choppiness"] = [waves.Choppiness], ["WaveSpeed"] = [waves.Speed], ["Direction"] = [waves.Direction],
            ["Clock"] = [Clock], ["Level"] = [Level], ["Infinite"] = [Infinite ? 1f : 0f], ["Radius"] = [MathF.Max(Radius, 10)],
            ["ShallowColor"] = [ShallowColor.X, ShallowColor.Y, ShallowColor.Z, ShallowColor.W], ["DeepColor"] = [DeepColor.X, DeepColor.Y, DeepColor.Z, DeepColor.W],
            ["FoamColor"] = [FoamColor.X, FoamColor.Y, FoamColor.Z, FoamColor.W],
            ["Clarity"] = [Clarity], ["Opacity"] = [Opacity], ["ShoreFade"] = [ShoreFade], ["FoamAmount"] = [FoamAmount], ["FoamShoreWidth"] = [FoamShoreWidth],
            ["Reflection"] = [Reflection], ["ReflectionDistance"] = [Math.Clamp(ReflectionDistance, 10, 5000)], ["RippleDistance"] = [Math.Clamp(RippleDistance, 20, 2000)], ["Glitter"] = [Glitter], ["Ripples"] = [Ripples], ["Scatter"] = [Scatter], ["Smoothness"] = [Smoothness],
            ["MapRect"] = [_mapRect.X, _mapRect.Y, _mapRect.Z, _mapRect.W], ["MapDepth"] = [DeepestDepth], ["Bounded"] = [Bounded ? 1f : 0f],
            ["Shoaling"] = [Math.Clamp(Shoaling, 0, 1)], ["ShoalDepth"] = [ShoalDepth], ["Seabed"] = [Seabed ? 1f : 0f], ["Murk"] = [Math.Clamp(Murk, 0, 1)], ["MurkColor"] = [MurkColor.X, MurkColor.Y, MurkColor.Z, MurkColor.W],
        };
        var textures = _mapsKey is null ? new Dictionary<string, string>() : new() { ["DepthMap"] = _mapsKey };
        p["MapTexels"] = [_maps?.Width / 2 ?? 256];
        p["Spectral"] = [0];
        if (Model == WaveModel.Spectral)
        {
            var sea = Sea;
            p["Spectral"] = [1];
            p["Cells"] = [Cells]; p["Tile0"] = [sea.TileSize(0)]; p["Tile1"] = [sea.TileSize(1)]; p["Texels"] = [sea.Resolution];
            // Ripples: at the usual 0.6 this is about 0.18, how steep a breeze makes the small waves; a dead calm hardly any.
            p["FineGain"] = [0.3f * Math.Clamp(Ripples, 0, 2) * (0.35f + 0.65f * Maths.SmoothStep(0, 0.35f, waves.Amplitude)) / MathF.Max(sea.FineSteepness, 1e-4f)];
            textures["Push0"] = sea.DisplacementKey(0); textures["Slope0"] = sea.SlopeKey(0);
            textures["Push1"] = sea.DisplacementKey(1);                  // the short waves' slopes ride in the long waves' picture
        }
        p["WakeRect"] = [0, 0, 0, 0];
        if (Wake is { Active: true } wake)
        {
            var r = wake.Rect;
            p["WakeRect"] = [r.X, r.Y, r.Z, r.W];
            textures["WakeMap"] = wake.Key;
        }
        var settings = new ShaderLayer { Shader = "Water", Properties = p, Textures = textures };
        _field.Set(Grid(Cells));
        return [new InstanceLayer(settings, false, true, _field, 0)];
    }

    /// <summary>The depth, in metres, the depth picture's second channel counts up to.</summary>
    protected virtual float DeepestDepth => MaxDepth;

    /// <summary>Whether the depth picture's third channel says which places the water is in (a lake in a basin), so the shader leaves the rest dry.</summary>
    protected virtual bool Bounded => false;

    /// <summary>The triangles the surface has, and whether it was in view last frame (for the Inspector).</summary>
    [JsonIgnore, Hide] public int Triangles => Grid(Cells).TriangleCount;
    [JsonIgnore, Hide] public bool WasDrawn => _field.DrawnLast > 0;
}

/// <summary>The one copy of the surface mesh that is drawn: the water's own place, or for an ocean one that follows the camera.</summary>
internal sealed class WaterField(Water owner) : InstanceField
{
    Mesh? _mesh;
    readonly Matrix4x4[] _buffer = new Matrix4x4[1];

    public void Set(Mesh mesh) => _mesh = mesh;

    public override int Count => 1;
    public override bool IsEmpty => _mesh is null;

    public override ReadOnlySpan<InstanceDraw> Visible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        DrawnLast = 0;
        if (_mesh is null) return default;
        var (matrix, min, max) = owner.Placement(camera);
        if (!owner.Infinite && !frustum.Intersects(min - frustumOrigin, max - frustumOrigin)) return default;
        _buffer[0] = matrix;
        DrawnLast = 1;
        TrianglesLast = _mesh.TriangleCount;
        return new[] { new InstanceDraw(_mesh, _buffer, 1, 0) };
    }

    // Water casts no shadows.
    public override ReadOnlySpan<InstanceDraw> Near(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => default;
    public override InstanceDraw[] NearCopy(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => [];
}
