using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What hurt something: how much it lost, where, by what, and which way the blow went.</summary>
public sealed record Harm(Health Health, float Amount, Vector3 Point, Vector3 Way, Entity? By)
{
    /// <summary>It was the last of its health.</summary>
    public bool WasLast { get; init; }
}

public enum WhenGone
{
    /// <summary>Only the scripts are told (<c>OnGone</c>).</summary>
    TellScripts,
    /// <summary>The object is destroyed: quests that wait for that count it.</summary>
    Destroy,
    /// <summary>The object is turned off.</summary>
    TurnOff,
    /// <summary>Back at the last <see cref="Checkpoint"/>, or where it began, in full health.</summary>
    Respawn,
    /// <summary>The scene starts again.</summary>
    StartAgain,
}

/// <summary>
/// How much something can take. Bullets, explosions, <see cref="Hurts"/> zones and long falls take from it, and scripts with <see cref="Hurt"/> and <see cref="Heal"/>. Scripts on the object
/// hear <c>void OnHurt(Harm harm)</c>, <c>void OnGone(Harm harm)</c> and <c>void OnRespawned()</c>, and a <see cref="Feedback"/> on it plays when it is hurt.
/// </summary>
public sealed class Health : Component
{
    [Min(0)] public float Most { get; set; } = 100;

    /// <summary>What it has now. Tick it in a Save This to keep it in saved games.</summary>
    public float Current { get; set; } = 100;

    /// <summary>Those on the same side don't hurt each other ("Player", "Wolves"). Empty: anything hurts it.</summary>
    public string Side { get; set; } = "";

    /// <summary>After a blow nothing hurts it for this long, in seconds, so one touch isn't twenty.</summary>
    [Min(0)] public float SafeFor { get; set; }

    /// <summary>Health that comes back each second…</summary>
    [Min(0)] public float Mends { get; set; }
    /// <summary>…once nothing has hurt it for this long.</summary>
    [Min(0)] public float MendsAfter { get; set; } = 5;

    /// <summary>Landing faster than this hurts, in metres a second (0: falls never do). 12 is a fall of about 7 metres.</summary>
    [Min(0)] public float FallsFrom { get; set; }
    /// <summary>What it loses for each metre a second beyond that.</summary>
    [Min(0)] public float FallDamage { get; set; } = 10;

    /// <summary>Below this height it is gone: fallen out of the world.</summary>
    public float LowestPlace { get; set; } = -1000;

    public WhenGone WhenGone { get; set; } = WhenGone.TellScripts;
    /// <summary>That happens this long after, in seconds: time for a fall, a sound, a fade.</summary>
    [Min(0)] public float GoneDelay { get; set; } = 1;

    [JsonIgnore, Hide] public bool IsGone { get; private set; }
    /// <summary>0 to 1.</summary>
    [JsonIgnore, Hide] public float Share => Most > 0 ? Math.Clamp(Current / Most, 0, 1) : 0;
    /// <summary>Nothing hurts it now: just hurt, or just back.</summary>
    [JsonIgnore, Hide] public bool IsSafe => _safe > 0;
    /// <summary>Seconds since something hurt it.</summary>
    [JsonIgnore, Hide] public float SinceHurt { get; private set; } = float.MaxValue / 2;

    [field: ThreadStatic] public static event Action<Harm>? WasHurt, WasGone;

    float _safe, _goneFor, _falling;
    bool _inAir;
    (Vector3 Position, Vector3 Rotation)? _began;
    Vector3 _heldAt;

    /// <summary>The health of an object, or of the nearest one above it that has some: a hand belongs to its body.</summary>
    public static Health? Of(Entity? on)
    {
        for (var at = on; at is not null; at = at.Parent) if (at.Get<Health>() is { Enabled: true } health) return health;
        return null;
    }

