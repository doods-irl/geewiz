using System.Numerics;

namespace Geewiz;

/// <summary>Kinds of weather, from fair to foul.</summary>
public enum WeatherPreset { Clear, Cloudy, Overcast, Rain, Storm }

/// <summary>What a kind of weather is made of.</summary>
public readonly record struct WeatherState(float Rain, float Wind, float Gustiness, float CloudCover, float CloudDensity)
{
    public static WeatherState Of(WeatherPreset preset) => preset switch
    {
        WeatherPreset.Clear => new(0, 0.25f, 0.3f, 0.15f, 0.8f),
        WeatherPreset.Cloudy => new(0, 0.5f, 0.5f, 0.45f, 1),
        WeatherPreset.Overcast => new(0, 0.7f, 0.5f, 0.75f, 1.2f),
        WeatherPreset.Rain => new(0.6f, 0.9f, 0.6f, 0.85f, 1.4f),
        _ => new(1, 1.6f, 0.9f, 0.95f, 1.8f),
    };

    public static WeatherState Lerp(in WeatherState a, in WeatherState b, float t) => new(
        float.Lerp(a.Rain, b.Rain, t), float.Lerp(a.Wind, b.Wind, t), float.Lerp(a.Gustiness, b.Gustiness, t),
        float.Lerp(a.CloudCover, b.CloudCover, t), float.Lerp(a.CloudDensity, b.CloudDensity, t));
}

/// <summary>
/// The scene’s weather while the game runs. With <see cref="Simulated"/> on (the usual way), an <see cref="AirModel"/> works out the sky from the physics of the air and the time
/// of day, and the <see cref="Preset"/> only says where in a passing weather system to start. With <see cref="Procedural"/> on, storm cells form, grow,
/// drift on the wind and die, and it rains where one is, so a storm can be watched coming in. With it off, the preset is the weather everywhere at once. Either way a change of
/// preset eases in over <see cref="TransitionSeconds"/>, and drives the wind (which moves the plants and the sea), the clouds and the rain. Rain wets what it can reach, and what
/// is wet darkens and shines, then dries; what is under cover stays dry. With <see cref="Changing"/> on, it wanders from one kind of weather to the next, the same way for the
/// same <see cref="Seed"/>. Rain you can see comes from a Particle System on the same object, if it has one.
/// </summary>
public sealed class Weather : Component
{
    public WeatherPreset Preset { get; set; } = WeatherPreset.Clear;

    /// <summary>Storm cells that form, move and die, instead of the same weather everywhere.</summary>
    public bool Procedural { get; set; } = true;

    /// <summary>How many times faster than life storm cells grow and die. The wind that carries them is not hurried.</summary>
    public float Pace { get; set; } = 1;

    /// <summary>
    /// Work the sky out with an <see cref="AirModel"/> (needs <see cref="Procedural"/>): the cloud's height and kind, the layers, rain and wind follow from temperature, moisture and
    /// the hour. <see cref="Changing"/> is not used: the model changes by itself.
    /// </summary>
    public bool Simulated { get; set; } = true;

    /// <summary>Hours of the day, and of the passing weather, in each minute of play.</summary>
    public float HoursPerMinute { get; set; } = 1;

    /// <summary>How long a change from one kind of weather to another takes, in seconds.</summary>
    public float TransitionSeconds { get; set; } = 20;

    /// <summary>Move to a neighbouring kind of weather every <see cref="HoldSeconds"/>.</summary>
    public bool Changing { get; set; }

    public float HoldSeconds { get; set; } = 90;

    public int Seed { get; set; } = 1;

    /// <summary>How wet the open ground is, from 0 to 1. Set it to start a scene already wet.</summary>
    [Range(0, 1)] public float Wetness { get; set; }

    /// <summary>How much of the way to soaked a second of the heaviest rain takes a dry surface.</summary>
    public float WettingRate { get; set; } = 0.1f;

    /// <summary>The share of its wetness a surface loses each second.</summary>
    public float DryingRate { get; set; } = 0.01f;

    /// <summary>Drops a second from the Particle System on this object in the heaviest rain.</summary>
    public float RainDrops { get; set; } = 1500;

    WeatherState _from, _now;
    WeatherPreset _heading;
    bool _started;
    float _eased, _held;
    int _changes;
    StormField? _storms;
    WeatherState _here;
    AirModel? _model;
    WeatherPreset _modelFrom;
    int _modelSeed, _stormSeed;
    bool _simulating;
    AirState _air;
    float _hour, _seaWind;
    bool _blowing;

    /// <summary>The air as the model has it, while <see cref="Simulated"/> weather runs.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public AirState? Air => Procedural && Simulated && Override is null && _model is not null ? _air : null;

    /// <summary>Where in a passing weather system each preset starts the model.</summary>
    static int StageOf(WeatherPreset preset) => preset switch
    {
        WeatherPreset.Clear => 0, WeatherPreset.Cloudy => 8, WeatherPreset.Overcast => 2, WeatherPreset.Rain => 3, _ => 5,
    };

