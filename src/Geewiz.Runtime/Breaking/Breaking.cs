using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>An explosion went off near this object: sent to its scripts as <c>OnExplosion(ExplosionHit hit)</c>.</summary>
/// <param name="Damage">What reaches it here: all of it in the middle, none at the edge.</param>
/// <param name="By">The object that exploded, if it was one.</param>
public sealed record ExplosionHit(Vector3 Point, float Radius, float Damage, Entity? By);

/// <summary>Damage and explosions for <see cref="Breakable"/> things, from scripts.</summary>
public static class Breaking
{
    [ThreadStatic] static int? _most;

    /// <summary>The most loose pieces there are at once; beyond it the oldest are cleared away.</summary>
    public static int MostPieces { get => _most ?? 600; set => _most = Math.Max(value, 0); }

    /// <summary>
    /// Damages whatever breaks at an object: a <see cref="Breakable"/> (on it, or on an object above it), what is left of one, or a loose piece.
    /// <paramref name="way"/> is how fast and which way it shoves what comes loose, <paramref name="radius"/> how far round the point it reaches. True if something broke.
    /// </summary>
    public static bool Damage(Entity on, float amount, Vector3 point, Vector3 way = default, float radius = 0) =>
        Hurt(on, new Blow { Point = point, Way = way, Amount = amount, Radius = radius });

    internal static Component? Target(Entity? on)
    {
        for (var at = on; at is not null; at = at.Parent)
            foreach (var component in at.Components)
                if (component is Breakable { Enabled: true, IsBroken: false } or BrokenRemains or BrokenPiece { Kind: not null }) return component;
        return null;
    }

    static bool Hurt(Entity on, in Blow blow) => Target(on) is { } target && Hurt(target, blow);

    internal static bool Hurt(Component target, in Blow blow) => target switch
    {
        Breakable whole => whole.Hurt(blow),
        BrokenRemains remains => remains.Hurt(blow.Radius > 0 ? blow : blow with { Radius = remains.Kind.HoleSize }).Count > 0,
        BrokenPiece piece => piece.Hurt(blow),
        _ => false,
    };

    /// <summary>How fast an explosion shoves something: <paramref name="push"/> metres a second for ten kilograms in the middle of it, less for what is heavier or further off.</summary>
    internal static float PushAt(float push, float distance, float radius, float kilograms) =>
        push * MathF.Max(1 - distance / MathF.Max(radius, 0.01f), 0) * Math.Clamp(MathF.Sqrt(10 / MathF.Max(kilograms, 0.01f)), 0.05f, 1.6f);