    /// <summary>
    /// Takes some of it away. False if nothing came of it: it is safe just now, gone already, or on the same side as <paramref name="by"/>.
    /// </summary>
    public bool Hurt(float amount, Entity? by = null, Vector3? point = null, Vector3 way = default)
    {
        if (amount <= 0 || IsGone || !Enabled || _safe > 0) return false;
        if (by is not null && Side.Trim().Length > 0 && Of(by) is { } other && other != this && other.Side.Trim().Equals(Side.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        return Lose(amount, by, point, way);
    }

    bool Lose(float amount, Entity? by, Vector3? point, Vector3 way)
    {
        if (Entity is not { } entity) return false;
        var lost = MathF.Min(amount, Current);
        Current = MathF.Max(0, Current - amount);
        (SinceHurt, _safe) = (0, SafeFor);
        var harm = new Harm(this, lost, point ?? entity.Transform.WorldPosition(), way, by) { WasLast = Current <= 0 };
        entity.Get<Feedback>()?.Play(at: harm.Point, text: MathF.Ceiling(lost).ToString(System.Globalization.CultureInfo.CurrentCulture));
        Tell("OnHurt", WasHurt, harm);
        if (Current <= 0 && !IsGone) Go(harm);
        return true;
    }

    void Tell(string method, Action<Harm>? handlers, Harm harm)
    {
        if (Entity is { } entity) ScriptRunner.Send(entity, method, harm);
        try { handlers?.Invoke(harm); }
        catch (Exception e) { Core.Log.Error($"A script's health handler threw: {e}"); }
    }

    void Go(Harm harm)
    {
        (IsGone, _goneFor, _heldAt) = (true, 0, Entity!.Transform.Position);
        Tell("OnGone", WasGone, harm);
        if (Entity is { } gone) AchievementAction.Gone(gone);
    }

    /// <summary>Gives some back, up to <see cref="Most"/>; returns how much it took.</summary>
    public float Heal(float amount)
    {
        if (amount <= 0 || IsGone) return 0;
        var took = MathF.Min(amount, MathF.Max(0, Most - Current));
        Current += took;
        return took;
    }

    /// <summary>It is gone at once, whatever it had and however safe it was.</summary>
    public void Finish(Entity? by = null)
    {
        if (!IsGone) Lose(MathF.Max(Current, 0), by, null, default);
    }

    /// <summary>Back now, at the last checkpoint or where it began, in full health.</summary>
    public void Respawn()
    {
        if (Entity is not { Scene: { } scene } entity) return;
        var (position, rotation) = Checkpoint.For(scene, entity) ?? _began ?? (entity.Transform.Position, entity.Transform.Rotation);
        (entity.Transform.Position, entity.Transform.Rotation) = (position, rotation);
        if (entity.Get<CharacterController>() is { } walker) walker.Halt();
        if (entity.Get<Rigidbody>() is { } body) (body.Velocity, body.AngularVelocity) = (default, default);
        (Current, IsGone, _falling, _inAir, SinceHurt) = (Most, false, 0, false, float.MaxValue / 2);
        _safe = MathF.Max(SafeFor, 1);
        ScriptRunner.Send(entity, "OnRespawned");
    }

    internal static void Reset() => (WasHurt, WasGone) = (null, null);

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var health in scene.Active<Health>().Where(h => h.Enabled).ToList()) health.Tick(seconds);
    }

    void Tick(float seconds)
    {
        if (Entity is not { Scene: { } scene } entity || seconds <= 0) return;
        if (_began is null)
        {
            _began = (entity.Transform.Position, entity.Transform.Rotation);
            Current = Current > 0 ? MathF.Min(Current, Most) : Most;
            if (Checkpoint.Remembered(scene, entity) is { } place && GameSession.Current?.Saved.JustLoaded != true) (entity.Transform.Position, entity.Transform.Rotation) = place;
        }
        (_safe, SinceHurt) = (MathF.Max(0, _safe - seconds), SinceHurt + seconds);
        if (IsGone)
        {
            // It doesn't walk about meanwhile.
            if (WhenGone == WhenGone.Respawn) entity.Transform.Position = _heldAt;
            if (_goneFor < 0 || (_goneFor += seconds) < GoneDelay) return;
            _goneFor = -1;      // once
            switch (WhenGone)
            {
                case WhenGone.Destroy: ScriptRunner.QueueDestroy(entity); break;
                case WhenGone.TurnOff: entity.Active = false; break;
                case WhenGone.Respawn: Respawn(); break;
                case WhenGone.StartAgain: Game.LoadScene(GameSession.Current?.KeyOf(scene) ?? scene.Name); break;
            }
            return;
        }
        if (entity.Transform.WorldPosition().Y < LowestPlace) { Finish(); return; }
        Fall(entity);
        if (Mends > 0 && SinceHurt >= MendsAfter && Current < Most) Current = MathF.Min(Most, Current + Mends * seconds);
    }