    void Simulate(float dt, EnvironmentSettings environment, bool fixedTime)
    {
        var starting = _model is null || _modelFrom != Preset || _modelSeed != Seed;
        _modelSeed = Seed;
        if (_model is null) _hour = environment.TimeOfDay;
        if (starting) (_model, _modelFrom) = (new AirModel(Seed, StageOf(Preset)), Preset);
        var hours = dt / 60 * MathF.Max(HoursPerMinute, 0);
        _model!.Advance(hours);
        _hour = fixedTime ? environment.TimeOfDay : (_hour + hours) % 24;
        environment.TimeOfDay = _hour;
        var next = _model.At(_hour, environment.DayOfYear, environment.Latitude, _air.Low + _air.Middle * 0.5f);
        if (!starting)
        {
            // Eased over a few seconds, so a threshold crossed in the model isn't a jump in the sky.
            var t = 1 - MathF.Exp(-dt / 8);
            float Ease(float from, float to) => float.Lerp(from, to, t);
            var turn = ((next.WindFrom - _air.WindFrom) % 360 + 540) % 360 - 180;
            next = new AirState(next.Temperature, next.DewPoint, Ease(_air.CloudBase, next.CloudBase), Ease(_air.CloudTop, next.CloudTop), Ease(_air.Energy, next.Energy),
                Ease(_air.Low, next.Low), Ease(_air.Middle, next.Middle), Ease(_air.High, next.High), Ease(_air.LayerRain, next.LayerRain),
                Ease(_air.WindSpeed, next.WindSpeed), (_air.WindFrom + turn * t + 360) % 360);
        }
        _air = next;
    }

    /// <summary>The cells of procedural weather (null until it has run, or when it is off).</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public StormField? Storms => Procedural ? _storms : null;

    /// <summary>The weather as it is this moment, part way through a change.</summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public WeatherState Now => !_started ? WeatherState.Of(Preset) : Procedural ? _here : _now;

    /// <summary>The weather in charge of a scene: the first enabled one, or null.</summary>
    public static Weather? Of(Scene scene) => scene.Active<Weather>().FirstOrDefault(w => w.Enabled);

    /// <summary>
    /// The weather to have, set by an <see cref="EnvironmentDirector"/> (which does its own blending): while it is set, the preset, the changes and the air model wait, and
    /// this is the weather (storm cells still form from it when <see cref="Procedural"/> is on). Not saved.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore, Hide] public WeatherState? Override
    {
        get => _director is { Enabled:true, ControlWeather:true, Entity: { } owner } &&
            owner.Scene!=null && owner.Scene==Entity?.Scene && owner.IsActiveInHierarchy() ? _directed : _manual;
        set => _manual=value;
    }

    WeatherState? _manual, _directed;
    EnvironmentDirector? _director;
    internal void Direct(EnvironmentDirector source,WeatherState? state)
    {
        _director=state.HasValue ? source : null;
        _directed=state;
    }