    /// <summary>
    /// Sets off an explosion: breaks what breaks, cuts trees that can be felled, shoves bodies away and tells scripts near it (<c>OnExplosion</c>).
    /// <paramref name="push"/> is the speed it gives ten kilograms right beside it, in metres a second. Returns how many things broke.
    /// </summary>
    public static int Explode(Vector3 point, float radius = 4, float damage = 100, float push = 10, bool effect = true, Entity? by = null)
    {
        if (radius <= 0 || ScriptRunner.ActiveScene is null) return 0;
        using var timed = Profiler.Scope("Explosion");
        var characters = Physics.CharactersNear(point, radius).ToDictionary(c => c.Entity, c => c.Distance);
        var near = Physics.OverlapSphere(point, radius).Concat(characters.Keys).ToArray();
        var felt = new List<(Entity, float)>();
        var broke = 0;
        var done = new HashSet<Component>();
        foreach (var entity in near)
        {
            if (entity == by || !entity.IsActiveInHierarchy()) continue;
            var distance = MathF.Min(characters.TryGetValue(entity, out var off) ? off : Away(entity, point), radius);
            var here = damage * (1 - distance / radius);
            felt.Add((entity, here));
            ScriptRunner.Send(entity, "OnExplosion", new ExplosionHit(point, radius, here, by));
            if (Target(entity) is { } target && done.Add(target))
            {
                // What is left of a wall works out for itself how much reaches each of its pieces.
                var blow = new Blow { Point = point, Amount = target is BrokenRemains or Breakable { Style: BreakStyle.WhereItIsHit } ? damage : here, Radius = radius, Burst = push };
                if (target is Breakable { Style: BreakStyle.WhereItIsHit } whole && here < whole.Strength) blow = blow with { Amount = here };
                if (Hurt(target, blow)) { broke++; continue; }
            }
            if (entity.IsActiveInHierarchy() && entity.Get<Rigidbody>() is { Enabled: true, IsKinematic: false } body)
            {
                var away = body.CenterOfMassWorld - point;
                away = away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.UnitY;
                body.Velocity += Vector3.Normalize(away + Vector3.UnitY * 0.25f) * PushAt(push, distance, radius, body.Mass);
                body.AngularVelocity += Vector3.Cross(Vector3.UnitY, away) * (PushAt(push, distance, radius, body.Mass) * 0.4f);
            }
        }
        Health.Blast(felt, point, by);
        if (damage > 0 && FellableTrees.Chop(point, Vector3.UnitX, 0, radius) is { } tree)
        {
            var way = tree.Point - point;
            FellableTrees.Chop(point, way.LengthSquared() > 1e-4f ? Vector3.Normalize(way) : Vector3.UnitX, damage, radius);
        }
        if (effect) Distortion.Shock(point, radius * 1.5f, .8f, .45f);
        if (effect && ParticleSystem.Spawn(ParticlePreset.Explosion, point) is { } fire)
        {
            var size = Math.Clamp(radius / 3, 0.3f, 4);
            (fire.SizeMin, fire.SizeMax, fire.SpeedMin, fire.SpeedMax) = (fire.SizeMin * size, fire.SizeMax * size, fire.SpeedMin * size, fire.SpeedMax * size);
        }
        return broke;
    }

    /// <summary>How far a point is from an object's nearest side.</summary>
    static float Away(Entity entity, Vector3 point)
    {
        if (Target(entity) is { } target)
        {
            var (turn, place) = Breakable.Frame(target.Entity!);
            var at = Vector3.Transform(point - place, Quaternion.Inverse(turn));
            if (target is Breakable whole && whole.Shape() is { } shape) return Vector3.Distance(at, Vector3.Clamp(at, shape.Min, shape.Max));
            if (target is BrokenRemains { Pieces.Count: > 0 } remains) return remains.Pieces.Min(p => Vector3.Distance(at, Vector3.Clamp(at, p.Cut.Min, p.Cut.Max)));
        }
        var origin = entity.Transform.WorldPosition();
        return Physics.Raycast(point, origin - point, out var hit, 1000, false, null) && hit.Entity == entity ? hit.Distance : Vector3.Distance(origin, point);
    }

    /// <summary>Something ran into something. <paramref name="towards"/> points from what hit to what was struck.</summary>
    internal static void Rammed(Entity struck, Entity by, Vector3 point, Vector3 towards, float speed, Vector3 motion, Vector3 motionOfOther)
    {
        if (struck.Scene is not { } scene || !BreakState.Of(scene).Any) return;
        if (struck.Get<Explosive>() is { Enabled: true, When: ExplodeWhen.Touched } charge) charge.Light(BreakState.Of(scene));
        if (Target(struck) is not { } target) return;
        var (needed, strength) = target switch
        {
            Breakable { BreaksOnImpact: true } whole => (whole.BreakingMomentum, whole.Strength),
            BrokenRemains { Kind: { OnImpact: true } kind, Age: > 0.1f } => (kind.Momentum, kind.Strength),
            BrokenPiece piece => (piece.Threshold, (piece.Kind?.Strength ?? 0) * 0.6f),
            _ => (float.MaxValue, 0),
        };
        if (needed == float.MaxValue) return;
        static float Mass(Entity e) => Tyre.BodyOf(e) is { Enabled: true, IsKinematic: false } body ? body.Mass : float.PositiveInfinity;
        var (own, other) = (Mass(struck), Mass(by));
        if (float.IsInfinity(own) && float.IsInfinity(other)) return;
        // How much of a blow it is, is up to the lighter of the two.
        var weight = float.IsInfinity(own) ? other : float.IsInfinity(other) ? own : own * other / (own + other);
        var momentum = weight * speed;
        if (momentum < needed) return;
        var times = MathF.Min(momentum / MathF.Max(needed, 0.01f), 30);
        var hole = target switch { Breakable whole => whole.HoleSize, BrokenRemains remains => remains.Kind.HoleSize, _ => 0.3f };
        var solid = float.IsInfinity(other);
        var blow = new Blow
        {
            Point = point, Amount = strength * MathF.Max(times, 1.05f), Radius = hole * MathF.Min(MathF.Cbrt(times), 2.5f),
            Way = solid ? Vector3.Zero : motionOfOther * 0.55f, Before = float.IsInfinity(own) ? null : motion, Off = solid ? towards : null, By = !solid && times > 1.2f && by.Get<BrokenPiece>() is null ? by : null,
        };
        if (!Hurt(target, blow)) return;
        // What broke it goes on through with what it has left; physics had stopped it dead.
        if (!solid && Tyre.BodyOf(by) is { IsKinematic: false } through && through.Entity?.IsActiveInHierarchy() == true)
            through.Velocity = motionOfOther * (1 - 0.6f * needed / MathF.Max(momentum, 0.01f));
    }
}

