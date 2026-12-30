using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

public sealed partial class NavAgent
{
    /// <summary>The link it is crossing now (a jump, a ladder, a door), or null while it walks.</summary>
    [JsonIgnore, Hide] public NavCrossing? Crossing => _over?.Link;

    /// <summary>How far ahead it looks out for others, in seconds.</summary>
    const float LookAhead = 1.6f;

    /// <summary>How open a door must be to walk through, 0 to 1.</summary>
    const float OpenEnough = .75f;

    IReadOnlyList<NavCrossing?> _links = [];
    float _sinceSeen, _stuck;
    Over? _over;

    // This frame's: where it would walk with nobody about, and the velocity that takes.
    Vector3 _plan;
    int _planNext;
    Vector2 _wish, _steer;

    sealed class Over
    {
        public required NavCrossing Link;
        public required Vector3[] Points;
        public required float Seconds;
        public float Gone, Waited;
        public bool Going;
        public bool Forward;
    }

    /// <summary>A character that walks for it.</summary>
    CharacterMovement? Mover => Entity?.Get<CharacterMovement>() is { Enabled: true } mover && Entity.Get<CharacterController>() is { Enabled: true } ? mover : null;

    float Room => Radius > 0 ? Radius : Mover is not null ? Entity!.Get<CharacterController>()!.Radius : NavMesh.Active?.Settings.AgentRadius ?? .5f;

    static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    // ---------------------------------------------------------------- each frame

