using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What the ground is made of, to somebody who walks on it.</summary>
public enum Underfoot { Stone, Wood, Metal, Grass, Dirt, Gravel, Sand, Snow, Mud, Water, Carpet }

/// <summary>Says what an object, and everything under it that doesn't say otherwise, is made of. Terrain needs none: it goes by the names of its layers.</summary>
public sealed class GroundIs : Component
{
    public Underfoot Kind { get; set; } = Underfoot.Wood;
}

/// <summary>The sounds of one kind of ground.</summary>
[Serializable]
public sealed class StepSounds
{
    public Underfoot Kind = Underfoot.Stone;
    [SoundFile, Tooltip("One of these at random, never the same twice running")] public List<string> Clips = [];
    [Range(0, 2)] public float Volume = 1;
    public override string ToString() => $"{Kind}";
}

/// <summary>One step: on what, where, how hard (1 at a walk), and whether it was a landing.</summary>
public readonly record struct Footstep(Underfoot Ground, Vector3 At, float Force, bool Landed);

/// <summary>
/// The steps of whoever it is on: heard as they walk, run and land, by what they walk on. It has sounds of its own for every kind of ground; add yours to replace them.
/// Scripts on it can have <c>OnFootstep(Footstep step)</c>.
/// </summary>
public sealed class Footsteps : Component
{
    [Range(0, 2)] public float Volume { get; set; } = .6f;

    /// <summary>Metres from one step to the next. 0: longer the faster they go, as people do.</summary>
    [Min(0)] public float Stride { get; set; }

    /// <summary>Steps come from the animation's events whose name has "step" or "foot" in it, instead of from how far they went.</summary>
    public bool FromAnimation { get; set; }

    /// <summary>What they walk on where nothing says.</summary>
    public Underfoot Otherwise { get; set; } = Underfoot.Stone;

    public List<StepSounds> Sounds { get; set; } = [];

    public string Bus { get; set; } = "Effects";

    Vector3 _at;
    float _gone, _air, _fall;
    bool _known;
    string? _last;

    [JsonIgnore, Hide] public Footstep? Last { get; private set; }
    public event Action<Footstep>? Stepped;

    internal static void UpdateAll(Scene scene, float seconds)
    {
        if (seconds <= 0) return;
        foreach (var steps in scene.Active<Footsteps>().Where(s => s.Enabled).ToList()) steps.Tick(seconds);
    }

    // An animation of the character said a foot came down.
    internal static void Heard(Entity on, string name)
    {
        if (!name.Contains("step", StringComparison.OrdinalIgnoreCase) && !name.Contains("foot", StringComparison.OrdinalIgnoreCase)) return;
        for (var e = on; e is not null; e = e.Parent)
            if (e.Get<Footsteps>() is { } steps) { if (steps is { Enabled: true, FromAnimation: true }) steps.Step(steps.Speed / 3.5f); return; }
    }

    /// <summary>How fast it goes over the ground now, in metres a second.</summary>
    [JsonIgnore, Hide] public float Speed { get; private set; }

    void Tick(float seconds)
    {
        var body = Entity!.Get<CharacterController>();
        var feet = body?.Feet ?? Entity.Transform.WorldPosition();
        var went = feet - _at;
        _at = feet;
        if (!_known || went.Length() > 3) { (_known, _gone) = (true, 0); return; }         // (just made, or put somewhere else)
        var flat = new Vector2(went.X, went.Z).Length();
        Speed += (flat / seconds - Speed) * MathF.Min(1, seconds * 12);
        if (body is { IsGrounded: false })
        {
            _air += seconds;
            _fall = MathF.Max(_fall, -went.Y / seconds);
            return;
        }
        if (_air > .25f)
        {
            Step(Math.Clamp(_fall / 4, .8f, 2.5f), landed: true);
            _gone = 0;
        }
        (_air, _fall) = (0, 0);
        if (FromAnimation) return;
        if (Speed < .3f) { _gone = MathF.Min(_gone, Length(1) * .6f); return; }     // (the first step comes soon after they set off)
        _gone += flat;
        if (_gone < Length(Speed)) return;
        _gone = 0;
        Step(Speed / 3.5f);
    }

    float Length(float speed) => Stride > 0 ? Stride : Math.Clamp(.55f + speed * .17f, .6f, 2.2f);

    /// <summary>One step now, on what is under them.</summary>
    public void Step(float force = 1, bool landed = false)
    {
        if (Entity?.Scene is not { } scene) return;
        var at = Entity.Get<CharacterController>()?.Feet ?? Entity.Transform.WorldPosition();
        force = Math.Clamp(force, .25f, 2.5f);
        var step = new Footstep(Under(scene, at), at, force, landed);
        Last = step;
        Play(step);
        Stepped?.Invoke(step);
        ScriptRunner.Send(Entity, "OnFootstep", step);
    }

