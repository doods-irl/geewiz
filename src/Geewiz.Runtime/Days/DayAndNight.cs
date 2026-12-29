using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Runs the scene's clock while the game plays, so that the sun rises and sets. Scripts on it can have <c>OnSunrise()</c>, <c>OnSunset()</c> and <c>OnHour(int hour)</c>.
/// <code>if (DayAndNight.IsDark) ...   DayAndNight.Now?.SkipTo(6);</code>
/// </summary>
public sealed class DayAndNight : Component
{
    /// <summary>How long a day and a night take together, in minutes of play.</summary>
    [Min(0.05f)] public float MinutesADay { get; set; } = 20;

    /// <summary>The night goes this many times as fast.</summary>
    [Range(1, 10)] public float NightSpeed { get; set; } = 1.5f;

    /// <summary>The seasons change as well: this many days of the year go by each day (0: always the same).</summary>
    [Min(0)] public float DaysOfYearADay { get; set; }

    /// <summary>The clock is running.</summary>
    public bool Runs { get; set; } = true;

    /// <summary>The hour and the day are kept in saved games and from scene to scene.</summary>
    public bool Remember { get; set; } = true;

    [field: ThreadStatic] static DayAndNight? s_now;

    /// <summary>The one in the scene that is playing, or null.</summary>
    public static DayAndNight? Now => s_now;

    /// <summary>0 to 24.</summary>
    [JsonIgnore, Hide] public float Hour { get; private set; }
    /// <summary>The first day is 1.</summary>
    [JsonIgnore, Hide] public int Day { get; private set; } = 1;
    /// <summary>"07:30".</summary>
    [JsonIgnore, Hide] public string Clock => $"{(int)Hour:00}:{(int)(Hour % 1 * 60):00}";

    /// <summary>How high the sun is, in degrees: below 0 it has set.</summary>
    public static float SunHeight(Scene scene) =>
        float.RadiansToDegrees(MathF.Asin(Math.Clamp(Atmosphere.SunDirection(scene.Environment.TimeOfDay, scene.Environment.Latitude, scene.Environment.DayOfYear).Y, -1, 1)));

    /// <summary>The sun is down in the scene that is playing.</summary>
    public static bool IsDark => ScriptRunner.ActiveScene is { } scene && SunHeight(scene) < 0;

    public event Action? Sunrise, Sunset;
    public event Action<int>? NewHour, NewDay;

    bool _started, _up;
    int _told;

    internal static void Reset() => s_now = null;

    internal static void UpdateAll(Scene scene, float seconds)
    {
        s_now = scene.Active<DayAndNight>().FirstOrDefault(d => d.Enabled);
        s_now?.Tick(scene, seconds);
        foreach (var lights in scene.Active<NightLights>().Where(l => l.Enabled).ToList()) lights.Tick(scene, seconds);
        foreach (var routine in scene.Active<DailyRoutine>().Where(r => r.Enabled).ToList()) routine.Tick(scene);
    }

    void Tick(Scene scene, float seconds)
    {
        var world = scene.Environment;
        if (!_started)
        {
            _started = true;
            world.SunFromTimeOfDay = true;
            if (Remember && SavedGame.Has("Day And Night: Day"))
            {
                Day = SavedGame.Get("Day And Night: Day", 1);
                world.TimeOfDay = SavedGame.Get("Day And Night: Hour", world.TimeOfDay);
            }
            (Hour, _up, _told) = (world.TimeOfDay, SunHeight(scene) >= 0, (int)world.TimeOfDay);
        }
        // Something else may have moved the clock: a script, a Timeline, the weather's simulation.
        if (MathF.Abs(world.TimeOfDay - Hour) > 1e-4f) Hour = Wrap(world.TimeOfDay);
        if (Runs && seconds > 0) Go(scene, seconds / 60 / MathF.Max(MinutesADay, .05f) * 24 * (_up ? 1 : MathF.Max(NightSpeed, 1)));
        Tell(scene);
        if (!Remember) return;
        SavedGame.Set("Day And Night: Day", Day);
        SavedGame.Set("Day And Night: Hour", Hour);
    }

