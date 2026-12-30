using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Keeps a camera on something in a flat level: it leaves a little room to move in before following, looks ahead of where the thing is going, and stops at the level's edges. Put it
/// on the object with the Camera; how far back that is doesn't change.
/// </summary>
public sealed class CameraFollow2D : Component
{
    [JsonIgnore] public Entity? Target { get => Find(TargetId); set => TargetId = value?.Id; }
    [Hide] public Guid? TargetId { get; set; }

    /// <summary>From what it follows to the middle of the picture, in metres.</summary>
    public Vector2 Offset { get; set; } = new(0, 1);

    /// <summary>How far to each side it can go before the camera comes along.</summary>
    public Vector2 Room { get; set; } = new(1, .8f);

    /// <summary>Seconds it takes to catch up, about.</summary>
    [Range(0, 2)] public float Lag { get; set; } = .15f;

    /// <summary>How far it looks ahead, in seconds of the target's movement.</summary>
    [Range(0, 1.5f)] public float LookAhead { get; set; } = .25f;

    /// <summary>A <see cref="Tilemap"/>, or an object with some under it: the picture never goes past what is painted.</summary>
    [JsonIgnore] public Entity? KeepInside { get => Find(KeepInsideId); set => KeepInsideId = value?.Id; }
    [Hide] public Guid? KeepInsideId { get; set; }

    /// <summary>Moves in whole pixels of a picture this many pixels to the metre, so pixel art doesn't shimmer. 0: smoothly.</summary>
    [Min(0)] public float PixelsPerMetre { get; set; }

    Entity? Find(Guid? id) => id is { } known ? Entity?.Scene?.Find(known) : null;

    Vector2? _middle;
    Vector2 _at, _speed, _was, _ahead;

    /// <summary>Goes straight to what it follows at the next frame: after a door, or a new life.</summary>
    public void Snap() => _middle = null;

    internal static void UpdateAll(Scene scene, float dt)
    {
        List<CameraFollow2D>? all = null;
        foreach (var one in scene.Active<CameraFollow2D>()) if (one.Enabled) (all ??= []).Add(one);
        if (all is not null) foreach (var one in all) one.Step(dt);
    }

    void Step(float dt)
    {
        if (Entity is not { } entity || Target is not { Scene: not null } target) return;
        var place = target.Transform.WorldPosition();
        var now = new Vector2(place.X, place.Y);
        var own = entity.Transform.WorldPosition();
        if (_middle is null) (_middle, _was, _speed, _ahead, _at) = (now, now, default, default, Held(now + Offset));
        else if (dt > 0)
        {
            var moving = (now - _was) / dt;
            _was = now;
            // The room it has: the middle moves only as far as it is pushed.
            _middle = Vector2.Clamp(_middle.Value, now - Vector2.Max(Room, default), now + Vector2.Max(Room, default));
            _ahead += (moving with { Y = moving.Y * .3f } * LookAhead - _ahead) * (1 - MathF.Exp(-dt * 3));
            var wanted = Held(_middle.Value + Offset + _ahead);
            _at = Lag <= 0 ? wanted : Smooth(_at, wanted, ref _speed, Lag, dt);
        }
        var shown = _at;
        if (PixelsPerMetre > 0) shown = new(MathF.Round(shown.X * PixelsPerMetre) / PixelsPerMetre, MathF.Round(shown.Y * PixelsPerMetre) / PixelsPerMetre);
        entity.Transform.SetWorldPosition(new(shown, own.Z));
    }

    // A spring that just doesn't overshoot.
    static Vector2 Smooth(Vector2 from, Vector2 to, ref Vector2 speed, float seconds, float dt)
    {
        var w = 2 / seconds;
        var decay = MathF.Exp(-w * dt);
        var off = from - to;
        var push = (speed + off * w) * dt;
        speed = (speed - push * w) * decay;
        return to + (off + push) * decay;
    }

    /// <summary>The nearest place to one from which only the level shows.</summary>
    Vector2 Held(Vector2 at)
    {
        if (KeepInside is not { } level || Entity?.Get<Camera>() is not { } camera) return at;
        var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var part in level.SelfAndDescendants())
            if (part.Get<Tilemap>() is { Count: > 0 } map && map.WorldArea() is var (a, b)) (min, max) = (Vector2.Min(min, a), Vector2.Max(max, b));
        if (min.X > max.X) return at;
        var tall = camera.Orthographic ? camera.OrthographicSize : MathF.Tan(camera.VerticalFieldOfView * MathF.PI / 360) * MathF.Abs(Entity.Transform.WorldPosition().Z - level.Transform.WorldPosition().Z);
        var half = new Vector2(tall * Screen.Width / MathF.Max(Screen.Height, 1), tall);
        float Keep(float v, float lo, float hi) => lo > hi ? (lo + hi) / 2 : Math.Clamp(v, lo, hi);
        return new(Keep(at.X, min.X + half.X, max.X - half.X), Keep(at.Y, min.Y + half.Y, max.Y - half.Y));
    }
}

/// <summary>
/// Moves a background along with the camera so that it seems far away. Each layer looks as it was placed when the camera is straight in front of it.
/// </summary>
public sealed class Parallax : Component
{
    /// <summary>How much of the camera's movement it goes along with, sideways and up: 0 is part of the level, 1 never seems to move, like the sky.</summary>
    public Vector2 Follow { get; set; } = new(.5f, .5f);

    /// <summary>It goes by itself, in metres a second: clouds.</summary>
    public Vector2 Drift { get; set; }

    /// <summary>The picture repeats every so many metres, sideways: it is moved along by that much to stay in front of the camera. 0: it doesn't. Make it wider than the view by as much.</summary>
    [Min(0)] public float RepeatsEvery { get; set; }

    Vector3? _home;
    Vector2 _drifted;

    internal static void UpdateAll(Scene scene, float dt)
    {
        List<Parallax>? all = null;
        foreach (var one in scene.Active<Parallax>()) if (one.Enabled) (all ??= []).Add(one);
        if (all is null || Camera.MainIn(scene)?.Entity is not { } eye) return;
        var place = eye.Transform.WorldPosition();
        foreach (var one in all) one.Step(new(place.X, place.Y), dt);
    }

    void Step(Vector2 eye, float dt)
    {
        if (Entity is not { } entity) return;
        var home = _home ??= entity.Transform.WorldPosition();
        _drifted += Drift * dt;
        var at = new Vector2(home.X, home.Y) + _drifted;
        at += (eye - new Vector2(home.X, home.Y)) * Follow;
        if (RepeatsEvery > 0) at.X -= MathF.Round((at.X - eye.X) / RepeatsEvery) * RepeatsEvery;
        entity.Transform.SetWorldPosition(new(at, home.Z));
    }
}