    /// <summary>Every agent in the scene takes a step (after the Planners, so what they just decided is acted on this frame).</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        var agents = scene.Active<NavAgent>().Where(a => a.Enabled).ToList();
        if (agents.Count == 0) return;
        foreach (var agent in agents) agent.Plan(scene, seconds);
        if (seconds > 0 && agents.Any(a => a.AvoidOthers && a._wish != default)) Avoid(scene, agents, seconds);
        foreach (var agent in agents) if (agent.Entity?.Scene is not null) agent.Step(scene, seconds);
        foreach (var agent in agents) if (agent.Entity?.Scene is not null) agent.Tell(seconds);
    }

    Animator? _animator;
    bool _looked;
    float _pace;

    /// <summary>Its Animator (its own or its body's) hears how it goes, as from a Character Movement, which does this itself where there is one.</summary>
    void Tell(float seconds)
    {
        if (!_looked) (_looked, _animator) = (true, Entity!.SelfAndDescendants().Select(e => e.Get<Animator>()).FirstOrDefault(a => a is not null));
        if (_animator is null || Mover is not null || seconds <= 0) return;
        var over = _over is { Going: true } ? _over.Link.Kind : NavLinkKind.Walk;
        var now = State == NavAgentState.Moving && _over is not { Going: false } ? Velocity : Vector3.Zero;
        _pace += (new Vector2(now.X, now.Z).Length() - _pace) * MathF.Min(1, seconds * 12);
        var state = over switch
        {
            NavLinkKind.Jump or NavLinkKind.Drop => MoveState.Falling, NavLinkKind.Vault => MoveState.Vaulting, NavLinkKind.Ladder => MoveState.OnLadder, _ => MoveState.Walking,
        };
        MoveTelling.Tell(_animator, state, _pace, now.Y, state == MoveState.OnLadder ? now.Y : 0);
    }

    /// <summary>Where it would be after this frame, alone.</summary>
    void Plan(Scene scene, float seconds)
    {
        (_wish, _steer) = (default, default);
        if (State == NavAgentState.Moving && _version != NavMesh.Version) Repath(); // the mesh was baked again, or a door opened: the path may no longer hold
        if (_over is not null || State != NavAgentState.Moving) return;
        if (Mover is { } mover)
        {
            var at = Feet;
            // Its feet don't go exactly where they're told, so a corner is passed once it is near.
            while (_next < _corners.Length - 1 && LinkFrom(_next) is null && Vector2.Distance(Flat(at), Flat(_corners[_next])) < .3f) _next++;
            if (_next >= _corners.Length) { State = NavAgentState.Arrived; return; }
            var way = Flat(_corners[_next] - at);
            var far = way.Length();
            var last = _next == _corners.Length - 1;
            var fast = MathF.Max(Speed, 0) * (last ? Math.Clamp((far - StoppingDistance * .5f) / .6f, .25f, 1) : 1);
            _wish = far > 1e-4f ? way / far * fast : default;
        }
        else
        {
            (_plan, _planNext) = Along(Feet, MathF.Max(Speed, 0) * seconds);
            _wish = seconds > 0 ? Flat(_plan - Feet) / seconds : default;
        }
        _steer = _wish;
    }

    NavCrossing? LinkFrom(int corner) => corner >= 0 && corner < _links.Count ? _links[corner] : null;

    /// <summary>So far along the path, no further than the start of the next link; and the corner that comes next.</summary>
    (Vector3, int) Along(Vector3 position, float budget)
    {
        var next = _next;
        while (budget > 1e-5f && next < _corners.Length)
        {
            var toCorner = _corners[next] - position;
            var distance = toCorner.Length();
            if (distance > budget) return (position + toCorner / distance * budget, next);
            position = _corners[next];
            budget -= distance;
            if (LinkFrom(next) is not null) return (position, next);
            next++;
        }
        return (position, next);
    }

    void Step(Scene scene, float seconds)
    {
        Velocity = Vector3.Zero;
        if (_over is not null) { Cross(scene, seconds); return; }
        if (State != NavAgentState.Moving) return;

        var before = Feet;
        var stop = Math.Max(StoppingDistance, _stopWithin);
        var mover = Mover;
        var position = before;
        if (mover is not null)
        {
            var fast = _steer.Length();
            var run = Speed > mover.WalkSpeed + .01f;
            var top = MathF.Max(run ? mover.RunSpeed : mover.WalkSpeed, .01f);
            if (fast > 1e-3f) mover.Go(new Vector3(_steer.X, 0, _steer.Y) / fast * MathF.Min(fast / top, 1), run);
            Velocity = Entity!.Get<CharacterController>()!.Velocity;
        }
        else if (_steer == _wish) (position, _next) = (_plan, _planNext);
        else
        {
            var to = before + new Vector3(_steer.X, 0, _steer.Y) * seconds;
            position = NavMesh.Slide(before, to, out var slid) ? slid : before;
            if (_next < _corners.Length && LinkFrom(_next) is null && Vector2.Distance(Flat(position), Flat(_corners[_next])) < .15f) _next++;
        }

        // Pushed off its line, or held up: it goes for the next corner once that is in sight, and looks for the way again when it has lost it.
        _sinceSeen += seconds;
        if (mover is not null || _steer != _wish)
        {
            if (_next + 1 < _corners.Length && LinkFrom(_next) is null && _sinceSeen > .15f && !NavMesh.Raycast(position, _corners[_next + 1], out _)
                && MathF.Abs(position.Y - _corners[_next + 1].Y) < 1) _next++;
            if (_sinceSeen > .5f)
            {
                _sinceSeen = 0;
                if (_next < _corners.Length && NavMesh.Raycast(position, _corners[_next], out var wall) && Vector2.Distance(Flat(wall), Flat(_corners[_next])) > .4f && !Look()) return;
            }
        }

        RemainingDistance = Remaining(position);
        var near = mover is not null ? MathF.Max(stop, .15f) : stop;
        if (_next >= _corners.Length || RemainingDistance <= near) State = NavAgentState.Arrived;
        else if (_wish != default && seconds > 0)
        {
            var got = mover is not null ? Vector2.Dot(Flat(Velocity), Vector2.Normalize(_wish)) : Vector2.Dot(Flat(position - before) / seconds, Vector2.Normalize(_wish));
            _stuck = got < _wish.Length() * .15f ? _stuck + seconds : MathF.Max(0, _stuck - seconds * 2);
            // Somebody is standing where it wants to be, for good: this is as near as it gets.
            if (_stuck > .4f && CrowdedOut(scene, position)) State = NavAgentState.Arrived;
            else if (_stuck > 2 && !Look()) return;
        }
        if (mover is null)
        {
            PutFeetAt(position);
            Velocity = seconds > 0 ? (position - before) / seconds : Vector3.Zero;
            Face(position - before, seconds);
        }

        if (State == NavAgentState.Moving && LinkFrom(_next) is { } link && _next + 1 < _corners.Length && Vector2.Distance(Flat(position), Flat(_corners[_next])) < (mover is not null || _steer != _wish ? .35f : .02f))
            Begin(link, position, _corners[_next + 1]);
    }

    /// <summary>Looks for the way again from where it is. Whether it is still on its way.</summary>
    bool Look()
    {
        Repath();
        return State == NavAgentState.Moving;
    }

    /// <summary>Whether others who have arrived at the same place are between it and there.</summary>
    bool CrowdedOut(Scene scene, Vector3 at)
    {
        if (RemainingDistance > Room * 12) return false;
        foreach (var other in scene.Active<NavAgent>())
            if (other != this && other.Enabled && other.State == NavAgentState.Arrived && Vector2.Distance(Flat(other.Destination), Flat(Destination)) < (Room + other.Room) * 2
                && Vector2.Distance(Flat(other.Feet), Flat(at)) < (Room + other.Room) * 1.35f) return true;
        return false;
    }

    void Face(Vector3 moved, float seconds)
    {
        if (!FaceMovement || Flat(moved).LengthSquared() <= 1e-8f) return;
        var transform = Entity!.Transform;
        var wanted = MathF.Atan2(-moved.X, -moved.Z) * 180 / MathF.PI; // the way it faces is its −Z
        var current = transform.Rotation;
        var turn = Maths.DeltaAngle(current.Y, wanted);
        var limit = MathF.Max(TurnSpeed, 0) * seconds;
        transform.Rotation = new Vector3(current.X, current.Y + Math.Clamp(turn, -limit, limit), current.Z);
    }

    float Remaining(Vector3 from)
    {
        var total = 0f;
        var at = from;
        for (var i = _next; i < _corners.Length; i++)
        {
            total += Vector3.Distance(at, _corners[i]);
            at = _corners[i];
        }
        return total;
    }

    // ---------------------------------------------------------------- round each other

    readonly record struct Body(NavAgent? Agent, Entity Entity, Vector3 Feet, Vector2 Velocity, float Room);

    static void Avoid(Scene scene, List<NavAgent> agents, float seconds)
    {
        var bodies = new List<Body>();
        foreach (var agent in agents)
            if (agent._over is not { Going: true }) bodies.Add(new(agent, agent.Entity!, agent.Feet, Flat(agent.Velocity), agent.Room));
        foreach (var player in scene.Active<CharacterController>())
            if (player.Enabled && player.Entity!.Get<NavAgent>() is not { Enabled: true }) bodies.Add(new(null, player.Entity, player.Feet, Flat(player.Velocity), player.Radius));
        if (bodies.Count < 2) return;

        // Squares as wide as the furthest anybody looks, so that only the nine round one are searched.
        var reach = 1f;
        foreach (var agent in agents) reach = MathF.Max(reach, MathF.Min(agent.Speed * LookAhead * 1.5f, 12) + agent.Room * 2);
        var squares = new Dictionary<(int, int), List<int>>();
        (int, int) SquareOf(Vector3 p) => ((int)MathF.Floor(p.X / reach), (int)MathF.Floor(p.Z / reach));
        for (var i = 0; i < bodies.Count; i++)
        {
            if (!squares.TryGetValue(SquareOf(bodies[i].Feet), out var list)) squares[SquareOf(bodies[i].Feet)] = list = [];
            list.Add(i);
        }

        var near = new List<(float Far, NavAvoidance.Neighbour Seen)>();
        Span<NavAvoidance.Neighbour> seen = stackalloc NavAvoidance.Neighbour[NavAvoidance.Most];
        foreach (var me in bodies)
        {
            if (me.Agent is not { AvoidOthers: true } agent || agent._wish == default) continue;
            near.Clear();
            var (x, z) = SquareOf(me.Feet);
            for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                    if (squares.TryGetValue((x + dx, z + dz), out var list))
                        foreach (var i in list)
                        {
                            var other = bodies[i];
                            if (other.Entity == me.Entity || MathF.Abs(other.Feet.Y - me.Feet.Y) > 1.5f) continue;
                            var offset = Flat(other.Feet - me.Feet);
                            var far = offset.Length();
                            if (far > reach) continue;
                            // One that is on its way as well does its part; one that stands, or a player, doesn't.
                            var shares = other.Agent is { AvoidOthers: true } them && them._wish != default;
                            var share = !shares || other.Agent!.Priority > agent.Priority ? 1 : other.Agent!.Priority < agent.Priority ? 0 : .5f;
                            near.Add((far, new(offset, other.Velocity, me.Room + other.Room, share)));
                        }
            if (near.Count == 0) continue;
            near.Sort((a, b) => a.Far.CompareTo(b.Far));
            var count = Math.Min(near.Count, seen.Length);
            for (var i = 0; i < count; i++) seen[i] = near[i].Seen;
            agent._steer = NavAvoidance.Steer(agent._wish, me.Velocity, MathF.Max(agent.Speed, .01f), seen[..count], LookAhead, seconds);
        }
    }

    // ---------------------------------------------------------------- over links

    void Begin(NavCrossing link, Vector3 from, Vector3 to)
    {
        var forward = Vector3.DistanceSquared(from, link.From) <= Vector3.DistanceSquared(from, link.To);
        var (points, seconds) = Way(link, from, to, forward);
        _over = new Over { Link = link, Points = points, Seconds = seconds, Forward = forward };
        link.Users.Add(this);
        _next += 2;             // past the corners at both its ends
        (_stuck, _sinceSeen) = (0, 0);
    }

    void LeaveCrossing()
    {
        _over?.Link.Users.Remove(this);
        _over = null;
    }

    /// <summary>Where its feet go, at even steps of time, and how long that takes.</summary>
    (Vector3[], float) Way(NavCrossing link, Vector3 from, Vector3 to, bool forward)
    {
        var far = Vector3.Distance(from, to);
        switch (link.Kind)
        {
            case NavLinkKind.Teleport: return ([to, to], 0);
            case NavLinkKind.Ladder:
            {
                var (low, high) = from.Y < to.Y ? (from, to) : (to, from);
                // Up in front of it (or, for a link of one's own, straight up from the foot), a little over the top, and onto the floor.
                var rungs = link.Source is Ladder ladder ? ladder.Foot + ladder.Out * MathF.Min(Room * .8f, .35f) : low;
                var bottom = rungs with { Y = low.Y };
                var top = rungs + (link.Source is Ladder l ? l.Up * MathF.Max(high.Y - low.Y, 0) / MathF.Max(l.Up.Y, .2f) : new(0, high.Y - low.Y, 0));
                Vector3[] climb = [low, bottom, top with { Y = high.Y + .05f }, high];
                if (from.Y >= to.Y) Array.Reverse(climb);
                return Evenly(climb, MathF.Max(ClimbSpeed, .1f));
            }
            case NavLinkKind.Jump or NavLinkKind.Drop or NavLinkKind.Vault:
            {
                var g = MathF.Max(-Physics.Gravity.Y, 1);
                // A vault goes over what is there; the ends are at much the same height.
                var peak = MathF.Max(from.Y, to.Y) + MathF.Max(link.Height, .05f);
                var (up, down) = (MathF.Sqrt(2 * (peak - from.Y) / g), MathF.Sqrt(2 * (peak - to.Y) / g));
                var seconds = up + down;
                var slowest = link.Kind == NavLinkKind.Vault ? far / 2.2f : far / MathF.Max(Speed * 1.6f, 1);
                var points = new Vector3[17];
                for (var i = 0; i < points.Length; i++)
                {
                    var t = i / (points.Length - 1f);
                    var time = t * seconds - up;
                    points[i] = Vector3.Lerp(from, to, t) with { Y = peak - g / 2 * time * time };
                }
                return (points, MathF.Max(seconds, slowest));
            }
            default: return Evenly([from, to], MathF.Max(Speed, .1f));
        }
    }

    static (Vector3[], float) Evenly(Vector3[] corners, float speed)
    {
        var length = 0f;
        for (var i = 1; i < corners.Length; i++) length += Vector3.Distance(corners[i - 1], corners[i]);
        if (length < 1e-4f) return ([corners[0], corners[^1]], 0);
        var points = new List<Vector3> { corners[0] };
        for (var i = 1; i < corners.Length; i++)
        {
            var steps = Math.Max(1, (int)MathF.Round(Vector3.Distance(corners[i - 1], corners[i]) / .1f));
            for (var s = 1; s <= steps; s++) points.Add(Vector3.Lerp(corners[i - 1], corners[i], (float)s / steps));
        }
        return ([.. points], length / speed);
    }

    void Cross(Scene scene, float seconds)
    {
        var over = _over!;
        var link = over.Link;
        var mover = Mover;
        if (!over.Going)
        {
            if (!MayStart(over, seconds))
            {
                over.Waited += seconds;
                Face(over.Points[^1] - over.Points[0], seconds);
                // Shut in its face, turned off, or taken for too long: another way, if there is one.
                if (!link.Lets(this) || over.Waited > 8) { LeaveCrossing(); if (State == NavAgentState.Moving) Repath(); }
                return;
            }
            (over.Going, link.LastTaken) = (true, Time.Elapsed);
            ScriptRunner.Send(Entity!, "OnNavLink", link.Kind);
            if (_over != over) return;                      // a script sent it elsewhere
            if (mover is not null && link.Kind is not (NavLinkKind.Door or NavLinkKind.Walk or NavLinkKind.Teleport))
                mover.TakeWay(link.Kind switch { NavLinkKind.Ladder => MoveState.OnLadder, NavLinkKind.Vault => MoveState.Vaulting, _ => MoveState.Falling },
                    link.Source?.Entity ?? NavMeshSurface.Of(scene)?.Entity ?? Entity!, over.Seconds, over.Points);
        }

        over.Gone += seconds;
        var end = over.Points[^1];
        var before = Feet;
        if (mover is not null)
        {
            var controller = Entity!.Get<CharacterController>()!;
            Velocity = controller.Velocity;
            if (link.Kind == NavLinkKind.Teleport) controller.Place(end + new Vector3(0, controller.Height / 2 + .02f, 0));
            else if (link.Kind is NavLinkKind.Door or NavLinkKind.Walk)
            {
                var way = Flat(end - before);
                if (way.Length() > .25f && over.Gone < over.Seconds * 3 + 2) { mover.Go(new Vector3(way.X, 0, way.Y) / way.Length() * MathF.Min(Speed / MathF.Max(mover.WalkSpeed, .01f), 1)); return; }
            }
            else if (mover.OnItsWay) return;
        }
        else
        {
            var t = over.Seconds <= 0 ? 1 : Math.Clamp(over.Gone / over.Seconds, 0, 1);
            var at = t * (over.Points.Length - 1);
            var i = Math.Min((int)at, over.Points.Length - 2);
            var feet = Vector3.Lerp(over.Points[i], over.Points[i + 1], at - i);
            PutFeetAt(feet);
            Velocity = seconds > 0 && link.Kind != NavLinkKind.Teleport ? (feet - before) / seconds : Vector3.Zero;
            // On a ladder it faces the wall, up or down.
            Face(link is { Kind: NavLinkKind.Ladder, Source: Ladder ladder } ? -ladder.Out : end - over.Points[0], seconds);
            if (t < 1) return;
        }
        LeaveCrossing();
        if (State != NavAgentState.Moving) return;
        RemainingDistance = Remaining(end);
        if (_next >= _corners.Length || RemainingDistance <= Math.Max(StoppingDistance, _stopWithin)) State = NavAgentState.Arrived;
    }

    /// <summary>Whether the way is free: the door open (it opens it), nobody coming the other way on the ladder.</summary>
    bool MayStart(Over over, float seconds)
    {
        var link = over.Link;
        if (link.Kind == NavLinkKind.Door && link.Source is Door door)
        {
            if (door.IsOpen) return door.Amount >= OpenEnough;
            if (!link.Lets(this)) return false;
            if (door.Entity!.Get<Usable>() is { Enabled: true } usable) usable.Use(Entity);
            else door.Open(Entity);
            return false;
        }
        if (link.Kind is NavLinkKind.Door or NavLinkKind.Walk or NavLinkKind.Teleport) return true;
        link.Users.RemoveAll(a => a._over?.Link != link || a is not { Enabled: true, Entity.Scene: not null });
        return !link.Users.Any(a => a != this && a._over is { Going: true } other && (other.Forward != over.Forward || Time.Elapsed - link.LastTaken < 1));
    }
}