    internal void Step(float dt)
    {
        if (Entity?.Scene is not { } scene) return;
        if (!_started) (_started, _heading, _from, _now, _eased) = (true, Preset, WeatherState.Of(Preset), WeatherState.Of(Preset), 1);

        var requested=Override;
        bool simulated=Procedural && Simulated && requested is null;
        if (!simulated && requested is null && Changing && (_held += dt) >= MathF.Max(HoldSeconds, 1))
        {
            _held = 0;
            var way = new Random(unchecked(Seed * 7919 + _changes++)).Next(2) == 0 ? -1 : 1;
            var next = (int)Preset + way;
            if (next < 0 || next > (int)WeatherPreset.Storm) next = (int)Preset - way;
            Preset = (WeatherPreset)next;
        }
        if (Preset != _heading) (_from, _heading, _eased) = (_now, Preset, 0);
        _eased = TransitionSeconds <= 0 ? 1 : MathF.Min(_eased + dt / TransitionSeconds, 1);
        _now = requested ?? WeatherState.Lerp(_from, WeatherState.Of(_heading), _eased * _eased * (3 - 2 * _eased));

        var environment = scene.Environment;
        var director=EnvironmentDirector.Of(scene);
        bool fixedClouds=director is { Current:not null, ControlClouds:true };
        var camera=Camera.MainIn(scene);
        var eye = camera?.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        if (_simulating && !simulated)
        {
            environment.CloudDrift=null;
            environment.CloudFair=null;
            _blowing=false;
        }
        if (!_simulating && simulated) _hour=environment.TimeOfDay;
        _simulating=simulated;
        if (simulated)
        {
            Simulate(dt, environment, director is { Current:not null, ControlTimeOfDay:true });
            var showers = Math.Clamp(_air.Energy / 1500, 0, 1);
            _now = new WeatherState(_air.LayerRain * 0.7f, _air.WindSpeed / 10, Math.Clamp(0.25f + _air.WindSpeed / 30 + showers * 0.4f, 0, 1), _air.Low, 1);
            // North is -Z: air from the west blows towards +X. The sea's waves are made afresh for a new direction, so it is only told of a real shift.
            var towards = (_air.WindFrom + 180) % 360;
            if (!_blowing || MathF.Abs(((towards - environment.WindDirection) % 360 + 540) % 360 - 180) > 30) (environment.WindDirection, _blowing) = (towards, true);
            environment.WindSpeed = _air.WindSpeed * 1.5f;
        }

        var here = _now;
        var wind = _now.Wind;
        if (Procedural)
        {
            if (_storms==null || _stormSeed!=Seed)
            {
                _storms=new StormField(Seed) { InitialWetness=Wetness };
                _stormSeed=Seed;
            }
            // The previous director or air model may have supplied a solid
            // cloud deck and continuous rainfall. Cell-only weather has neither.
            _storms.Overcast=null;
            _storms.SteadyRain=0;
            _storms.WettingRate = WettingRate;
            _storms.DryingRate = DryingRate;
            // The clouds turn smoothly, whatever the sea has been told.
            var heading = float.DegreesToRadians(simulated ? (_air.WindFrom + 180) % 360 : environment.WindDirection);
            var velocity = new Vector2(MathF.Sin(heading), -MathF.Cos(heading)) * environment.WindSpeed; // where the wind is going
            var climate = _now;
            if (simulated)
            {
                // The pattern is carried along step by step, so the wind can turn without the sky jumping.
                environment.CloudDrift = (environment.CloudDrift ?? default) - velocity * dt;
                var convective = _air.Convective;
                // Heaped cloud comes in cells; a stable sheet has none.
                climate = _now with { CloudCover = convective ? _air.Low : 0, Rain = Math.Clamp(_air.Energy / 1500, 0, 1) };
                _storms.Overcast = convective ? MathF.Min(_air.Low * 1.3f, 1) : _air.Low;
                _storms.SteadyRain = _air.LayerRain * 0.7f;

                var depth = _air.CloudTop - _air.CloudBase;
                if (fixedClouds) environment.CloudFair=null;
                else
                {
                    environment.CloudLayering = Maths.MoveTowards(environment.CloudLayering, convective ? 0 : 1, dt * Pace / 600);
                    environment.CloudBase = _air.CloudBase;
                    environment.CloudThickness = Math.Clamp(MathF.Max(depth, 700), 700, 8000);
                    environment.CloudFair = convective ? Math.Clamp(MathF.Min(depth, 1800) / environment.CloudThickness, 0.2f, 1) : 1;
                }
            }
            if (requested is { } wanted)
            {
                // A director's weather: the sky between the cells is as cloudy as it asks, and a whole-sky cover rains everywhere (heaped cloud rains from its cells).
                _storms.Overcast = wanted.CloudCover;
                _storms.SteadyRain = wanted.CloudCover > 0.9f ? wanted.Rain * 0.7f : 0;
            }
            _storms.Step(dt, climate, velocity, Pace);
            var sky = _storms.Sample(new Vector2(eye.X, eye.Z));
            // Under a tall cell it blows harder: the gust front.
            here = new WeatherState(sky.Rain, _now.Wind * 0.6f + sky.Tower * 1.2f, MathF.Min(_now.Gustiness + sky.Tower * 0.5f, 1), sky.Cover, _now.CloudDensity);
            // In steps, with some give: the sea is worked out afresh for every new strength.
            if (MathF.Abs(here.Wind - _seaWind) > 0.15f) _seaWind = here.Wind;
            wind = _seaWind;
        }
        else _storms=null;
        _here = here;
        environment.Storms = Storms;

        Wetness = Math.Clamp(Wetness + dt * (here.Rain * WettingRate * (1 - Wetness) - DryingRate * Wetness), 0, 1);

        // The scene’s own settings carry it to the plants, the sea and the sky.
        environment.WindStrength = wind;
        environment.WindGustiness = here.Gustiness;
        if (!fixedClouds)
        {
            environment.Clouds = true;
            environment.CloudCoverage = here.CloudCover;
            environment.CloudDensity = here.CloudDensity;
            environment.CloudMiddle = simulated ? _air.Middle : Math.Clamp(_now.CloudCover * 0.6f, 0, 1);
            environment.CloudHigh = simulated ? _air.High : Math.Clamp(0.25f + _now.CloudCover * 0.4f, 0, 1);
        }

        if (Entity.Get<ParticleSystem>() is { } drops)
        {
            drops.Rate = MathF.Max(RainDrops, 0) * here.Rain;
            // Following a child camera would lift the entire rig every tick.
            if (!drops.Enabled || camera==null) return;
            for (var parent=camera.Entity; parent!=null; parent=parent.Parent)
                if (parent==Entity) return;
            Entity.Transform.SetWorldPosition(eye + new Vector3(0, 8, 0));
        }
    }

    internal static void StepAll(Scene scene, float dt)
    {
        var active=Of(scene);
        if (scene.Environment.WeatherSource is { } previous && previous!=active)
        {
            if (previous.Entity?.Get<ParticleSystem>() is { } rain) rain.Rate=0;
            scene.Environment.Storms=null;
            scene.Environment.CloudDrift=null;
            scene.Environment.CloudFair=null;
            previous._simulating=false;
            previous._storms=null;
        }
        scene.Environment.WeatherSource=active;
        active?.Step(dt);
    }
}