    /// <summary>How fast it was falling when it landed.</summary>
    void Fall(Entity entity)
    {
        if (FallsFrom <= 0) return;
        float landed;
        if (entity.Get<CharacterController>() is { Enabled: true } walker)
        {
            landed = _inAir && walker.IsGrounded ? _falling : 0;
            _inAir = !walker.IsGrounded;
            _falling = _inAir ? MathF.Max(0, -walker.VerticalSpeed) : 0;
        }
        else if (entity.Get<Rigidbody>() is { Enabled: true, IsKinematic: false } body)
        {
            var now = MathF.Max(0, -body.Velocity.Y);
            landed = _falling - now > MathF.Max(3, _falling * .5f) ? _falling : 0;
            _falling = now;
        }
        else return;
        if (landed > FallsFrom) Hurt((landed - FallsFrom) * FallDamage, null, null, -Vector3.UnitY);
    }

    /// <summary>A bullet, a blast or a script's blow reached an object: whoever's body it is part of feels it.</summary>
    internal static void Struck(Entity on, float amount, Entity? by, Vector3 point, Vector3 way)
    {
        if (Of(on) is not { } health) return;
        var times = 1f;
        for (var at = on; at is not null; at = at.Parent) if (at.Get<WeakSpot>() is { Enabled: true } spot) { times = spot.Times; break; } else if (at == health.Entity) break;
        health.Hurt(amount * times, by, point, way);
    }

    /// <summary>An explosion: each one's health once, however many of its parts are near.</summary>
    internal static void Blast(IReadOnlyList<(Entity Entity, float Amount)> near, Vector3 point, Entity? by)
    {
        foreach (var hit in near.Select(n => (Health: Of(n.Entity), n.Amount)).Where(n => n.Health is not null).GroupBy(n => n.Health!))
            hit.Key.Hurt(hit.Max(h => h.Amount), by, point, hit.Key.Entity!.Transform.WorldPosition() - point);
    }
}

/// <summary>A part of a body that a blow counts for more or less on: a head at 3, armour at 0.2. Goes on the object with that part's collider, under the one with the <see cref="Health"/>.</summary>
public sealed class WeakSpot : Component
{
    [Min(0)] public float Times { get; set; } = 2;
}

/// <summary>Hurts what touches it: spikes, fire, acid, a sword's blade. With less than nothing it heals: a medicine chest, a campfire.</summary>
public sealed class Hurts : Component
{
    /// <summary>How much each time. Less than 0 heals.</summary>
    public float Amount { get; set; } = 10;

    /// <summary>Again every so many seconds while it is touched (0: once for each touch).</summary>
    [Min(0)] public float Every { get; set; } = 1;

    /// <summary>Doesn't hurt this side, nor whoever it is part of (see <see cref="Health.Side"/>).</summary>
    public string Side { get; set; } = "";

    /// <summary>Throws what it hurts back, in metres a second.</summary>
    [Min(0)] public float Push { get; set; }

    /// <summary>It goes once it has worked: a medicine pack, an arrow.</summary>
    public bool Vanishes { get; set; }

    readonly Dictionary<Health, (Entity Part, float Wait)> _touching = [];

    internal static void Touched(Entity on, Entity? other, bool begins)
    {
        if (other is null || on.Get<Hurts>() is not { } hurts || Health.Of(other) is not { } health || Health.Of(on) == health) return;
        if (!begins) { if (hurts._touching.TryGetValue(health, out var there) && there.Part == other) hurts._touching.Remove(health); return; }
        if (hurts._touching.TryAdd(health, (other, 0)) && hurts.Enabled) hurts.Work(health, 0);
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var hurts in scene.Active<Hurts>().Where(h => h.Enabled && h._touching.Count > 0).ToList())
            foreach (var health in hurts._touching.Keys.ToList())
                if (health.Entity?.Scene != scene) hurts._touching.Remove(health);
                else hurts.Work(health, seconds);
    }

    void Work(Health health, float seconds)
    {
        if (!_touching.TryGetValue(health, out var touch) || Entity is not { Scene: not null } entity || ScriptRunner.IsGoing(entity)) return;
        var wait = touch.Wait - seconds;
        if (wait > 0 || float.IsNaN(wait)) { _touching[health] = touch with { Wait = wait }; return; }
        if (Side.Trim().Length > 0 && Side.Trim().Equals(health.Side.Trim(), StringComparison.OrdinalIgnoreCase)) return;
        bool worked;
        if (Amount < 0) worked = health.Heal(-Amount) > 0;
        else
        {
            var way = health.Entity!.Transform.WorldPosition() - entity.Transform.WorldPosition();
            worked = Amount > 0 && health.Hurt(Amount, entity, null, way);
            if (worked && Push > 0) Shove(health.Entity, way);
        }
        if (!worked) return;            // (tried again next frame: it may be safe only for a moment, or in full health)
        _touching[health] = touch with { Wait = Every > 0 ? Every : float.NaN };
        if (Vanishes) ScriptRunner.QueueDestroy(entity);
    }

    void Shove(Entity what, Vector3 way)
    {
        way.Y = 0;
        way = (way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitZ) + Vector3.UnitY * .4f;
        if (what.Get<Rigidbody>() is { Enabled: true, IsKinematic: false } body) body.Velocity += way * Push;
        else if (what.Get<CharacterController>() is { Enabled: true } walker) walker.Throw(way * Push);
    }
}

