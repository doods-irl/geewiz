#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Breaking Demo: breaks everything in the yard, one thing after another, then puts it all back. Click to shoot, right-click to throw a heavy ball, Space for a bomb, R to start again.</summary>
public class BreakingYard : Script
{
    [Tooltip("How fast the heavy ball is thrown, in metres per second")] public float throwSpeed = 17;

    [Tooltip("Begins the show this many seconds in")] public float startAt;

    bool _tour = true;
    int _next;
    float _time;
    UIText _words;
    readonly List<(Entity Ball, float Until)> _balls = new();

    void Start()
    {
        _words = Find("Words").Get<UIText>();
        _time = startAt;
        while (Show[_next].At < startAt) _next++;
        Say("Everything here has a Breakable on it");
    }

    void Say(string words) => _words.Text = words;

    // What happens when, in seconds.
    (float At, Action Do)[] Show => new (float, Action)[]
    {
        (1.5f, () => { Say("A brick wall: only the part that is hit comes down"); Throw(On("Brick Wall", 0.4f, 0.1f)); }),
        (4.2f, () => Throw(On("Brick Wall", -0.9f, -0.5f))),
        (7.0f, () => { Say("A window: shards start from each shot, and the rest stays in its frame"); Shoot(On("Window", -0.35f, 0.35f)); }),
        (8.2f, () => Shoot(On("Window", 0.45f, -0.1f))),
        (9.4f, () => Shoot(On("Window", -0.2f, -0.6f))),
        (11.0f, () => { Say("Pots: they break when they fall, and big pieces break again"); Shoot(On("Pot 2", 0, 0)); }),
        (12.0f, () => Throw(On("Shelf", 0.2f, 0.1f))),
        (15.0f, () => { Say("Barrels set each other off, and a roof falls when its pillars go"); Shoot(On("Barrel 1", 0, 0)); }),
        (22.0f, () => Again()),
    };

    void Update()
    {
        if (Input.Pressed(Key.R)) { Again(); return; }
        if (Input.MousePressed(0) && Aim(out var there)) { Mine(); Shoot(there); }
        if (Input.MousePressed(1) && Aim(out var far)) { Mine(); Throw(far); }
        if (Input.Pressed(Key.Space) && Aim(out var spot)) { Mine(); Breaking.Explode(spot, 2.5f, 200, 12); }
        foreach (var (ball, until) in _balls.ToArray()) if (Time.Elapsed > until) { _balls.Remove((ball, until)); if (ball.Scene is not null) Destroy(ball); }
        if (!_tour) return;
        _time += Time.Delta;
        var show = Show;
        while (_next < show.Length && _time >= show[_next].At) show[_next++].Do();
    }

    void Mine() { if (_tour) Say("All yours"); _tour = false; }
    void Again() => Game.LoadScene("Breaking Demo");
    static bool Aim(out Vector3 there) { var hit = Physics.MouseRaycast(out var found); there = found.Point; return hit; }

    // A place on something, across and up from its middle.
    Vector3 On(string name, float x, float y) => Find(name) is { } thing ? thing.Transform.WorldPosition() + new Vector3(x, y, 0) : default;

    Entity Fly(string prefab, Vector3 at, out Vector3 way)
    {
        var from = Camera.Main.Entity.Transform.WorldPosition() + new Vector3(0, -0.6f, 0);
        way = Vector3.Normalize(at - from);
        return Spawn(prefab, from + way);
    }

    void Shoot(Vector3 at)
    {
        if (at == default) return;
        Fly("Yard Bullet", at, out var way).Get<Bullet>().Fire(way);
    }

    void Throw(Vector3 at)
    {
        if (at == default) return;
        var ball = Fly("Yard Ball", at, out _);
        // Aimed a little high, for how far it falls on the way.
        var from = ball.Transform.WorldPosition();
        var time = Vector3.Distance(from, at) / throwSpeed;
        ball.Get<Rigidbody>().Velocity = (at - from) / time - Physics.Gravity * time / 2;
        _balls.Add((ball, Time.Elapsed + 6));
    }
}
