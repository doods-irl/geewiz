using System.Numerics;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Where particles are born.</summary>
public enum ParticleEmitterShape
{
    /// <summary>One spot, shooting every way.</summary>
    Point,
    /// <summary>Inside a ball, moving outwards.</summary>
    Sphere,
    /// <summary>Inside the top half of a ball, moving outwards.</summary>
    Hemisphere,
    /// <summary>From a disc, fanning out upwards by the cone's angle.</summary>
    Cone,
    /// <summary>Anywhere in a box, moving up.</summary>
    Box,
    /// <summary>On a flat disc, moving outwards along it.</summary>
    Circle,
}

/// <summary>How particles are drawn onto what's behind them.</summary>
public enum ParticleBlend
{
    /// <summary>Over it, hiding what's behind by their opacity: smoke, dust, rain.</summary>
    Alpha,
    /// <summary>Added to it: fire, sparks, magic, glows.</summary>
    Additive,
}

/// <summary>Whether a particle moves with its object once it has left it.</summary>
public enum ParticleSpace
{
    /// <summary>Left behind where it was born, as the object moves on (smoke from a moving car).</summary>
    World,
    /// <summary>Carried along with the object (a glow around a lamp).</summary>
    Local,
}

public enum ParticleFacing
{
    /// <summary>Squares that always face the camera.</summary>
    Billboard,
    /// <summary>Stretched along their movement: sparks, rain, streaks.</summary>
    Stretched,
}

/// <summary>The picture on a particle when it has no texture.</summary>
public enum ParticleSprite
{
    /// <summary>A round blob fading to nothing at its edge.</summary>
    Soft,
    /// <summary>A round disc with a soft edge.</summary>
    Circle,
    /// <summary>A plain square.</summary>
    Square,
}

/// <summary>Ready-made effects to start from.</summary>
public enum ParticlePreset { Fire, Smoke, Sparks, Explosion, Rain, Snow, Magic, Fountain }

/// <summary>One particle, ready to draw.</summary>
/// <param name="Position">World position.</param>
/// <param name="Size">Edge length in metres.</param>
/// <param name="Color">Colour and opacity (sRGB, 0..1).</param>
/// <param name="Velocity">World velocity (for stretching).</param>
/// <param name="Rotation">Radians, turning it on screen.</param>
/// <param name="Frame">Which picture of a sprite sheet.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public readonly record struct ParticleInstance(Vector3 Position, float Size, Vector4 Color, Vector3 Velocity, float Rotation, float Frame, Vector3 Padding = default);

/// <summary>A system's particles for one frame: what to draw, and how.</summary>
public sealed record ParticleBatch(ParticleInstance[] Instances, int Count, ParticleBlend Blend, ParticleFacing Facing, ParticleSprite Sprite,
    string? Texture, int Columns, int Rows, float Stretch, float Intensity, Vector3 Right, Vector3 Up)
{
    /// <summary>For a system simulated on the graphics card: the work to hand it (then <see cref="Instances"/> is empty).</summary>
    public GpuParticleWork? Gpu { get; init; }
}

/// <summary>One particle as the graphics card keeps it: 16 floats, the layout its simulation reads and writes.</summary>
public struct GpuParticle
{
    public Vector3 Position;
    public float Age;
    public Vector3 Velocity;
    public float Life;
    public float Size, Rotation, Spin, Frame;
    public Vector4 Color;
}

/// <summary>
/// What a system simulated on the graphics card hands the renderer: the particles born since it last ran (each with the slot of the ring it goes in), how long to move everything
/// on by, and how they move and change as they age. The renderer takes the births and the time when it next draws, so a system drawn several times a frame (reflections) moves once.
/// </summary>
public sealed class GpuParticleWork
{
    /// <summary>Slots in the ring: the most alive at once.</summary>
    public int Capacity { get; internal set; }

    /// <summary>Counts up each time the system moves on, so the renderer moves the particles once for each.</summary>
    public int Step { get; internal set; }

    /// <summary>Counts up when the system is cleared: every slot is emptied.</summary>
    public int Generation { get; internal set; }

    /// <summary>Seconds to move the particles on by (since the renderer last took them).</summary>
    public float Seconds { get; internal set; }

    public List<(int Slot, GpuParticle Particle)> Births { get; } = [];

    // How they move: the pull (world or local, as they live), drag per second, turbulence and its scale, the time (for the turbulence), and water they die in (below a height).
    public Vector3 Gravity { get; internal set; }
    public float Drag { get; internal set; }
    public float Turbulence { get; internal set; }
    public float TurbulenceFrequency { get; internal set; }
    public float Time { get; internal set; }
    public float WaterLevel { get; internal set; } = float.NegativeInfinity;

