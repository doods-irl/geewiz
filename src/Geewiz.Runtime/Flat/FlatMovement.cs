using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Moves a character through a level seen from the side: running, jumping (held for a high jump, tapped for a low one), jumping again in the air, sliding down and jumping off walls,
/// dashing, and platforms it can jump up through. It needs a Character Controller, stays at the depth it starts at, and plays the animations of the <see cref="Sprite"/> on it or
/// under it by name.
/// <code>
/// hero.PlayerControlled = false;   // a cutscene, or an enemy
/// hero.Go(1);                      // to the right, until told otherwise
/// hero.Jump();
/// </code>
/// Scripts beside it hear <c>OnJumped()</c>, <c>OnLanded(float speed)</c> and <c>OnDashed()</c>.
/// </summary>
public sealed class PlatformerMovement : Component
{
    /// <summary>The player moves it: left and right (A and D, arrows, stick), Space jumps, Shift dashes, down and jump together drop through a platform.</summary>
    public bool PlayerControlled { get; set; } = true;

    /// <summary>In metres a second.</summary>
    [Header("Running"), Min(0)] public float Speed { get; set; } = 7;
    /// <summary>How quickly it gets going and stops, in metres a second each second: on the ground, and in the air.</summary>
    [Min(0)] public float Acceleration { get; set; } = 70;
    [Min(0)] public float AirAcceleration { get; set; } = 40;

    /// <summary>How high a held jump goes, in metres.</summary>
    [Header("Jumping"), Min(0)] public float JumpHeight { get; set; } = 3;
    /// <summary>How many more times it can jump before landing.</summary>
    [Range(0, 5)] public int AirJumps { get; set; } = 1;
    /// <summary>Seconds after running off an edge in which it can still jump, and seconds before landing in which a press is remembered.</summary>
    [Range(0, .5f)] public float EdgeGrace { get; set; } = .1f;
    [Range(0, .5f)] public float PressGrace { get; set; } = .12f;
    /// <summary>The world's gravity times this. More makes jumps quicker, as high as before.</summary>
    [Min(.1f)] public float Gravity { get; set; } = 3;
    /// <summary>Gravity times this again when the jump is let go of early, and when falling.</summary>
    [Range(1, 6)] public float ShortJump { get; set; } = 3;
    [Range(1, 4)] public float FallsFaster { get; set; } = 1.4f;
    [Min(1)] public float FastestFall { get; set; } = 18;

    [Header("Walls")] public bool WallJumps { get; set; } = true;
    /// <summary>How fast it slips down a wall it is held against, in metres a second.</summary>
    [ShowIf(nameof(WallJumps)), Min(0)] public float WallSlideSpeed { get; set; } = 2.5f;

    [Header("Dashing")] public bool CanDash { get; set; }
    [ShowIf(nameof(CanDash)), Min(0)] public float DashSpeed { get; set; } = 18;
    [ShowIf(nameof(CanDash)), Range(.02f, 1)] public float DashSeconds { get; set; } = .16f;

    /// <summary>The names of the sheet's animations. One the sheet doesn't have is passed over.</summary>
    [Header("Animations")] public string Idle { get; set; } = "Idle";
    public string Run { get; set; } = "Run";
    public string Rise { get; set; } = "Jump";
    public string Fall { get; set; } = "Fall";
    public string WallSlide { get; set; } = "Wall";
    public string DashMove { get; set; } = "Dash";

    // ---------------------------------------------------------------- now

    [JsonIgnore, Hide] public Vector2 Velocity { get; set; }
    [JsonIgnore, Hide] public bool IsGrounded { get; private set; }
    [JsonIgnore, Hide] public bool IsDashing => _dashing > 0;

    /// <summary>The side the wall it slides down is on: -1 left, 1 right, 0 when it isn't.</summary>
    [JsonIgnore, Hide] public int OnWall { get; private set; }

    /// <summary>Which way it looks: 1 right, -1 left.</summary>
    [JsonIgnore, Hide] public int Facing { get; private set; } = 1;

    /// <summary>The platform or map it stands on that it can drop through.</summary>
    [JsonIgnore, Hide] public Entity? Platform { get; private set; }

    float _told, _way, _depth, _sinceGround = 99, _sincePress = 99, _dashing, _dropping, _steer = 1, _platformX, _platformY;
    bool _held, _heldBefore, _down, _rising, _dashed, _placed;
    int _airJumps, _wallSide;
    float _sinceWall = 99;

    /// <summary>Which way to run until told otherwise: -1 left to 1 right. Not while the player has it.</summary>
    public void Go(float way) => _told = Math.Clamp(way, -1, 1);

    /// <summary>Jumps as soon as it can, within <see cref="PressGrace"/>.</summary>
    public void Jump(bool held = true) => (_sincePress, _toldHeld) = (0, held);
    bool _toldHeld;