/// <summary>A place to come back to: whoever has <see cref="Health"/> and walks into its trigger comes back here when they are gone (<see cref="WhenGone.Respawn"/>).</summary>
public sealed class Checkpoint : Component
{
    /// <summary>Where they come back, in metres from the object's middle.</summary>
    public Vector3 Place { get; set; } = new(0, 1, 0);

    /// <summary>Only for objects with this tag (empty: anyone).</summary>
    public string OnlyTagged { get; set; } = "Player";

    /// <summary>
    /// Also kept in saved games and while the game goes on: the player starts here when the scene starts again. Only for those with an "only tagged" tag.
    /// </summary>
    public bool Remember { get; set; }

    /// <summary>The last one reached.</summary>
    [JsonIgnore, Hide] public bool IsReached { get; private set; }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Entity, Checkpoint> Reached = new();

    static string Key(Scene scene, string tag) => $"checkpoint {GameSession.Current?.KeyOf(scene) ?? scene.Name}/{tag.Trim().ToLowerInvariant()}";

    internal static void Entered(Entity on, Entity? other)
    {
        if (on.Get<Checkpoint>() is not { Enabled: true } here || Health.Of(other) is not { Entity: { } who }) return;
        if (here.OnlyTagged.Trim().Length > 0 && !who.HasTag(here.OnlyTagged.Trim())) return;
        if (Reached.TryGetValue(who, out var last))
        {
            if (last == here) return;
            last.IsReached = false;
        }
        Reached.AddOrUpdate(who, here);
        here.IsReached = true;
        if (here.Remember && here.OnlyTagged.Trim().Length > 0 && on.Scene is { } scene) Dialogue.Variables.Set(Key(scene, here.OnlyTagged), on.Id.ToString());
        on.Get<Feedback>()?.Play();
        ScriptRunner.Send(on, "OnReached", who);
    }

    (Vector3, Vector3)? Stand(Entity who)
    {
        if (Entity is not { Scene: not null } entity) return null;
        var at = entity.Transform.WorldPosition() + Vector3.Transform(Place, entity.Transform.WorldRotation());
        if (who.Parent is { } parent && Matrix4x4.Invert(parent.Transform.WorldMatrix(), out var inside)) at = Vector3.Transform(at, inside);
        return (at, new(0, entity.Transform.Rotation.Y, 0));
    }

    internal static (Vector3 Position, Vector3 Rotation)? For(Scene scene, Entity who) => Reached.TryGetValue(who, out var last) && last.Entity?.Scene == scene ? last.Stand(who) : null;

    /// <summary>Where an object begins in a scene, when a checkpoint there was reached before.</summary>
    internal static (Vector3 Position, Vector3 Rotation)? Remembered(Scene scene, Entity who)
    {
        foreach (var here in scene.Active<Checkpoint>().Where(c => c.Enabled && c.Remember && c.OnlyTagged.Trim().Length > 0 && who.HasTag(c.OnlyTagged.Trim())))
            if (Dialogue.Variables.Has(Key(scene, here.OnlyTagged)) && Dialogue.Variables.GetText(Key(scene, here.OnlyTagged)) == here.Entity!.Id.ToString())
            {
                Reached.AddOrUpdate(who, here);
                here.IsReached = true;
                return here.Stand(who);
            }
        return null;
    }
}

/// <summary>A bar of somebody's <see cref="Health"/>: the player's, a boss's, or small ones over everybody who has been hurt.</summary>
public sealed class UIHealth : UIElement
{
    public UIHealth() => (Size, Anchor, Offset) = (new(360, 26), UIAnchor.BottomLeft, new(32, -32));