    // How they look as they age: 64 steps of colour (multiplied in, or blended to EndColor) and size, from birth to death.
    public float[] ColorOverLife { get; internal set; } = [];
    public float[] SizeOverLife { get; internal set; } = [];
    public bool MultiplyColor { get; internal set; }
    public Vector4 EndColor { get; internal set; }
    public float FadeIn { get; internal set; }
    public bool AnimateFrames { get; internal set; }
    public Vector3 Tint { get; internal set; } = Vector3.One;

    /// <summary>Local systems live in the object's space: this places them in the world.</summary>
    public Matrix4x4 World { get; internal set; } = Matrix4x4.Identity;

    /// <summary>The renderer has taken the births and the time.</summary>
    public void Taken()
    {
        Births.Clear();
        Seconds = 0;
    }
}

/// <summary>
/// Emits and moves many small pictures: fire, smoke, sparks, rain, magic. Each particle is born at the object, lives for a
/// moment, changes size and colour as it ages and fades away. Starts with the game (Play On Awake); scripts call
/// <c>Get&lt;ParticleSystem&gt;().Play()</c>, <c>Stop()</c> and <c>Emit(count)</c>. Pick a <see cref="ApplyPreset">preset</see> to begin with.
/// </summary>
public sealed class ParticleSystem : Component
{
    // ---------------------------------------------------------------- playback

    /// <summary>How long one round of emission lasts, in seconds (then it repeats if Loop is on).</summary>
    public float Duration { get; set; } = 5f;

    public bool Loop { get; set; } = true;

    public bool PlayOnAwake { get; set; } = true;

    /// <summary>Starts as if it had already been running for a full Duration (looping systems only).</summary>
    public bool Prewarm { get; set; }

    /// <summary>How fast time passes for it: 2 is double speed.</summary>
    public float PlaybackSpeed { get; set; } = 1f;

    /// <summary>No more than this many alive at once.</summary>
    public int MaxParticles { get; set; } = 1000;

    /// <summary>Random numbers start here: the same seed gives the same effect every time. 0: different each time.</summary>
    public int Seed { get; set; }

    /// <summary>Removes the object when it has finished (a system that doesn't loop, once its last particle is gone).</summary>
    public bool DestroyWhenFinished { get; set; }

    public ParticleSpace Space { get; set; } = ParticleSpace.World;

    // ---------------------------------------------------------------- emission

    /// <summary>New particles per second.</summary>
    public float Rate { get; set; } = 20f;

    /// <summary>Extra particles all at once, at <see cref="BurstTime"/> in each round.</summary>
    public int BurstCount { get; set; }

    public float BurstTime { get; set; }

    // ---------------------------------------------------------------- shape

    public ParticleEmitterShape Shape { get; set; } = ParticleEmitterShape.Cone;

    /// <summary>Of the ball, disc or cone's base, in metres.</summary>
    public float ShapeRadius { get; set; } = 0.3f;

    /// <summary>Cone: how far from straight up particles may stray, in degrees.</summary>
    public float ShapeAngle { get; set; } = 25f;

    /// <summary>Box: its size in metres.</summary>
    public Vector3 ShapeSize { get; set; } = new(1, 1, 1);

    // ---------------------------------------------------------------- at birth

    public float LifetimeMin { get; set; } = 1f;
    public float LifetimeMax { get; set; } = 2f;

    /// <summary>A particle is gone once it is under a lake, ocean or river (rain, which stops at the surface).</summary>
    public bool DiesInWater { get; set; }

    /// <summary>Metres per second.</summary>
    public float SpeedMin { get; set; } = 1f;
    public float SpeedMax { get; set; } = 2f;

    /// <summary>Edge length of a particle, in metres.</summary>
    public float SizeMin { get; set; } = 0.2f;
    public float SizeMax { get; set; } = 0.3f;

    /// <summary>Each particle's colour is somewhere between these two.</summary>
    public Vector4 StartColor { get; set; } = Vector4.One;
    public Vector4 StartColor2 { get; set; } = Vector4.One;

    /// <summary>Turning when born, in degrees.</summary>
    public float RotationMin { get; set; }
    public float RotationMax { get; set; } = 360f;

    /// <summary>Turning speed, degrees per second.</summary>
    public float SpinMin { get; set; }
    public float SpinMax { get; set; }

    // ---------------------------------------------------------------- over a lifetime

    /// <summary>Size at the end of its life, as a multiple of its starting size.</summary>
    public float EndSize { get; set; } = 1f;

    /// <summary>Colour (and opacity) at the end of its life: it blends from its start colour to this.</summary>
    public Vector4 EndColor { get; set; } = new(1, 1, 1, 0);

    /// <summary>
    /// Size over its life as a multiple of its starting size (0..1 along its life). Null: a straight line from 1 to <see cref="EndSize"/>.
    /// Set it for growing and shrinking, pulses and the like.
    /// </summary>
    public Curve? SizeOverLife { get; set; }

    /// <summary>
    /// A colour (and opacity) that multiplies its start colour along its life. Null: a blend from the start colour to <see cref="EndColor"/>.
    /// </summary>
    public Gradient? ColorOverLife { get; set; }