    /// <summary>Darts ahead, once until it lands.</summary>
    public void Dash()
    {
        if (!CanDash || IsDashing || _dashed) return;
        (_dashing, _dashed) = (DashSeconds, true);
        if (Entity is not null) ScriptRunner.Send(Entity, "OnDashed");
    }

    /// <summary>Falls through the platform it stands on.</summary>
    public void Drop() { if (Platform is not null) (_dropping, Platform) = (.25f, null); }

    /// <summary>Throws it: a spring, a blow. Its own steering comes back over a moment.</summary>
    public void Throw(Vector2 velocity) => (Velocity, _steer, _rising, _dashing, Platform, IsGrounded, _sinceGround) = (velocity, .15f, false, 0, null, false, 99);

    internal static void UpdateAll(Scene scene, float dt)
    {
        List<PlatformerMovement>? all = null;
        foreach (var one in scene.Active<PlatformerMovement>()) if (one.Enabled) (all ??= []).Add(one);
        if (all is not null && dt > 0) foreach (var one in all) one.Step(scene, dt);
    }

    void Ask()
    {
        _way = _told;
        var held = _toldHeld;
        if (!PlayerControlled) { _held = held; return; }
        _way = Input.Horizontal;
        if (MathF.Abs(_way) < .15f) _way = 0;
        _down = Input.Vertical < -.5f;
        _held = Input.HasAction("Jump") ? Input.Down("Jump") : Input.Down(Key.Space);
        if (_held && !_heldBefore) { if (_down && Platform is not null) Drop(); else _sincePress = 0; }
        _heldBefore = _held;
        if (Input.HasAction("Dash") ? Input.Pressed("Dash") : Input.Pressed(Key.Shift)) Dash();
    }

    // What it can stand on but not bump into.
    static bool Through(Entity entity) => entity.Get<OneWayPlatform>() is { Enabled: true } || entity.Get<Tilemap>() is { Enabled: true, Solid: TileSolid.OneWay };

    void Step(Scene scene, float dt)
    {
        if (Entity is not { } entity || entity.Get<CharacterController>() is not { Enabled: true } body) return;
        if (!_placed) (_placed, _depth) = (true, entity.Transform.WorldPosition().Z);
        body.PassThrough = Through;
        Ask();
        _sincePress += dt;
        _sinceWall += dt;
        _dropping = MathF.Max(0, _dropping - dt);
        _steer = MathF.Min(1, _steer + dt * 3);

        Ride(entity);
        var was = IsGrounded;
        _sinceGround = IsGrounded ? 0 : _sinceGround + dt;
        if (IsGrounded) (_airJumps, _dashed) = (AirJumps, _dashed && IsDashing);

        var velocity = Velocity;
        var gravity = MathF.Max(-Physics.Gravity.Y, .1f) * Gravity;
        if (IsDashing)
        {
            _dashing -= dt;
            velocity = new(Facing * DashSpeed, 0);
            if (_dashing <= 0) velocity.X = Facing * Speed;
        }
        else
        {
            if (_way != 0) Facing = MathF.Sign(_way);
            var change = (IsGrounded ? Acceleration : AirAcceleration) * _steer * dt;
            velocity.X += Math.Clamp(_way * Speed - velocity.X, -change, change);
            if (_rising && velocity.Y <= 0) _rising = false;
            velocity.Y -= gravity * (velocity.Y > 0 ? _rising && !_held ? ShortJump : 1 : FallsFaster) * dt;
            velocity.Y = MathF.Max(velocity.Y, OnWall != 0 ? -WallSlideSpeed : -FastestFall);
            if (IsGrounded && velocity.Y < 0) velocity.Y = Platform is null ? -2 : 0;
        }

        if (_sincePress <= PressGrace)
        {
            var up = MathF.Sqrt(2 * gravity * MathF.Max(JumpHeight, 0));
            if (_sinceGround <= EdgeGrace) Leave(new(velocity.X, up));
            else if (WallJumps && _sinceWall <= EdgeGrace)
            {
                _steer = .1f;
                Facing = -_wallSide;
                Leave(new(-_wallSide * Speed * 1.1f, up));
            }
            else if (_airJumps > 0) { _airJumps--; Leave(new(velocity.X, up)); }

            void Leave(Vector2 with)
            {
                (velocity, _sincePress, _sinceGround, _sinceWall, _rising, _dashing, Platform) = (with, 99, 99, 99, true, 0, null);
                ScriptRunner.Send(entity, "OnJumped");
            }
        }

        // A platform under it stops the fall at its top.
        var motion = velocity * dt;
        Entity? landed = null;
        if (velocity.Y <= 0 && _dropping <= 0)
        {
            var feet = body.Feet;
            var step = Platform is not null ? .06f : 0;              // (standing on one, it stays on it over small dips)
            if (Under(scene, feet.X + motion.X, body.Radius * .8f, feet.Y + .03f, feet.Y + motion.Y - step) is { } under) (landed, motion.Y) = (under.On, under.Top - feet.Y);
        }

        var fell = velocity.Y;
        var before = entity.Transform.WorldPosition();
        var flags = body.Move(new(motion, 0));
        var now = entity.Transform.WorldPosition();
        if (now.Z != _depth) entity.Transform.SetWorldPosition(now with { Z = _depth });
        // (Something solid may be between it and the platform.)
        if (landed is not null && MathF.Abs(now.Y - before.Y - motion.Y) > .05f) landed = null;
        Platform = landed;
        if (landed is not null) (_platformX, _platformY) = Where(landed);
        IsGrounded = landed is not null || body.IsGrounded && velocity.Y <= 0;
        if (IsGrounded || flags.HasFlag(ControllerFlags.Above) && velocity.Y > 0) velocity.Y = 0;

        var side = flags.HasFlag(ControllerFlags.Sides) && MathF.Abs(body.WallNormal.X) > .7f ? -MathF.Sign(body.WallNormal.X) : 0;
        if (side != 0 && MathF.Sign(velocity.X) == side) velocity.X = 0;
        // Pressed against a wall in the air it slides; a wall it has only just let go of can still be jumped off.
        OnWall = WallJumps && !IsGrounded && side != 0 && MathF.Sign(_way) == side && velocity.Y <= 0 ? side : 0;
        if (WallJumps && !IsGrounded && side != 0) (_wallSide, _sinceWall) = (side, 0);
        if (OnWall != 0) velocity.Y = MathF.Max(velocity.Y, -WallSlideSpeed);
        Velocity = velocity;
        if (IsGrounded && !was && fell < -1) ScriptRunner.Send(entity, "OnLanded", -fell);
        Show(entity);
    }