    void Play(Footstep step)
    {
        var mine = Sounds.FirstOrDefault(s => s.Kind == step.Ground && s.Clips.Any(c => !string.IsNullOrEmpty(c)));
        var clips = mine?.Clips.Where(c => !string.IsNullOrEmpty(c)).ToList() ?? StepNoises.Of(step.Ground);
        var may = clips.Count > 1 ? clips.Where(c => c != _last).ToList() : clips;
        _last = may[Random.Shared.Next(may.Count)];
        Audio.PlayOneShot(_last, step.At, Volume * (mine?.Volume ?? 1) * (.35f + .5f * step.Force), Bus, (step.Landed ? .85f : 1) * (.93f + Random.Shared.NextSingle() * .14f));
    }

    /// <summary>What the ground is at a place.</summary>
    public Underfoot Under(Scene scene, Vector3 at)
    {
        if (WaterSurface.At(scene, at) is { } water && water.HeightAt(at) > at.Y + .03f) return Underfoot.Water;
        var on = Physics.Raycast(at + new Vector3(0, .4f, 0), -Vector3.UnitY, out var hit, 1.2f, ignore: Entity) ? hit.Entity : null;
        for (var e = on; e is not null; e = e.Parent) if (e.Get<GroundIs>() is { Enabled: true } says) return says.Kind;
        if (on?.Get<Terrain>() is not { } land) return Otherwise;
        return Of(land, at) ?? Otherwise;
    }

    static Underfoot? Of(Terrain land, Vector3 at)
    {
        if (!Matrix4x4.Invert(land.Entity!.Transform.WorldMatrix(), out var into)) return null;
        var local = Vector3.Transform(at, into);
        Span<float> weights = stackalloc float[TerrainData.MaxLayers];
        var count = Math.Min(land.WeightsAtLocal(local.X, local.Z, weights), land.Layers.Count);
        Dictionary<Underfoot, float> sum = [];
        for (var i = 0; i < count; i++) if (weights[i] > 0 && Named(land.Layers[i].Name) is { } kind) sum[kind] = sum.GetValueOrDefault(kind) + weights[i];
        return sum.Count == 0 ? null : sum.MaxBy(s => s.Value).Key;
    }

    /// <summary>The kind of ground a name speaks of ("Wet Grass 2"), or null.</summary>
    public static Underfoot? Named(string name)
    {
        foreach (var (word, kind) in Words) if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return kind;
        return null;
    }

    static readonly (string, Underfoot)[] Words =
    [
        ("snow", Underfoot.Snow), ("ice", Underfoot.Snow), ("mud", Underfoot.Mud), ("marsh", Underfoot.Mud), ("gravel", Underfoot.Gravel), ("pebble", Underfoot.Gravel), ("scree", Underfoot.Gravel),
        ("sand", Underfoot.Sand), ("beach", Underfoot.Sand), ("dune", Underfoot.Sand), ("grass", Underfoot.Grass), ("meadow", Underfoot.Grass), ("moss", Underfoot.Grass), ("forest", Underfoot.Grass),
        ("leaves", Underfoot.Grass), ("floor", Underfoot.Grass), ("dirt", Underfoot.Dirt), ("soil", Underfoot.Dirt), ("earth", Underfoot.Dirt), ("path", Underfoot.Dirt), ("rock", Underfoot.Stone),
        ("cliff", Underfoot.Stone), ("stone", Underfoot.Stone), ("concrete", Underfoot.Stone), ("asphalt", Underfoot.Stone), ("road", Underfoot.Stone), ("wood", Underfoot.Wood), ("plank", Underfoot.Wood), ("metal", Underfoot.Metal),
    ];
}

/// <summary>Steps made from noise: a thud for the weight and a rustle, crunch, ring or splash for the ground.</summary>
public static class StepNoises
{
    const int Rate = 32000, Kinds = 4;

    /// <summary>The names of a kind of ground's clips, which are made when they are first asked for.</summary>
    public static List<string> Of(Underfoot kind) => [.. Enumerable.Range(1, Kinds).Select(i => $"Steps/{kind} {i}")];

    /// <summary>The sound of one of those names ("Steps/Grass 2"), or null. <c>Audio.PlayOneShot("Steps/Wood 1")</c> works in any script.</summary>
    internal static AudioClip? Named(string name) =>
        name.StartsWith("Steps/", StringComparison.Ordinal) && name[6..].Split(' ') is [var kind, var which] && Enum.TryParse<Underfoot>(kind, out var found) && int.TryParse(which, out var n) && n is >= 1 and <= Kinds
            ? Make(found, n - 1) : null;