    /// <summary>The size curve in use: <see cref="SizeOverLife"/>, or the straight line <see cref="EndSize"/> stands for.</summary>
    public Curve EffectiveSizeCurve() => SizeOverLife ?? Curve.Linear(1, EndSize);

    /// <summary>
    /// The colour gradient in use: <see cref="ColorOverLife"/>, or the blend <see cref="EndColor"/> stands for, worked out
    /// against the average start colour (as far as a multiplier up to 1 can say).
    /// </summary>
    public Gradient EffectiveColorGradient()
    {
        if (ColorOverLife is { } own) return own;
        var start = (StartColor + StartColor2) / 2;
        static float Ratio(float end, float from) => from < 0.01f ? (end < 0.01f ? 0 : 1) : Math.Clamp(end / from, 0, 1);
        return Gradient.Fade(Vector4.One, new Vector4(Ratio(EndColor.X, start.X), Ratio(EndColor.Y, start.Y), Ratio(EndColor.Z, start.Z), Ratio(EndColor.W, start.W)));
    }

    /// <summary>Fades in over this share of its life (0: starts at full opacity).</summary>
    public float FadeIn { get; set; } = 0.05f;

    /// <summary>1 falls like physics objects do, 0 floats, below 0 rises (smoke, fire).</summary>
    public float Gravity { get; set; }

    /// <summary>Slows it down: higher stops sooner.</summary>
    public float Drag { get; set; }

    /// <summary>Pushes it about on swirly noise, in metres per second squared.</summary>
    public float Turbulence { get; set; }

    /// <summary>Size of the swirls: smaller is busier.</summary>
    public float TurbulenceScale { get; set; } = 1f;

    // ---------------------------------------------------------------- drawing

    public ParticleBlend Blend { get; set; } = ParticleBlend.Alpha;

    public ParticleSprite Sprite { get; set; } = ParticleSprite.Soft;

    /// <summary>An image in the project (e.g. "Assets/Textures/Spark.png") instead of the built-in sprite; its alpha shapes the particle.</summary>
    public string? Texture { get; set; }

    /// <summary>The image as a grid of pictures (a flipbook): how many across and down.</summary>
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;

    /// <summary>Play the flipbook once over each particle's life (off: each particle keeps one random picture).</summary>
    public bool AnimateFrames { get; set; } = true;

    public ParticleFacing Facing { get; set; }

    /// <summary>Stretched: extra length for each metre per second of speed.</summary>
    public float Stretch { get; set; } = 0.1f;

    /// <summary>Brightness: above 1 glows (and blooms, with a bloom effect on).</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>Lit by the scene's light and ambient (smoke at night is dark); off: always as bright as its colour.</summary>
    public bool Lit { get; set; }

    /// <summary>
    /// Move the particles on the graphics card: hundreds of thousands at once (rain, snow, dust, sparks) for little cost. They are not sorted, so they suit additive blending or
    /// small, similar particles best; they die in water only below the sea's level, and scripts can't read them back.
    /// </summary>
    public bool Gpu { get; set; }

    // ---------------------------------------------------------------- state

    struct Particle
    {
        public Vector3 Position, Velocity;
        public float Age, Life, Size, Rotation, Spin, Frame;
        public Vector4 Color;
    }

    Particle[] _particles = new Particle[64];
    int _count;
    float _time, _carry, _elapsed;
    bool _emitting, _burstDone, _started;
    Random _random = new();
    Vector3? _lastOrigin;

    /// <summary>How many are alive.</summary>
    [JsonIgnore, Hide] public int ParticleCount => Gpu ? GpuAlive() : _count;

    /// <summary>Making new ones (it hasn't stopped or run out its Duration).</summary>
    [JsonIgnore, Hide] public bool IsEmitting => _emitting;

    /// <summary>Emitting, or with particles still fading out.</summary>
    [JsonIgnore, Hide] public bool IsPlaying => _emitting || (Gpu ? _elapsed < _gpuLastDeath : _count > 0);

    /// <summary>Seconds into the current round of emission.</summary>
    [JsonIgnore, Hide] public float PlayTime => _time;

    /// <summary>It has been started at least once (Play On Awake is only used the first time).</summary>
    [JsonIgnore, Hide] internal bool Started => _started;

    // ---------------------------------------------------------------- what scripts do

    /// <summary>Starts emitting from the beginning (what's alive carries on).</summary>
    public void Play()
    {
        _started = true;
        _emitting = true;
        _time = _carry = 0;
        _burstDone = false;
        _lastOrigin = null;
        _random = Seed != 0 ? new Random(Seed) : new Random();
        if (Prewarm && Loop)
            for (var t = 0f; t < Duration; t += 1f / 30) Step(1f / 30, null);
    }

    /// <summary>Stops making new particles; the ones alive fade out.</summary>
    public void Stop() => _emitting = false;