    static (float X, float Y) Where(Entity on) { var at = on.Transform.WorldPosition(); return (at.X, at.Y); }

    /// <summary>Goes where the platform it stands on has gone.</summary>
    void Ride(Entity entity)
    {
        if (Platform is not { } on) return;
        if (on.Scene != entity.Scene || !on.IsActiveInHierarchy()) { Platform = null; return; }
        var (x, y) = Where(on);
        var by = new Vector3(x - _platformX, y - _platformY, 0);
        if (by != Vector3.Zero && by.Length() < 5) entity.Transform.SetWorldPosition(entity.Transform.WorldPosition() + by);
        (_platformX, _platformY) = (x, y);
    }

    static (Entity On, float Top)? Under(Scene scene, float x, float half, float from, float to)
    {
        (Entity, float Top)? best = null;
        foreach (var map in scene.Active<Tilemap>())
            if (map is { Enabled: true, Solid: TileSolid.OneWay } && map.TopBetween(x, half, from, to) is { } top && !(best?.Top >= top)) best = (map.Entity!, top);
        foreach (var platform in scene.Active<OneWayPlatform>())
            if (platform.Enabled && platform.Span() is { } span && x + half > span.Left && x - half < span.Right && span.Top <= from && span.Top >= to && !(best?.Top >= span.Top)) best = (platform.Entity!, span.Top);
        return best;
    }

    void Show(Entity entity)
    {
        if (FlatPicture.Of(entity) is not { } sprite) return;
        if (OnWall != 0) sprite.FlipX = OnWall < 0;
        else sprite.FlipX = Facing < 0;
        var name = IsDashing ? DashMove : OnWall != 0 ? WallSlide : !IsGrounded && Velocity.Y > 0 ? Rise : !IsGrounded && Velocity.Y < -1 ? Fall : MathF.Abs(Velocity.X) > .3f && IsGrounded ? Run : IsGrounded ? Idle : null;
        if (name is not null) FlatPicture.Play(sprite, name);
    }
}

/// <summary>
/// Moves a character over a level seen from above, up and down as well as left and right, sliding along what is in the way, and plays the animations of the <see cref="Sprite"/> on it
/// or under it: Idle and Walk, or by direction where the sheet has them (WalkUp, WalkDown, WalkSide).
/// </summary>
public sealed class TopDownMovement : Component
{
    /// <summary>The player moves it, with WASD, the arrows or a stick.</summary>
    public bool PlayerControlled { get; set; } = true;
    [Min(0)] public float Speed { get; set; } = 5;
    [Min(0)] public float Acceleration { get; set; } = 60;

    /// <summary>Only left, right, up or down, never at an angle.</summary>
    public bool FourWays { get; set; }

