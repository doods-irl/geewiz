#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>
/// The Cinematic Planets demo: a slow tour of a star system, world by world, its name and facts coming up beside each. Right and Left go on and back, G makes another star system and N
/// another sky, both from a number, while it runs.
/// </summary>
public class PlanetTour : Script
{
    [Tooltip("How long each world is looked at, in seconds")] public float secondsEach = 11;
    [Tooltip("Begins at this world, counted from 0")] public int beginAt;

    const string Made = "memory:tour";
    List<CelestialBody> _worlds;
    List<bool> _low;                    // whether that visit is a pass low over the ground
    UIText _name, _facts;
    UIImage _dark;
    Transform _camera;
    int _at, _made, _sky;
    float _time;

    public int At => _at;
    public string World => _worlds[_at].Name;

    UniverseAnchorSettings Universe => Entity.Scene.Universe;

    void Start()
    {
        _name = Find("Name").Get<UIText>();
        _facts = Find("Facts").Get<UIText>();
        _dark = Find("Dark").Get<UIImage>();
        _camera = Find("Main Camera").Transform;
        Gather();
        Show(beginAt);
    }

    /// <summary>The order they are visited in: the star, then each planet with its biggest moon.</summary>
    void Gather()
    {
        var model = UniverseSky.ModelFor(Entity.Scene);
        _worlds = [model.Star];
        _low = [false];
        foreach (var planet in model.Star.Children.Where(c => c.Kind != CelestialKind.Rings).OrderBy(c => c.Position(Universe.JulianDate).Length))
        {
            _worlds.Add(planet);
            _low.Add(false);
            if (planet.Look?.Surface is not null) { _worlds.Add(planet); _low.Add(true); }
            var moon = planet.Children.Where(c => c.Kind == CelestialKind.Moon).OrderByDescending(c => c.RadiusKm).FirstOrDefault();
            if (moon is not null) { _worlds.Add(moon); _low.Add(false); }
        }
    }

    void Show(int which)
    {
        _at = (which % _worlds.Count + _worlds.Count) % _worlds.Count;
        _time = 0;
        var world = _worlds[_at];
        Universe.Mode = UniverseAnchorMode.Space;
        Universe.Focus = world.Id;
        _name.Text = world.Name.ToUpperInvariant();
        var facts = _low[_at] ? "Low orbit\n \n \n " : $"{Describe(world)}\n{world.RadiusKm * 2:N0} km across";
        if (_low[_at]) { }
        else if (world.Kind == CelestialKind.Star) facts += $"\n{world.TemperatureKelvin:N0} K";
        else
        {
            facts += $"\n{world.SurfaceGravity / 9.80665:0.##} g";
            if (world.Orbit is { } orbit && double.IsFinite(orbit.PeriodDays)) facts += $"\nOnce round in {orbit.PeriodDays:N0} days";
        }
        _facts.Text = facts;
        Frame();
    }

    static string Describe(CelestialBody world) => world.Kind switch
    {
        CelestialKind.Star => "Star", CelestialKind.GasGiant => "Gas giant", CelestialKind.IceGiant => "Ice giant", CelestialKind.Moon => $"Moon of {world.Parent.Name}", _ => "Rocky world",
    };

    void Update()
    {
        if (Input.Pressed(Key.Right)) Show(_at + 1);
        if (Input.Pressed(Key.Left)) Show(_at - 1);
        if (Input.Pressed(Key.G)) MakeSystem(++_made);
        if (Input.Pressed(Key.N)) Universe.Stars.Roll(++_sky * 37);
        _time += Time.Delta;
        if (_time >= secondsEach) Show(_at + 1);
        Frame();
    }

    /// <summary>A whole new star system, kept in memory: nothing is written anywhere.</summary>
    public void MakeSystem(int seed)
    {
        UniverseSky.Register(Made, UniverseGenerator.StarSystem(seed * 7717).Build());
        Universe.Catalogue = Made;
        Gather();
        Show(0);
    }

    // Where the camera is in this shot: drifting in past the world and round towards its night side, each one a little differently.
    void Frame()
    {
        var world = _worlds[_at];
        var t = Math.Clamp(_time / secondsEach, 0, 1);
        var side = _at % 2 == 0 ? 1 : -1;
        var rings = world.Children.FirstOrDefault(c => c.Kind == CelestialKind.Rings);
        var room = rings is null ? 1 : (float)(rings.RadiusKm / world.RadiusKm) * .62f;
        var star = world.Kind == CelestialKind.Star;
        Universe.FocusDistance = (star ? 5.2f - .9f * t : 3.9f - 1.1f * t) * MathF.Max(room, 1);
        Universe.FocusPhase = side * (star ? 0 : 28 + 58 * t);
        _camera.Rotation = new Vector3(0, 11, 0);
        if (_low[_at])
        {
            // Down close, the horizon across the picture, moving into the evening where every ridge throws a long shadow.
            Universe.FocusDistance = 1.34f - .06f * t;
            Universe.FocusPhase = side * (62 + 20 * t);
            _camera.Rotation = new Vector3(27, side * 17, 0);
        }
        Universe.JulianDate += Time.Delta / 86400 * 1200;                                // twenty minutes a second: you see it turn
        var arrive = Smooth(_time / 1.4f);
        var leave = Smooth((secondsEach - _time) / .7f);
        _dark.Color = new Vector4(0, 0, 0, 1 - MathF.Min(Smooth(_time / .9f), leave));
        _name.Color = new Vector4(1, 1, 1, Smooth((_time - .7f) / 1.1f) * leave);
        _facts.Color = new Vector4(.72f, .8f, .92f, Smooth((_time - 1.3f) / 1.1f) * leave);
        _name.Offset = new Vector2(110 - 50 * (1 - arrive), _name.Offset.Y);
    }

    static float Smooth(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
}