    void Go(Scene scene, float hours)
    {
        Hour += hours;
        while (Hour >= 24)
        {
            Hour -= 24;
            Day++;
            if (DaysOfYearADay > 0) scene.Environment.DayOfYear = (scene.Environment.DayOfYear + DaysOfYearADay - 1) % 365 + 1;
            NewDay?.Invoke(Day);
        }
        scene.Environment.TimeOfDay = Hour;
    }

    void Tell(Scene scene)
    {
        if ((int)Hour != _told)
        {
            _told = (int)Hour;
            NewHour?.Invoke(_told);
            ScriptRunner.Send(Entity!, "OnHour", _told);
        }
        var up = SunHeight(scene) >= 0;
        if (up == _up) return;
        _up = up;
        (up ? Sunrise : Sunset)?.Invoke();
        ScriptRunner.Send(Entity!, up ? "OnSunrise" : "OnSunset", null);
    }

    static float Wrap(float hour) => (hour % 24 + 24) % 24;

    /// <summary>Goes on to an hour at once, today or else tomorrow: sleeping until morning.</summary>
    public void SkipTo(float hour)
    {
        if (Entity?.Scene is not { } scene) return;
        var ahead = Wrap(hour - Hour);
        Go(scene, ahead);
    }
}

public enum NightTime { Dark, Hours }

/// <summary>
/// Turns the lights on this object and under it on when it gets dark and off in the morning, with what glows beside them: street lamps, windows, a camp fire.
/// </summary>
public sealed class NightLights : Component
{
    /// <summary>Dark: when the sun is down. Hours: between two hours of the clock.</summary>
    public NightTime When { get; set; }

    /// <summary>On when the sun is lower than this, in degrees (0: the horizon).</summary>
    [ShowIf(nameof(When), NightTime.Dark), Range(-18, 20)] public float SunBelow { get; set; } = 3;

    [ShowIf(nameof(When), NightTime.Hours), Range(0, 24)] public float From { get; set; } = 18;
    [ShowIf(nameof(When), NightTime.Hours), Range(0, 24)] public float Until { get; set; } = 23;

    /// <summary>Each goes on this many seconds earlier or later than the next, so that a street doesn't light up all at once.</summary>
    [Min(0)] public float Spread { get; set; } = 4;

    /// <summary>Seconds to come up to full strength.</summary>
    [Min(0)] public float Fade { get; set; } = .6f;

    /// <summary>What is under it is turned on and off altogether as well: flames, moths, a sound.</summary>
    public bool Children { get; set; }

    readonly List<(Component Light, float Strength)> _lights = [];
    readonly List<(MeshRenderer Look, float Glow)> _glows = [];
    float _now = -1, _wait = -1;
    bool _on;

    [JsonIgnore, Hide] public bool IsOn => _on;

    bool Wanted(Scene scene)
    {
        if (When == NightTime.Dark) return DayAndNight.SunHeight(scene) < SunBelow;
        var hour = scene.Environment.TimeOfDay;
        return From <= Until ? hour >= From && hour < Until : hour >= From || hour < Until;
    }

    internal void Tick(Scene scene, float seconds)
    {
        var wanted = Wanted(scene);
        if (_now < 0)
        {
            foreach (var e in Entity!.SelfAndDescendants())
            {
                foreach (var light in e.Components) if (light is ILightSource { Enabled: true } source) _lights.Add((light, source.Intensity));
                if (e.Get<MeshRenderer>() is { } look && look.Properties.ContainsKey("Emission")) _glows.Add((look, look.Properties.TryGetValue("EmissionIntensity", out var glow) && glow.Length > 0 ? glow[0] : 1));
            }
            (_on, _now) = (wanted, wanted ? 1 : 0);
            Show();
            return;
        }
        if (wanted != _on)
        {
            if (_wait < 0) _wait = Random.Shared.NextSingle() * MathF.Max(Spread, 0);
            if ((_wait -= seconds) >= 0) return;
            _on = wanted;
        }
        _wait = -1;
        var to = _on ? 1f : 0;
        if (_now == to) return;
        _now = Fade <= 0 ? to : _now < to ? MathF.Min(_now + seconds / Fade, to) : MathF.Max(_now - seconds / Fade, to);
        Show();
    }