    /// <summary>The round part of it that bumps into things, and where that is from the object's position: at its feet for a character seen at an angle.</summary>
    [Min(.01f)] public float Radius { get; set; } = .35f;
    public Vector2 Offset { get; set; }

    [Header("Animations")] public string Idle { get; set; } = "Idle";
    public string Walk { get; set; } = "Walk";

    [JsonIgnore, Hide] public Vector2 Velocity { get; set; }

    /// <summary>The way it last went.</summary>
    [JsonIgnore, Hide] public Vector2 Facing { get; private set; } = new(0, -1);

    Vector2 _told;

    /// <summary>Which way to go until told otherwise. Not while the player has it.</summary>
    public void Go(Vector2 way) => _told = way.Length() > 1 ? Vector2.Normalize(way) : way;

    internal static void UpdateAll(Scene scene, float dt)
    {
        List<TopDownMovement>? all = null;
        foreach (var one in scene.Active<TopDownMovement>()) if (one.Enabled) (all ??= []).Add(one);
        if (all is not null && dt > 0) foreach (var one in all) one.Step(dt);
    }

    void Step(float dt)
    {
        if (Entity is not { } entity) return;
        var way = PlayerControlled ? new Vector2(Input.Horizontal, Input.Vertical) : _told;
        if (way.Length() < .15f) way = default;
        if (FourWays && way != default) way = MathF.Abs(way.X) >= MathF.Abs(way.Y) ? new(way.X, 0) : new(0, way.Y);
        if (way.Length() > 1) way = Vector2.Normalize(way);
        if (way != default) Facing = Vector2.Normalize(way);
        var change = way * Speed - Velocity;
        var most = Acceleration * dt;
        Velocity += change.Length() > most ? Vector2.Normalize(change) * most : change;

        var start = entity.Transform.WorldPosition();
        var at = Slide(entity, start + new Vector3(Offset, 0), Velocity * dt);
        var went = at - new Vector3(Offset, 0) - start;
        if (went != Vector3.Zero) entity.Transform.SetWorldPosition(start + went);
        Velocity = Vector2.Dot(Velocity, Velocity) > 1e-6f ? new Vector2(went.X, went.Y) / dt : default;

        if (FlatPicture.Of(entity) is not { } sprite) return;
        var name = way != default ? Walk : Idle;
        var side = MathF.Abs(Facing.X) >= MathF.Abs(Facing.Y);
        if (side && Facing.X != 0) sprite.FlipX = Facing.X < 0;
        if (!FlatPicture.Play(sprite, name + (side ? "Side" : Facing.Y > 0 ? "Up" : "Down"))) FlatPicture.Play(sprite, name);
    }

    const float Skin = .01f;

    Vector3 Slide(Entity entity, Vector3 at, Vector2 by)
    {
        if (Physics.World is not { } world) return at + new Vector3(by, 0);
        var stoppers = world.CollidesWith(entity.Layer);
        for (var turn = 0; turn < 4 && by.Length() > 1e-5f; turn++)
        {
            var way = new Vector3(Vector2.Normalize(by), 0);
            var far = by.Length();
            if (world.CapsuleCast(at, Radius, 2 * Radius + .01f, way, far + Skin, entity, layerMask: stoppers) is not { } hit) return at + new Vector3(by, 0);
            var normal = new Vector2(hit.Normal.X, hit.Normal.Y);
            if (normal.LengthSquared() < 1e-4f) return at;
            normal = Vector2.Normalize(normal);
            if (hit.Overlapping) { if (Vector2.Dot(normal, by) >= 0) return at + new Vector3(by, 0); at += new Vector3(normal * Skin, 0); }
            else
            {
                var go = Math.Clamp(hit.Distance - Skin, 0, far);
                at += way * go;
                by *= (far - go) / far;
            }
            var into = Vector2.Dot(by, normal);
            if (into < 0) by -= normal * into;
        }
        return at;
    }
}

/// <summary>Finding and playing the picture of something flat that moves.</summary>
static class FlatPicture
{
    public static Sprite? Of(Entity entity)
    {
        if (entity.Get<Sprite>() is { } own) return own;
        foreach (var child in entity.Children) if (child.Get<Sprite>() is { } under) return under;
        return null;
    }

    /// <summary>False when the sheet has no such animation. Something played by a script that doesn't loop (a blow) is let finish.</summary>
    public static bool Play(Sprite sprite, string name)
    {
        if (sprite.Sheet?.Animation(name) is not { } wanted) return false;
        if (sprite.Playing is { } playing && !sprite.IsFinished && sprite.Mover != playing && sprite.Sheet.Animation(playing) is { Loops: false }) return true;
        if (sprite.Play(wanted.Name)) sprite.Mover = wanted.Name;
        return true;
    }
}