/// <summary>What is broken in a scene, and what holds up what.</summary>
internal sealed class BreakState
{
    static readonly ConditionalWeakTable<Scene, BreakState> States = new();
    public static BreakState Of(Scene scene) => States.GetValue(scene, static s => new BreakState(s));

    readonly WeakReference<Scene> _scene;
    BreakState(Scene scene) => _scene = new(scene);

    static int _warm;

    /// <summary>
    /// The first time anything breaks, all the code for it has to be made ready, which would show as a stutter. So as soon as a game has something breakable in it, a few things are
    /// broken once out of sight: in a scene of their own, on a thread of their own.
    /// </summary>
    internal static Thread? WarmUp()
    {
        if (Interlocked.Exchange(ref _warm, 1) != 0) return null;
        var thread = new Thread(static () =>
        {
            try
            {
                for (var round = 0; round < 4; round++)
                {
                    var scene = new Scene();
                    Entity Put(Vector3 at, Vector3 size, params Component[] more)
                    {
                        var entity = new Entity { Name = "Warm Up" };
                        (entity.Transform.Position, entity.Transform.Scale) = (at, size);
                        entity.Add(new MeshRenderer());
                        entity.Add(Collider.Box());
                        foreach (var component in more) entity.Add(component);
                        scene.Attach(entity, null);
                        return entity;
                    }
                    Breakable Of(BreakMaterial material) { var made = new Breakable { Seed = round + 1000 }; made.Use(material); return made; }
                    Put(new(0, -0.5f, 0), new(40, 1, 40));
                    var things = new[] { BreakMaterial.Brick, BreakMaterial.Wood, BreakMaterial.Glass, BreakMaterial.Concrete }
                        .Select((m, i) => Put(new(i * 4, 1, 0), new(2, 2, m == BreakMaterial.Concrete ? 1 : 0.2f), Of(m))).ToList();
                    things.Add(Put(new(0, 3, 5), Vector3.One, Of(BreakMaterial.Pottery), new Rigidbody { Mass = 20, Velocity = new(0, -9, 0) }));
                    // (Only physics and what steps with it, not a whole game: that would start over the real one's cursor and pointer.)
                    using var world = new PhysicsWorld(scene);
                    (Physics.World, ScriptRunner.ActiveScene) = (world, scene);
                    void Run(int steps) { for (var i = 0; i < steps; i++) { Vehicles.Step(scene, 1 / 60f); world.Step(1 / 60f); } }
                    Run(5);
                    foreach (var thing in things.Take(4)) Breaking.Damage(thing, 1000, thing.Transform.WorldPosition(), new(0, 0, -4), 0.6f);
                    Run(40);
                    (Physics.World, ScriptRunner.ActiveScene) = (null, null);
                }
            }
            catch (Exception e) { Core.Log.Warning($"Getting breaking ready failed (things still break): {e.Message}"); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Breaking warm-up" };
        thread.Start();
        return thread;
    }

    public readonly RandomStream Random = new(20261229);
    /// <summary>There is something in the scene that can break.</summary>
    public bool Any { get; private set; }

    readonly List<BrokenPiece> _loose = [];
    readonly List<(Explosive Charge, Vector3 At, float Left)> _lit = [];
    int _check;     // physics steps until support is looked at again (0: no need)

    /// <summary>Loose pieces are kept together in the Hierarchy, under an object of their own.</summary>
    readonly Dictionary<string, Entity> _heaps = [];

    public void Add(Entity piece, BreakKind kind)
    {
        if (!_scene.TryGetTarget(out var scene)) return;
        var name = $"{kind.Name} Pieces";
        if (!_heaps.TryGetValue(name, out var heap) || heap.Scene != scene) scene.Attach(_heaps[name] = heap = new Entity { Name = name }, null);
        scene.Attach(piece, heap);
        Any = true;
        var broken = piece.Get<BrokenPiece>()!;
        _loose.Add(broken);
        // Too many: the oldest go early.
        var over = _loose.Count(p => p.Remaining >= 0) - Breaking.MostPieces;
        foreach (var old in _loose) { if (over <= 0) break; if (old.Remaining < 0) continue; old.Remaining = -0.0001f; over--; }
    }

    public void Light(Explosive charge, Vector3 at, float seconds) => _lit.Add((charge, at, seconds));

    /// <summary>Something solid went: agents' ground there is worked out again, and so is what still holds up what.</summary>
    public void Changed(Vector3 min, Vector3 max, Quaternion turn, Vector3 place)
    {
        _check = 2;     // once physics has caught up
        if (!_scene.TryGetTarget(out var scene)) return;
        var (centre, half) = (place + Vector3.Transform((min + max) / 2, turn), (max - min) / 2);
        var m = Matrix4x4.CreateFromQuaternion(turn);
        var reach = Vector3.Abs(new Vector3(m.M11, m.M12, m.M13)) * half.X + Vector3.Abs(new Vector3(m.M21, m.M22, m.M23)) * half.Y + Vector3.Abs(new Vector3(m.M31, m.M32, m.M33)) * half.Z;
        NavMesh.SceneryChanged(scene, centre - reach, centre + reach);
    }

    // ---------------------------------------------------------------- every step

    public static void Step(Scene scene, List<Breakable> whole, List<BrokenRemains> remains, List<Explosive> charges, float dt)
    {
        if (whole.Count == 0 && remains.Count == 0 && charges.Count == 0 && !States.TryGetValue(scene, out _)) return;
        Of(scene).Step(whole, remains, charges, dt);
    }

    void Step(List<Breakable> whole, List<BrokenRemains> remains, List<Explosive> charges, float dt)
    {
        if (_warm == 0 && whole.Count > 0 && GameSession.Current is not null) WarmUp();
        Any = whole.Count > 0 || remains.Count > 0 || charges.Count > 0 || _loose.Count > 0;
        if (!Any && _lit.Count == 0) return;
        foreach (var one in remains) one.Age += dt;
        _loose.RemoveAll(p => p.Entity?.Scene is null || !p.Step(dt));
        foreach (var (name, heap) in _heaps.ToList())
            if (heap.Scene is null || heap.Children.Count == 0)
            {
                _heaps.Remove(name);
                if (heap.Scene is not null) ScriptRunner.QueueDestroy(heap);
            }

        foreach (var charge in charges) charge.Step(this);
        for (var i = _lit.Count - 1; i >= 0; i--)
        {
            var (charge, at, left) = _lit[i];
            if (charge.Entity is { Scene: not null } carrier && carrier.IsActiveInHierarchy()) at = carrier.Transform.WorldPosition();
            _lit[i] = (charge, at, left - dt);
            if (left - dt > 0) continue;
            _lit.RemoveAt(i);
            charge.GoOff(at);
        }

        var fresh = false;
        foreach (var one in whole)
        {
            if (one.WasHeld is not null) continue;
            fresh = true;
            if (one.Pattern != BreakPattern.Shards) one.Cuts();     // the pieces, ready before they are needed
        }
        if (_check == 0 && fresh) _check = 2;
        if (_check > 0 && --_check == 0)
            using (Profiler.Scope("Support")) CheckSupport(whole, remains);
    }

    // ---------------------------------------------------------------- what holds up what

    const float Near = 0.03f;

    static bool Moves(Entity entity) => Tyre.BodyOf(entity) is { Enabled: true, IsKinematic: false };

    static IEnumerable<Entity> Touching(Vector3 min, Vector3 max, Quaternion turn, Vector3 place, Entity? but) =>
        Physics.OverlapBox(place + Vector3.Transform((min + max) / 2, turn), (max - min) / 2 + new Vector3(Near), turn).Where(e => !Moves(e) && !Under(e, but));

    static bool Under(Entity? entity, Entity? above)
    {
        if (above is null) return false;
        for (var at = entity; at is not null; at = at.Parent) if (at == above) return true;
        return false;
    }

    /// <summary>What holds each piece of something that is breaking.</summary>
    public static void FindSupport(HeldPiece[] pieces, BreakSupport by, Quaternion turn, Vector3 place, Entity? itself)
    {
        if (by == BreakSupport.WhatItTouches)
        {
            var (low, high) = (pieces.Aggregate(new Vector3(float.MaxValue), (m, p) => Vector3.Min(m, p.Cut.Min)), pieces.Aggregate(new Vector3(float.MinValue), (m, p) => Vector3.Max(m, p.Cut.Max)));
            foreach (var piece in pieces)
            {
                // Only pieces on the outside can touch anything else... unless something runs into the middle of it, which counts as well.
                piece.Touches = [.. Touching(piece.Cut.Min, piece.Cut.Max, turn, place, itself)];
                piece.Anchored = piece.Touches.Count > 0;
            }
            if (pieces.Any(p => p.Anchored)) return;
        }
        // Its foot: the lowest pieces, whichever way up it stands.
        float Low(HeldPiece p)
        {
            var (centre, half) = ((p.Cut.Min + p.Cut.Max) / 2, (p.Cut.Max - p.Cut.Min) / 2);
            var up = Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(turn));
            return Vector3.Dot(centre, up) - Vector3.Dot(half, Vector3.Abs(up));
        }
        var lows = pieces.Select(Low).ToArray();
        var foot = lows.Min();
        for (var i = 0; i < pieces.Length; i++) pieces[i].Fixed = lows[i] < foot + 0.05f;
    }

    void CheckSupport(List<Breakable> whole, List<BrokenRemains> remains)
    {
        // From everything solid outwards, through whatever leans on it.
        var links = new Dictionary<object, List<object>>();
        var held = new HashSet<object>();
        var queue = new Queue<object>();
        void Hold(object thing) { if (held.Add(thing)) queue.Enqueue(thing); }
        void Join(object a, object b)
        {
            (links.TryGetValue(a, out var x) ? x : links[a] = []).Add(b);
            (links.TryGetValue(b, out var y) ? y : links[b] = []).Add(a);
        }
        void Lean(object thing, IEnumerable<Entity> on, Vector3 min, Vector3 max, Quaternion turn, Vector3 place)
        {
            foreach (var entity in on)
                switch (Breaking.Target(entity))
                {
                    case Breakable other when other != thing:
                        if (other.HeldBy == BreakSupport.WhatItTouches) Join(thing, other); else Hold(thing);
                        break;
                    case BrokenRemains other:
                        var (centre, reach) = (place + Vector3.Transform((min + max) / 2, turn), (max - min).Length() / 2 + Near);
                        var (otherTurn, otherPlace) = Breakable.Frame(other.Entity!);
                        var at = Vector3.Transform(centre - otherPlace, Quaternion.Inverse(otherTurn));
                        foreach (var piece in other.Pieces)
                        {
                            // Boxes, each seen from the other's middle: near enough for bricks and lumps.
                            var closest = Vector3.Clamp(at, piece.Cut.Min, piece.Cut.Max);
                            if (Vector3.Distance(at, closest) > reach) continue;
                            var back = Vector3.Transform(otherPlace + Vector3.Transform(closest, otherTurn) - place, Quaternion.Inverse(turn));
                            var box = Vector3.Clamp(back, min, max);
                            var there = Vector3.Transform(place + Vector3.Transform(box, turn) - otherPlace, Quaternion.Inverse(otherTurn));
                            if (Vector3.Distance(there, Vector3.Clamp(there, piece.Cut.Min, piece.Cut.Max)) <= Near * 1.5f) Join(thing, piece);
                        }
                        break;
                    case null: Hold(thing); break;
                }
        }

        var intact = whole.Where(b => !b.IsBroken && b.Entity is { } e && !Moves(e)).ToList();
        foreach (var one in intact)
        {
            if (one.HeldBy != BreakSupport.WhatItTouches || one.WasHeld == false) { Hold(one); continue; }
            if (one.Shape() is not { } shape) continue;
            var (turn, place) = Breakable.Frame(one.Entity!);
            Lean(one, Touching(shape.Min, shape.Max, turn, place, one.Entity), shape.Min, shape.Max, turn, place);
        }
        var standing = remains.Where(r => !r.IsFalling && r.Pieces.Count > 0).ToList();
        foreach (var one in standing)
        {
            var (turn, place) = Breakable.Frame(one.Entity!);
            foreach (var piece in one.Pieces)
            {
                if (piece.Fixed) Hold(piece);
                foreach (var other in piece.Links) Join(piece, other);
                if (piece.Touches.Count == 0) continue;
                if (piece.Touches.Any(t => t.Scene is null || !t.IsActiveInHierarchy() || Moves(t))) piece.Touches = [.. Touching(piece.Cut.Min, piece.Cut.Max, turn, place, one.Entity)];
                Lean(piece, piece.Touches, piece.Cut.Min, piece.Cut.Max, turn, place);
            }
        }
        while (queue.TryDequeue(out var thing)) if (links.TryGetValue(thing, out var next)) foreach (var other in next) Hold(other);

        foreach (var one in intact)
        {
            if (one.WasHeld is null) one.WasHeld = held.Contains(one);
            else if (one.WasHeld == true && !held.Contains(one)) { one.Fall(); _check = 2; }
        }
        foreach (var one in standing)
        {
            // Held by itself, or by something outside that is.
            foreach (var piece in one.Pieces) piece.Anchored = held.Contains(piece) && piece.Touches.Count > 0;
            if (one.Pieces.All(held.Contains)) continue;
            one.Settle(Vector3.Zero, Vector3.Zero);
            _check = 2;
        }
    }

    // ---------------------------------------------------------------- dust and noise

    public static void Puff(BreakKind kind, Vector3 point, Vector3 size, Vector3 middle, float share = 1)
    {
        if (kind.Sound.Length > 0) Audio.PlayOneShot(kind.Sound, point, MathF.Sqrt(share), pitch: 0.9f + 0.2f * (float)((Time.Elapsed * 7.31f) % 1));
        if (kind.Dust is not { } color || ScriptRunner.ActiveScene is null || ParticleSystem.Spawn(ParticlePreset.Smoke, middle) is not { } dust) return;
        var big = Math.Clamp(size.Length() / 2, 0.2f, 3);
        dust.Entity!.Name = "Dust";
        (dust.Rate, dust.BurstCount, dust.BurstTime, dust.Duration) = (0, (int)Math.Clamp(14 * big * share, 4, 40), 0, 0.2f);
        (dust.Shape, dust.ShapeSize) = (ParticleEmitterShape.Box, Vector3.Max(size * 0.8f, new Vector3(0.05f)));
        (dust.LifetimeMin, dust.LifetimeMax, dust.SpeedMin, dust.SpeedMax) = (0.7f, 1.8f, 0.2f, 0.9f);
        (dust.SizeMin, dust.SizeMax, dust.EndSize) = (0.25f * big, 0.6f * big, 2.2f);
        (dust.StartColor, dust.StartColor2, dust.EndColor) = (color, color * new Vector4(0.85f, 0.85f, 0.85f, 1), color with { W = 0 });
        dust.Gravity = 0.04f;
    }
}