    void Show()
    {
        foreach (var (light, strength) in _lights)
        {
            if (light is Light full) full.Intensity = strength * _now * _now;
            else if (light is SimpleLight simple) simple.Intensity = strength * _now * _now;
            light.Enabled = _now > 0;
        }
        foreach (var (look, glow) in _glows) look.Properties["EmissionIntensity"] = [glow * _now];
        if (Children) foreach (var child in Entity!.Children) child.Active = _now > 0;
    }
}

/// <summary>One line of a <see cref="DailyRoutine"/>: from this hour on, be there.</summary>
[Serializable]
public sealed class RoutineStep
{
    [Range(0, 24)] public float From = 8;

    /// <summary>Where to be: an object that stands there and faces the right way.</summary>
    [JsonIgnore, Tooltip("Where to be: an object that stands there and faces the right way")]
    public Entity? At { get => AtId is { } id ? Of?.Entity?.Scene?.Find(id) : null; set => AtId = value?.Id; }

    [Hide] public Guid? AtId;
    internal DailyRoutine? Of;

    [Tooltip("Said to the character's scripts on arriving, as OnRoutine(string what)")] public string Does = "";
    public override string ToString() => $"{(int)From:00}:{(int)(From % 1 * 60):00} {(Does.Length > 0 ? Does : At?.Name)}";
}

/// <summary>
/// Where a character is at each hour of the day: home, the field, the inn. It walks there with its <see cref="NavAgent"/>, and turns as the place does once it is there.
/// Scripts on it can have <c>OnRoutine(string what)</c>.
/// </summary>
public sealed class DailyRoutine : Component
{
    public List<RoutineStep> Steps
    {
        get { foreach (var step in _steps) if (step is not null) step.Of = this; return _steps; }
        set => _steps = value ?? [];
    }

    List<RoutineStep> _steps = [];

    /// <summary>It is where it belongs at once when the scene starts, instead of walking there.</summary>
    public bool StartsThere { get; set; } = true;

    RoutineStep? _step;
    bool _arrived, _started;
    float _again;

    /// <summary>What it is about now.</summary>
    [JsonIgnore, Hide] public RoutineStep? Current => _step;
    [JsonIgnore, Hide] public bool HasArrived => _arrived;

    /// <summary>The line for an hour: the last one that began, yesterday's last before the first.</summary>
    public RoutineStep? StepAt(float hour) =>
        Steps.Where(s => s.From <= hour).MaxBy(s => s.From) ?? Steps.MaxBy(s => s.From);

    /// <summary>Goes back to what it was about, after a talk or a fright.</summary>
    public void GoOn() => (_step, _arrived) = (null, false);

    internal void Tick(Scene scene)
    {
        if (Entity is not { } entity || StepAt(scene.Environment.TimeOfDay) is not { } step) return;
        var agent = entity.Get<NavAgent>();
        if (step != _step)
        {
            (_step, _arrived, _again) = (step, step.At is null, 0);
            if (step.At is { } place && (!_started && StartsThere || agent is null))
            {
                if (agent is null || !agent.Warp(place.Transform.WorldPosition())) entity.Transform.SetWorldPosition(place.Transform.WorldPosition());
                Arrive(place);
            }
            _started = true;
        }
        if (_arrived || step.At is not { } there || agent is null) return;
        var away = there.Transform.WorldPosition() - entity.Transform.WorldPosition();
        if (new Vector2(away.X, away.Z).Length() < MathF.Max(agent.StoppingDistance, .1f) + .3f && MathF.Abs(away.Y) < 3) { agent.Stop(); Arrive(there); return; }
        if (agent.HasPath || (_again -= Time.Delta) > 0) return;
        _again = 1;                                 // (the mesh may not be there yet, or the way is shut: tried again)
        agent.SetDestination(there.Transform.WorldPosition());
    }

    void Arrive(Entity place)
    {
        _arrived = true;
        Entity!.Transform.SetWorldRotation(place.Transform.WorldRotation());
        ScriptRunner.Send(Entity, "OnRoutine", _step!.Does);
    }
}