    /// <summary>Whose; none: the player's.</summary>
    [JsonIgnore]
    public Entity? Of
    {
        get => OfId is { } id ? Entity?.Scene?.Find(id) : null;
        set => OfId = value?.Id;
    }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? OfId { get; set; }

    /// <summary>Instead: one over everybody else's head, once they are hurt. The element's size is each bar's.</summary>
    public bool OverHeads { get; set; }
    /// <summary>How far over an object's middle, in metres, and how far away they still show.</summary>
    public float Above { get; set; } = 1.3f;
    [Min(0)] public float Range { get; set; } = 40;

    public Vector4 Color { get; set; } = new(.85f, .25f, .25f, 1);
    /// <summary>What was just lost, before it drains away.</summary>
    public Vector4 LostColor { get; set; } = new(1, .85f, .6f, .9f);
    public Vector4 BackgroundColor { get; set; } = new(0, 0, 0, .5f);
    public float CornerRadius { get; set; } = 13;
    public bool ShowNumber { get; set; }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Health, float[]> _shown = new();

    Health? Whose(Scene scene) => Of is { } of ? of.Get<Health>() : scene.WithTag("Player").Select(e => e.Get<Health>()).FirstOrDefault(h => h is not null) ?? scene.Active<CharacterController>().Select(c => c.Entity!.Get<Health>()).FirstOrDefault(h => h is not null);

    internal void Draw(IUIPainter painter, float scale, Vector2 min, Vector2 max)
    {
        if (Entity?.Scene is not { } scene) return;
        if (!OverHeads)
        {
            if (Whose(scene) is { } whose) Bar(painter, whose, min, max, scale, 1);
            else if (GameSession.Current is null) Bar(painter, null, min, max, scale, 1);       // to see it while editing
            return;
        }
        if (Camera.MainIn(scene) is not { } camera || WholeScreen.X <= 0) return;
        var player = Whose(scene);
        var viewProjection = camera.View() * camera.Projection(WholeScreen.X / WholeScreen.Y);
        var eye = camera.Entity!.Transform.WorldPosition();
        var half = (max - min) / 2;
        foreach (var (health, far) in scene.Active<Health>().Where(h => h.Enabled && h != player && h.Share is > 0 and < 1).Select(h => (h, Vector3.Distance(eye, h.Entity!.Transform.WorldPosition())))
            .Where(h => h.Item2 < Range).OrderByDescending(h => h.Item2))
        {
            var (at, outside) = UIMarkers.Place(health.Entity!.Transform.WorldPosition() + new Vector3(0, Above, 0), viewProjection, Vector2.Zero, WholeScreen, 0);
            if (!outside) Bar(painter, health, at - half, at + half, scale, Math.Clamp((Range - far) / MathF.Max(Range * .2f, .01f), 0, 1));
        }
    }

    void Bar(IUIPainter painter, Health? health, Vector2 min, Vector2 max, float scale, float alpha)
    {
        var share = health?.Share ?? .7f;
        // What was lost stays for a moment and then runs down to what is left.
        var lost = share;
        if (health is not null)
        {
            var shown = _shown.GetValue(health, h => [h.Share]);
            if (shown[0] < share) shown[0] = share;
            else if (health.SinceHurt > .5f) shown[0] = MathF.Max(share, shown[0] - Time.UnscaledDelta * .8f);
            lost = shown[0];
        }
        Vector4 Faded(Vector4 c) => c with { W = c.W * alpha };
        var radius = MathF.Min(CornerRadius * scale, (max.Y - min.Y) / 2);
        painter.Rect(min, max, Faded(BackgroundColor), radius);
        var inset = new Vector2(MathF.Max(1, MathF.Min(3 * scale, (max.Y - min.Y) * .15f)));
        var (a, b) = (min + inset, max - inset);
        void Fill(float to, Vector4 color)
        {
            if (to <= 0) return;
            new UIImage { Color = Faded(color), CornerRadius = (radius - inset.X) / scale, Fill = UIImageFill.LeftToRight, Amount = to }.Draw(painter, scale, a, b);
        }
        if (lost > share) Fill(lost, LostColor);
        Fill(share, Color);
        if (ShowNumber && health is not null)
            UISystem.DrawText(painter, $"{MathF.Ceiling(health.Current):0} / {health.Most:0}", (max.Y - min.Y) * .62f, Faded(Vector4.One), min, max, TextAlign.Center, VerticalAlign.Middle, false, scale, new TextLook { Font = CanvasFont, Bold = true });
    }
}