    /// <summary>Removes every particle at once.</summary>
    public void Clear()
    {
        _count = 0;
        ClearGpu();
    }

    /// <summary>Stops, and removes every particle.</summary>
    public void StopAndClear()
    {
        _emitting = false;
        _count = 0;
        ClearGpu();
    }

    /// <summary>Makes <paramref name="count"/> particles right now, whether or not it's emitting.</summary>
    public void Emit(int count)
    {
        _started = true;
        var origin = OriginMatrix();
        for (var i = 0; i < count; i++) Birth(origin, origin.Translation, 0);
    }

    /// <summary>Plays a one-off effect at a place in the running game; it removes itself when it's done.</summary>
    public static ParticleSystem? Spawn(ParticlePreset preset, Vector3 position)
    {
        if (ScriptRunner.ActiveScene is not { } scene) return null;
        var entity = new Entity { Name = preset.ToString() };
        entity.Transform.Position = position;
        var system = new ParticleSystem();
        system.ApplyPreset(preset);
        system.Loop = false;
        system.DestroyWhenFinished = true;
        entity.Add(system);
        scene.Attach(entity, null);
        return system;
    }

    // ---------------------------------------------------------------- presets

    /// <summary>Sets every setting to a ready-made effect (the drawing and everything else, except Play On Awake and Space).</summary>
    public void ApplyPreset(ParticlePreset preset)
    {
        var playOnAwake = PlayOnAwake;
        var space = Space;
        CopySettings(new ParticleSystem());
        PlayOnAwake = playOnAwake;
        switch (preset)
        {
            case ParticlePreset.Fire:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius, ShapeAngle) = (40, 0.6f, 1.1f, 0.8f, 1.6f, ParticleEmitterShape.Cone, 0.25f, 8);
                (SizeMin, SizeMax, SpinMin, SpinMax) = (0.5f, 0.9f, -40, 40);
                (StartColor, StartColor2, EndColor, EndSize, FadeIn) = (new(1, 0.65f, 0.15f, 1), new(1, 0.35f, 0.05f, 1), new(0.6f, 0.05f, 0, 0), 0.3f, 0.08f);
                (Gravity, Drag, Turbulence, TurbulenceScale, Blend, Intensity) = (-0.15f, 0.4f, 1.2f, 1.2f, ParticleBlend.Additive, 1.6f);
                break;
            case ParticlePreset.Smoke:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius, ShapeAngle) = (12, 2.5f, 4f, 0.4f, 0.8f, ParticleEmitterShape.Cone, 0.3f, 12);
                (SizeMin, SizeMax, SpinMin, SpinMax) = (0.6f, 1f, -20, 20);
                (StartColor, StartColor2, EndColor, EndSize, FadeIn) = (new(0.45f, 0.45f, 0.47f, 0.55f), new(0.3f, 0.3f, 0.32f, 0.5f), new(0.5f, 0.5f, 0.52f, 0), 3f, 0.15f);
                (Gravity, Drag, Turbulence, TurbulenceScale, Blend, Lit) = (-0.05f, 0.3f, 0.8f, 0.8f, ParticleBlend.Alpha, true);
                break;
            case ParticlePreset.Sparks:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius, ShapeAngle) = (25, 0.6f, 1.2f, 3f, 6f, ParticleEmitterShape.Cone, 0.05f, 35);
                (SizeMin, SizeMax) = (0.05f, 0.1f);
                (StartColor, StartColor2, EndColor, FadeIn) = (new(1, 0.85f, 0.4f, 1), new(1, 0.6f, 0.2f, 1), new(1, 0.3f, 0.05f, 0), 0f);
                (Gravity, Drag, Facing, Stretch, Blend, Intensity) = (1f, 0.1f, ParticleFacing.Stretched, 0.08f, ParticleBlend.Additive, 2.5f);
                break;
            case ParticlePreset.Explosion:
                (Duration, Loop, Rate, BurstCount, BurstTime) = (0.3f, false, 0, 60, 0);
                (LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius) = (0.5f, 1.1f, 3f, 9f, ParticleEmitterShape.Sphere, 0.2f);
                (SizeMin, SizeMax, EndSize) = (0.6f, 1.2f, 2.2f);
                (StartColor, StartColor2, EndColor, FadeIn) = (new(1, 0.7f, 0.25f, 1), new(1, 0.45f, 0.1f, 1), new(0.25f, 0.1f, 0.05f, 0), 0f);
                (Drag, Turbulence, Blend, Intensity) = (2.2f, 0.5f, ParticleBlend.Additive, 1.8f);
                break;
            case ParticlePreset.Rain:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeSize) = (400, 0.8f, 1f, 0, 0, ParticleEmitterShape.Box, new Vector3(20, 0.1f, 20));
                (SizeMin, SizeMax, RotationMin, RotationMax) = (0.04f, 0.05f, 0, 0);
                (StartColor, StartColor2, EndColor, FadeIn) = (new(0.7f, 0.8f, 1, 0.5f), new(0.8f, 0.9f, 1, 0.4f), new(0.8f, 0.9f, 1, 0.3f), 0f);
                (Gravity, Facing, Stretch, Sprite) = (2.5f, ParticleFacing.Stretched, 0.06f, ParticleSprite.Circle);
                DiesInWater = true;
                break;
            case ParticlePreset.Snow:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeSize) = (120, 6f, 9f, 0, 0, ParticleEmitterShape.Box, new Vector3(16, 0.1f, 16));
                (SizeMin, SizeMax, SpinMin, SpinMax) = (0.05f, 0.1f, -30, 30);
                (StartColor, StartColor2, EndColor, FadeIn) = (new(1, 1, 1, 0.9f), new(0.9f, 0.95f, 1, 0.8f), new(1, 1, 1, 0.6f), 0.05f);
                (Gravity, Drag, Turbulence, TurbulenceScale) = (0.04f, 0.5f, 0.6f, 0.7f);
                break;
            case ParticlePreset.Magic:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius) = (30, 1.2f, 2f, 0.3f, 0.9f, ParticleEmitterShape.Sphere, 0.5f);
                (SizeMin, SizeMax) = (0.08f, 0.16f);
                (StartColor, StartColor2, EndColor, FadeIn, EndSize) = (new(0.5f, 0.7f, 1, 1), new(0.9f, 0.5f, 1, 1), new(1, 1, 1, 0), 0.15f, 0.2f);
                (Gravity, Turbulence, TurbulenceScale, Blend, Intensity) = (-0.1f, 1.5f, 1.5f, ParticleBlend.Additive, 2.5f);
                break;
            case ParticlePreset.Fountain:
                (Rate, LifetimeMin, LifetimeMax, SpeedMin, SpeedMax, Shape, ShapeRadius, ShapeAngle) = (120, 1.6f, 2f, 5f, 6.5f, ParticleEmitterShape.Cone, 0.05f, 10);
                (SizeMin, SizeMax, RotationMin, RotationMax) = (0.06f, 0.1f, 0, 0);
                (StartColor, StartColor2, EndColor, FadeIn) = (new(0.6f, 0.8f, 1, 0.8f), new(0.7f, 0.85f, 1, 0.7f), new(0.8f, 0.9f, 1, 0), 0f);
                (Gravity, Sprite) = (1f, ParticleSprite.Circle);
                break;
        }
        Space = space;
    }

    /// <summary>Copies every saved setting from another system (not its particles).</summary>
    public void CopySettings(ParticleSystem other)
    {
        foreach (var property in SettingProperties)
            property.SetValue(this, property.GetValue(other) switch { Curve c => c.Clone(), Gradient g => g.Clone(), var v => v }); // not shared
    }

    static readonly PropertyInfo[] SettingProperties = typeof(ParticleSystem).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null && p.DeclaringType == typeof(ParticleSystem)).ToArray();

    // ---------------------------------------------------------------- simulation

    /// <summary>The emitter's place: the object's world matrix (with its scale, so a bigger object has a bigger shape).</summary>
    Matrix4x4 OriginMatrix() => Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity;

    /// <summary>
    /// Moves time on: births, ageing, movement and deaths. <paramref name="seconds"/> is real time; the system's own
    /// <see cref="PlaybackSpeed"/> scales it. Does nothing for a system that isn't playing.
    /// </summary>
    public void Simulate(float seconds)
    {
        if (!IsPlaying || seconds <= 0) return;
        var dt = seconds * Math.Max(PlaybackSpeed, 0);
        // A long step in small ones, so fast things don't skip through their own life.
        var steps = Math.Max(1, (int)MathF.Ceiling(dt / 0.05f));
        var origin = OriginMatrix();
        for (var i = 0; i < steps; i++) Step(dt / steps, origin);
    }

    /// <summary>One small step. With a null origin (prewarm), emits at where the object is now.</summary>
    void Step(float dt, Matrix4x4? emitterAt)
    {
        var origin = emitterAt ?? OriginMatrix();
        _elapsed += dt;
        if (Gpu) GpuWait(dt);
        else Age(dt, origin);

        if (_emitting)
        {
            var previous = _lastOrigin ?? origin.Translation;
            _carry += Math.Max(Rate, 0) * dt;
            var whole = (int)_carry;
            _carry -= whole;

            _time += dt;
            if (!_burstDone && BurstCount > 0 && _time >= BurstTime) { whole += BurstCount; _burstDone = true; }
            for (var i = 0; i < whole && (Gpu || _count < Math.Max(MaxParticles, 0)); i++)
            {
                // Spread across the step, so moving emitters leave a smooth trail and fast rates don't clump.
                var through = (i + 1f) / whole;
                Birth(origin, Vector3.Lerp(previous, origin.Translation, through), dt * (1 - through));
            }
            _lastOrigin = origin.Translation;
            if (_time >= Duration)
            {
                if (Loop) { _time -= Duration; _burstDone = false; }
                else _emitting = false;
            }
        }
    }

    void Age(float dt, Matrix4x4 origin)
    {
        var gravity = Physics.Settings.Gravity * Gravity;
        if (Space == ParticleSpace.Local && Matrix4x4.Decompose(origin, out _, out var rotation, out _))
            gravity = Vector3.Transform(gravity, Quaternion.Inverse(rotation)); // the pull stays downward in the world
        var drag = MathF.Exp(-Math.Max(Drag, 0) * dt);
        var swirl = Math.Max(Turbulence, 0) > 0;
        var frequency = 1f / Math.Max(TurbulenceScale, 0.01f);

        var waters = DiesInWater && Entity?.Scene is { } scene ? WaterSurface.Collect(scene) : [];
        var ceilings = waters.Length == 0 ? [] : waters.Select(Ceiling).ToArray();
        for (var i = 0; i < _count; i++)
        {
            ref var p = ref _particles[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                _particles[i] = _particles[--_count];
                i--;
                continue;
            }
            p.Velocity += gravity * dt;
            if (Drag > 0) p.Velocity *= drag;
            if (swirl)
            {
                var at = p.Position * frequency;
                var t = _elapsed * 0.6f;
                p.Velocity += new Vector3(Noise.Perlin(at.X, at.Y + 11.3f, t), Noise.Perlin(at.Y, at.Z + 27.9f, t + 3.1f), Noise.Perlin(at.Z, at.X + 5.7f, t + 7.7f)) * Turbulence * dt * 2f;
            }
            p.Position += p.Velocity * dt;
            if (waters.Length > 0)
            {
                var at = Space == ParticleSpace.Local ? Vector3.Transform(p.Position, origin) : p.Position;
                if (Submerged(waters, ceilings, at)) p.Age = p.Life; // gone at the next step
            }
            p.Rotation += p.Spin * dt;
        }
    }

    /// <summary>The height a water cannot reach above, where that is cheap to know: asking a sea its height is not, so it is only asked about what is low enough.</summary>
    static float Ceiling(IWaterSurface surface) =>
        surface is Water water ? water.Level + 1 + water.Waves.Amplitude * 3 : float.PositiveInfinity; // a river or a flood can be anywhere

    static bool Submerged(IWaterSurface[] waters, float[] ceilings, Vector3 at)
    {
        for (var i = 0; i < waters.Length; i++)
            if (at.Y < ceilings[i] && waters[i].Contains(at) && at.Y < waters[i].HeightAt(at)) return true;
        return false;
    }

    float Range(float a, float b) => a + (b - a) * (float)_random.NextDouble();

    Vector3 OnSphere()
    {
        var z = Range(-1, 1);
        var a = Range(0, MathF.Tau);
        var r = MathF.Sqrt(1 - z * z);
        return new Vector3(r * MathF.Cos(a), z, r * MathF.Sin(a));
    }

    /// <summary>Makes one particle, <paramref name="head"/> seconds old already (born earlier in the step).</summary>
    void Birth(Matrix4x4 origin, Vector3 emitterPosition, float head)
    {
        if (!Gpu)
        {
            if (_count >= Math.Max(MaxParticles, 0)) return;
            if (_count == _particles.Length) Array.Resize(ref _particles, Math.Min(_particles.Length * 2, Math.Max(MaxParticles, 64)));
            if (_count >= _particles.Length) return;
        }

        // Where, and which way, in the emitter's own space.
        Vector3 position, direction;
        var radius = Math.Max(ShapeRadius, 0);
        switch (Shape)
        {
            case ParticleEmitterShape.Sphere:
                direction = OnSphere();
                position = direction * radius * MathF.Cbrt((float)_random.NextDouble());
                break;
            case ParticleEmitterShape.Hemisphere:
                direction = OnSphere();
                if (direction.Y < 0) direction.Y = -direction.Y;
                position = direction * radius * MathF.Cbrt((float)_random.NextDouble());
                break;
            case ParticleEmitterShape.Cone:
            {
                var a = Range(0, MathF.Tau);
                var disc = radius * MathF.Sqrt((float)_random.NextDouble());
                position = new Vector3(disc * MathF.Cos(a), 0, disc * MathF.Sin(a));
                var tilt = float.DegreesToRadians(Math.Clamp(ShapeAngle, 0, 89)) * (float)_random.NextDouble();
                var around = Range(0, MathF.Tau);
                direction = new Vector3(MathF.Sin(tilt) * MathF.Cos(around), MathF.Cos(tilt), MathF.Sin(tilt) * MathF.Sin(around));
                break;
            }
            case ParticleEmitterShape.Box:
                position = new Vector3(Range(-0.5f, 0.5f), Range(-0.5f, 0.5f), Range(-0.5f, 0.5f)) * ShapeSize;
                direction = Vector3.UnitY;
                break;
            case ParticleEmitterShape.Circle:
            {
                var a = Range(0, MathF.Tau);
                var disc = radius * MathF.Sqrt((float)_random.NextDouble());
                position = new Vector3(disc * MathF.Cos(a), 0, disc * MathF.Sin(a));
                direction = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                break;
            }
            default:
                position = Vector3.Zero;
                direction = OnSphere();
                break;
        }

        var speed = Range(SpeedMin, SpeedMax);
        var local = Space == ParticleSpace.Local;
        Vector3 worldPosition, velocity;
        if (local)
        {
            worldPosition = position;
            velocity = direction * speed;
        }
        else
        {
            // Through the object's whole transform, but placed at where the object was when this one was born.
            var moved = origin;
            moved.Translation = emitterPosition;
            worldPosition = Vector3.Transform(position, moved);
            velocity = Vector3.TransformNormal(direction, origin);
            velocity = velocity.LengthSquared() > 1e-12f ? Vector3.Normalize(velocity) * speed : Vector3.Zero;
        }

        var life = Math.Max(Range(LifetimeMin, LifetimeMax), 0.01f);
        var tint = Range(0, 1);
        var born = new Particle
        {
            Position = worldPosition + velocity * head,
            Velocity = velocity,
            Age = head,
            Life = life,
            Size = Math.Max(Range(SizeMin, SizeMax), 0),
            Rotation = float.DegreesToRadians(Range(RotationMin, RotationMax)),
            Spin = float.DegreesToRadians(Range(SpinMin, SpinMax)),
            Frame = (float)_random.NextDouble(),
            Color = Vector4.Lerp(StartColor, StartColor2, tint),
        };
        if (head >= life) return;
        if (Gpu) GpuBirth(born, head);
        else _particles[_count++] = born;
    }

    // ---------------------------------------------------------------- on the graphics card

    GpuParticleWork? _gpu;
    float[] _deaths = [];       // when each slot's particle dies (in this system's time), for counting what is alive
    int _ringHead;
    float _gpuLastDeath, _countedAt = -1;
    int _counted;

    void ClearGpu()
    {
        if (_gpu is null) return;
        _gpu.Generation++;
        _gpu.Taken();
        Array.Clear(_deaths);
        (_gpuLastDeath, _countedAt) = (0, -1);
    }

    int GpuCapacity => Math.Clamp(MaxParticles, 1, 2_000_000);

    GpuParticleWork GpuWork()
    {
        var capacity = GpuCapacity;
        if (_gpu is null || _gpu.Capacity != capacity)
        {
            _gpu ??= new GpuParticleWork();
            _gpu.Capacity = capacity;
            _gpu.Generation++;
            _gpu.Taken();
            _deaths = new float[capacity];
            _ringHead = 0;
        }
        return _gpu;
    }

    /// <summary>The particles wait for the card to move them: the time is added up for it.</summary>
    void GpuWait(float dt)
    {
        var work = GpuWork();
        work.Seconds += dt;
    }

    /// <summary>
    /// Puts a newborn in the next slot of the ring (over whatever was there: when the ring is full, the oldest-born go first). It is set back to where it would have been when the
    /// time the card will add began, so that when the card moves everything on by the whole of that time, it ends up where it should be.
    /// </summary>
    void GpuBirth(Particle p, float head)
    {
        var work = GpuWork();
        var back = work.Seconds;
        var slot = _ringHead;
        _ringHead = (_ringHead + 1) % work.Capacity;
        _deaths[slot] = _elapsed - head + p.Life;
        _gpuLastDeath = MathF.Max(_gpuLastDeath, _deaths[slot]);
        if (work.Births.Count >= work.Capacity) work.Births.RemoveAt(0);
        work.Births.Add((slot, new GpuParticle
        {
            Position = p.Position - p.Velocity * back, Age = p.Age - back, Velocity = p.Velocity, Life = p.Life,
            Size = p.Size, Rotation = p.Rotation - p.Spin * back, Spin = p.Spin, Frame = p.Frame, Color = p.Color,
        }));
    }

    int GpuAlive()
    {
        if (_countedAt == _elapsed) return _counted;
        var alive = 0;
        foreach (var death in _deaths) if (death > _elapsed) alive++;
        (_countedAt, _counted) = (_elapsed, alive);
        return alive;
    }

    /// <summary>Hands the card its work for this frame: the births and time so far, and how particles move and look now.</summary>
    ParticleBatch? GatherGpu(Vector3 right, Vector3 up, Vector3 tint)
    {
        var work = GpuWork();
        var origin = OriginMatrix();
        var gravity = Physics.Settings.Gravity * Gravity;
        if (Space == ParticleSpace.Local && Matrix4x4.Decompose(origin, out _, out var rotation, out _)) gravity = Vector3.Transform(gravity, Quaternion.Inverse(rotation));
        work.Gravity = gravity;
        work.Drag = Math.Max(Drag, 0);
        work.Turbulence = Math.Max(Turbulence, 0);
        work.TurbulenceFrequency = 1f / Math.Max(TurbulenceScale, 0.01f);
        work.Time = _elapsed;
        work.WaterLevel = float.NegativeInfinity;
        if (DiesInWater && Entity?.Scene is { } scene)
            foreach (var water in scene.Active<Water>()) if (water.Enabled && water.Infinite) work.WaterLevel = MathF.Max(work.WaterLevel, water.Level);
        work.World = Space == ParticleSpace.Local ? origin : Matrix4x4.Identity;
        if (Space == ParticleSpace.Local) work.WaterLevel = float.NegativeInfinity; // (a moving frame: water isn't level in it)

        const int Steps = 64;
        if (work.ColorOverLife.Length != Steps * 4) (work.ColorOverLife, work.SizeOverLife) = (new float[Steps * 4], new float[Steps]);
        var gradient = ColorOverLife;
        var curve = SizeOverLife;
        for (var i = 0; i < Steps; i++)
        {
            var t = i / (Steps - 1f);
            var c = gradient?.Evaluate(t) ?? Vector4.One;
            (work.ColorOverLife[i * 4], work.ColorOverLife[i * 4 + 1], work.ColorOverLife[i * 4 + 2], work.ColorOverLife[i * 4 + 3]) = (c.X, c.Y, c.Z, c.W);
            work.SizeOverLife[i] = curve?.Evaluate(t) ?? float.Lerp(1, EndSize, t);
        }
        work.MultiplyColor = gradient is not null;
        work.EndColor = EndColor;
        work.FadeIn = Math.Max(FadeIn, 0);
        work.AnimateFrames = AnimateFrames;
        work.Tint = tint;
        work.Step++;
        return new ParticleBatch([], Math.Max(GpuAlive(), 1), Blend, Facing, Sprite, Texture, Math.Max(1, Columns), Math.Max(1, Rows),
            Math.Max(Stretch, 0), Math.Max(Intensity, 0), right, up) { Gpu = work };
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>
    /// The particles as drawn: world positions, sizes and colours at their age. Alpha-blended ones come back from far to near.
    /// </summary>
    public ParticleBatch? Gather(Vector3 cameraPosition, Vector3 right, Vector3 up, Vector3 tint)
    {
        if (Gpu) return IsPlaying || _gpu is { Births.Count: > 0 } ? GatherGpu(right, up, tint) : null;
        if (_count == 0) return null;
        var world = Space == ParticleSpace.Local ? OriginMatrix() : Matrix4x4.Identity;
        var frames = Math.Max(1, Columns) * Math.Max(1, Rows);
        var instances = new ParticleInstance[_count];
        for (var i = 0; i < _count; i++)
        {
            var p = _particles[i];
            var t = Math.Clamp(p.Age / p.Life, 0, 1);
            var color = ColorOverLife is { } gradient ? p.Color * gradient.Evaluate(t) : Vector4.Lerp(p.Color, EndColor, t);
            if (FadeIn > 0 && t < FadeIn) color.W *= t / FadeIn;
            color = new Vector4(color.X * tint.X, color.Y * tint.Y, color.Z * tint.Z, color.W);
            var frame = frames > 1 ? AnimateFrames ? MathF.Min(MathF.Floor(t * frames), frames - 1) : MathF.Floor(p.Frame * frames) : 0;
            var position = Space == ParticleSpace.Local ? Vector3.Transform(p.Position, world) : p.Position;
            var velocity = Space == ParticleSpace.Local ? Vector3.TransformNormal(p.Velocity, world) : p.Velocity;
            instances[i] = new ParticleInstance(position, p.Size * (SizeOverLife is { } curve ? curve.Evaluate(t) : float.Lerp(1, EndSize, t)), color, velocity, p.Rotation, frame);
        }
        if (Blend == ParticleBlend.Alpha)
            Array.Sort(instances, (a, b) => Vector3.DistanceSquared(b.Position, cameraPosition).CompareTo(Vector3.DistanceSquared(a.Position, cameraPosition)));
        return new ParticleBatch(instances, instances.Length, Blend, Facing, Sprite, Texture, Math.Max(1, Columns), Math.Max(1, Rows),
            Math.Max(Stretch, 0), Math.Max(Intensity, 0), right, up);
    }

    /// <summary>Each frame of a running game: starts systems that play on awake, moves them all, and removes finished one-offs.</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var entity in scene.All().ToList())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var system in entity.Components.OfType<ParticleSystem>())
            {
                if (!system.Enabled) continue;
                if (!system._started && system.PlayOnAwake) system.Play();
                system.Simulate(seconds);
                if (system.DestroyWhenFinished && system._started && !system.Loop && !system.IsPlaying) ScriptRunner.QueueDestroy(entity);
            }
        }
    }
}