    public static AudioClip Make(Underfoot kind, int which)
    {
        // Thud: how loud and how low. Noise: how loud, between which pitches and how long. Grains: how many small cracks. Rings: the notes of something hollow or hard.
        var (thud, low, noise, from, to, length, grains, ring, rings) = kind switch
        {
            Underfoot.Stone => (.55f, 95f, .5f, 900f, 5200f, .05f, 0, .05f, new[] { 1250f, 2100f }),
            Underfoot.Wood => (.8f, 105f, .25f, 300f, 2200f, .06f, 0, .28f, new[] { 185f, 340f, 560f }),
            Underfoot.Metal => (.4f, 110f, .3f, 1200f, 6500f, .05f, 0, .3f, new[] { 410f, 1130f, 1910f, 2870f }),
            Underfoot.Grass => (.35f, 75f, .4f, 1500f, 7000f, .16f, 10, 0f, []),
            Underfoot.Dirt => (.65f, 75f, .4f, 250f, 2400f, .1f, 5, 0f, []),
            Underfoot.Gravel => (.4f, 85f, .4f, 1100f, 7500f, .17f, 46, 0f, []),
            Underfoot.Sand => (.4f, 65f, .45f, 500f, 3600f, .19f, 0, 0f, []),
            Underfoot.Snow => (.45f, 70f, .3f, 350f, 2800f, .22f, 80, 0f, []),
            Underfoot.Mud => (.6f, 65f, .5f, 180f, 1300f, .2f, 8, 0f, []),
            Underfoot.Water => (.3f, 80f, .65f, 350f, 4200f, .3f, 22, 0f, []),
            _ => (.5f, 65f, .2f, 200f, 1100f, .09f, 0, 0f, Array.Empty<float>()),
        };
        var random = new Random(((int)kind + 1) * 7919 + which * 104729);
        float Vary(float by) => 1 + (random.NextSingle() * 2 - 1) * by;
        (low, from, to, length) = (low * Vary(.12f), from * Vary(.15f), to * Vary(.15f), length * Vary(.15f));
        var samples = new float[(int)(Rate * (length * 3 + .16f))];
        // A heel and then the ball of the foot.
        var toe = .055f * Vary(.3f);
        var (loPass, hiPass, phase) = (0f, 0f, 0f);
        var (a, b) = (1 - MathF.Exp(-MathF.Tau * to / Rate), 1 - MathF.Exp(-MathF.Tau * from / Rate));
        for (var i = 0; i < samples.Length; i++)
        {
            var t = i / (float)Rate;
            phase += MathF.Tau * low * (1 + .9f * MathF.Exp(-t * 60)) / Rate;
            var s = MathF.Sin(phase) * thud * MathF.Min(t * 700, 1) * MathF.Exp(-t * 34);
            loPass += (random.NextSingle() * 2 - 1 - loPass) * a;
            hiPass += (loPass - hiPass) * b;
            var hiss = (loPass - hiPass) * noise * 1.8f;
            var shape = MathF.Min(t * 350, 1) * MathF.Exp(-t / length * 2.6f);
            if (t > toe) shape += .7f * MathF.Min((t - toe) * 250, 1) * MathF.Exp(-(t - toe) / length * 3);
            s += hiss * shape;
            foreach (var note in rings) s += MathF.Sin(MathF.Tau * note * Pitch(which) * t) * ring / rings.Length * MathF.Min(t * 900, 1) * MathF.Exp(-t * (kind == Underfoot.Metal ? 22 : 45));
            samples[i] = s;
        }
        for (var g = 0; g < grains; g++)
        {
            var at = (int)(Rate * (.004f + MathF.Pow(random.NextSingle(), 1.4f) * length * 1.8f));
            var (note, loud, wide) = (from + random.NextSingle() * (to - from) * .7f, noise * (.15f + random.NextSingle() * .5f), kind == Underfoot.Water ? 90f : 420f);
            for (var i = 0; at + i < samples.Length && i < Rate / 40; i++) samples[at + i] += MathF.Sin(MathF.Tau * note * i / Rate) * loud * MathF.Exp(-i / (float)Rate * wide * 2);
        }
        // Fades out at the end, so that it doesn't click, and all kinds are about as loud.
        var end = Rate / 100;
        for (var i = 0; i < end; i++) samples[^(i + 1)] *= i / (float)end;
        var most = samples.Max(MathF.Abs);
        return new AudioClip($"{kind} {which + 1}", Rate, 1, [.. samples.Select(s => (short)(s / most * 24000))]);
        static float Pitch(int which) => 1 + (which - 1.5f) * .04f;
    }
}
