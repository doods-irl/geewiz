using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>A prefab a <see cref="Spawner"/> may make, and how often compared with the others.</summary>
[Serializable]
public sealed class SpawnChoice
{
    [PrefabFile] public string Prefab = "";
    [Range(0, 10), Tooltip("How often, compared with the others: 2 comes twice as often as 1")] public float Chance = 1;
    public override string ToString() => Path.GetFileNameWithoutExtension(Prefab);
}

/// <summary>One wave of a <see cref="Spawner"/>. It is over when all of it was made and none of it is left.</summary>
[Serializable]
public sealed class SpawnWave
{
    [Min(1), Tooltip("How many come")] public int Count = 5;
    [Min(0), Tooltip("Seconds between one and the next")] public float Every = 1;
    [Min(0), Tooltip("Seconds of rest before it starts")] public float Rest = 5;
    [Tooltip("What comes in this wave. Empty: what the spawner makes")] public List<SpawnChoice> Makes = [];
    public override string ToString() => $"{Count} of them";
}

public enum SpawnStart { AtStart, PlayerNear, FromScript }

/// <summary>
/// Makes copies of prefabs while the game runs: a steady trickle, a set number, or waves that each wait for the last to be beaten. They appear around it, or at its children if it has any.
/// Scripts on it can have <c>OnSpawned(Entity made)</c>, <c>OnWaveStarted(int wave)</c>, <c>OnWaveCleared(int wave)</c> and <c>OnAllCleared()</c>.
/// </summary>
public sealed class Spawner : Component
{
    public List<SpawnChoice> Makes { get; set; } = [];

    public SpawnStart Starts { get; set; }

    /// <summary>It starts when the player is this near, in metres.</summary>
    [ShowIf(nameof(Starts), SpawnStart.PlayerNear), Min(0)] public float Near { get; set; } = 15;

    /// <summary>The most that are alive at once.</summary>
    [Min(1)] public int AtOnce { get; set; } = 5;

    /// <summary>Seconds between one and the next. (Waves have their own.)</summary>
    [Min(0)] public float Every { get; set; } = 2;

    /// <summary>How many altogether (0: no end). Waves count their own.</summary>
    [Min(0)] public int Total { get; set; }

    /// <summary>None: one steady stream.</summary>
    public List<SpawnWave> Waves { get; set; } = [];

    /// <summary>Starts again from the first wave after the last.</summary>
    public bool Again { get; set; }

    /// <summary>Each time round, this many times as many as the time before.</summary>
    [ShowIf(nameof(Again)), Range(1, 3)] public float MoreEachTime { get; set; } = 1.25f;

    /// <summary>They appear within this far of it, or of the child that was picked, in metres.</summary>
    [Min(0)] public float Radius { get; set; } = 3;

    /// <summary>Put on the ground, and only where characters can walk if there is a navigation mesh.</summary>
    public bool OnGround { get; set; } = true;

    /// <summary>Only where the camera doesn't look, if there is such a place.</summary>
    public bool Unseen { get; set; }

    /// <summary>Never nearer to the player than this, in metres.</summary>
    [Min(0)] public float KeepAway { get; set; }

    readonly List<Entity> _alive = [];
    bool _running, _begun, _over;
    int _made, _toCome, _wave, _round;
    float _wait;
    bool _resting;

    [JsonIgnore, Hide] public IReadOnlyList<Entity> Alive => _alive;
    [JsonIgnore, Hide] public bool IsRunning => _running;
    /// <summary>All that were to come have come and are gone.</summary>
    [JsonIgnore, Hide] public bool IsOver => _over;
    /// <summary>How many it made since it began.</summary>
    [JsonIgnore, Hide] public int Made => _made;
    /// <summary>The wave that is on, from 1 and counting on through every round; 0 before the first.</summary>
    [JsonIgnore, Hide] public int Wave => Waves.Count == 0 || !_begun ? 0 : _round * Waves.Count + _wave + 1;
    /// <summary>Between waves: how long until the next, in seconds.</summary>
    [JsonIgnore, Hide] public float Rest => _running && _resting ? MathF.Max(_wait, 0) : 0;
    /// <summary>In this wave (or altogether): those alive and those still to come.</summary>
    [JsonIgnore, Hide] public int Left => _alive.Count + (_toCome == int.MaxValue ? 0 : _toCome);

    public event Action<Entity>? Spawned;
    public event Action<int>? WaveStarted, WaveCleared;
    public event Action? AllCleared;

    /// <summary>Starts from the beginning. Those it made before stay.</summary>
    public void Begin()
    {
        (_running, _begun, _over) = (true, true, false);
        (_made, _wave, _round) = (0, 0, 0);
        if (Waves.Count > 0) Rests();
        else (_toCome, _wait, _resting) = (Total > 0 ? Total : int.MaxValue, 0, false);
    }

    /// <summary>Makes no more until <see cref="GoOn"/>.</summary>
    public void Stop() => _running = false;
    public void GoOn() { if (_begun && !_over) _running = true; }

    /// <summary>Removes all it made that are still there.</summary>
    public void Clear()
    {
        foreach (var made in _alive.ToList()) if (made.Scene is not null) ScriptRunner.QueueDestroy(made);
        _alive.Clear();
    }

    void Rests() => (_toCome, _wait, _resting) = ((int)MathF.Max(1, MathF.Round(Waves[_wave].Count * MathF.Pow(MathF.Max(MoreEachTime, 1), _round))), Waves[_wave].Rest, true);

    internal static void UpdateAll(Scene scene, float seconds)
    {
        if (Network.IsActive && !Network.IsServer) return;
        foreach (var spawner in scene.Active<Spawner>().Where(s => s.Enabled).ToList()) spawner.Tick(scene, seconds);
    }

    void Tick(Scene scene, float seconds)
    {
        _alive.RemoveAll(e => e.Scene is null || !e.IsActiveInHierarchy() || e.Get<Health>() is { IsGone: true });
        if (!_begun && Starts != SpawnStart.FromScript && (Starts == SpawnStart.AtStart || Usable.PlayerOf(scene) is { } near && Vector3.Distance(near.Transform.WorldPosition(), Entity!.Transform.WorldPosition()) <= Near)) Begin();
        if (!_running) return;
        _wait -= seconds;
        if (_resting)
        {
            if (_wait > 0) return;
            (_resting, _wait) = (false, 0);
            WaveStarted?.Invoke(Wave);
            ScriptRunner.Send(Entity!, "OnWaveStarted", Wave);
        }
        var every = Waves.Count > 0 ? Waves[_wave].Every : Every;
        for (var n = 0; n < 20 && _running && _toCome > 0 && _wait <= 0 && _alive.Count < Math.Max(AtOnce, 1); n++)
        {
            if (SpawnOne() is null) { _wait = MathF.Max(every, .5f); break; }       // (nowhere to put it now, or nothing to make)
            if (_toCome != int.MaxValue) _toCome--;
            _wait = MathF.Max(_wait + every, every > 0 ? .001f : 0);
        }
        if (_toCome > 0 || _alive.Count > 0 || !_running) return;
        if (Waves.Count > 0)
        {
            WaveCleared?.Invoke(Wave);
            ScriptRunner.Send(Entity!, "OnWaveCleared", Wave);
            if (!_running || _resting) return;               // (a script stopped it, or began again)
            if (_wave + 1 < Waves.Count) { _wave++; Rests(); return; }
            if (Again) { (_wave, _round) = (0, _round + 1); Rests(); return; }
        }
        (_running, _over) = (false, true);
        AllCleared?.Invoke();
        ScriptRunner.Send(Entity!, "OnAllCleared", null);
    }

    /// <summary>Makes one now. Null when there is no room for it or nothing to make.</summary>
    public Entity? SpawnOne()
    {
        if (Entity?.Scene is not { } scene || Pick() is not { } prefab || Place(scene) is not { } place) return null;
        if (Prefabs.Instantiate(prefab) is not { } made)
        {
            if (!_told) Log.Warning($"The spawner \"{Entity.Name}\" can't make {prefab}: it couldn't be read.");
            _told = true;
            return null;
        }
        made.Transform.Position = place.At + new Vector3(0, OnGround ? Lift(made) : 0, 0);
        made.Transform.Rotation = made.Transform.Rotation with { Y = place.Turn };
        scene.Attach(made, null);
        ComponentConverter.ResolveEntityReferences(scene);
        ComponentReferences.Fill(made);
        _alive.Add(made);
        _made++;
        Spawned?.Invoke(made);
        ScriptRunner.Send(Entity, "OnSpawned", made);
        return made;
    }

    bool _told;

    // How far above the ground its origin is: characters and solid things stand on it.
    static float Lift(Entity made)
    {
        var scale = Vector3.Abs(made.Transform.Scale);
        if (made.Get<CharacterController>() is { } body) return body.Height / 2 - body.Center.Y;
        if (made.Get<Collider>() is not { UsesMesh: false } solid) return 0;
        var half = solid.Shape switch { ColliderShape.Box => solid.Size.Y / 2, ColliderShape.Sphere => solid.Radius, _ => MathF.Max(solid.Height / 2, solid.Radius) };
        return MathF.Max((half - solid.Center.Y) * scale.Y, 0);
    }

    string? Pick()
    {
        var from = Waves.Count > 0 && _begun && Waves[Math.Min(_wave, Waves.Count - 1)].Makes.Count > 0 ? Waves[Math.Min(_wave, Waves.Count - 1)].Makes : Makes;
        var may = from.Where(m => m is { Chance: > 0, Prefab.Length: > 0 }).ToList();
        if (may.Count == 0) return null;
        var at = Random.Shared.NextSingle() * may.Sum(m => m.Chance);
        foreach (var one in may) if ((at -= one.Chance) <= 0) return one.Prefab;
        return may[^1].Prefab;
    }

    (Vector3 At, float Turn)? Place(Scene scene)
    {
        var player = Usable.PlayerOf(scene)?.Transform.WorldPosition();
        var camera = Unseen ? Camera.MainIn(scene) : null;
        var points = Entity!.Children.Where(c => c.IsActiveInHierarchy()).ToList();
        (Vector3, float)? seen = null;
        for (var tries = 0; tries < 24; tries++)
        {
            var from = points.Count > 0 ? points[Random.Shared.Next(points.Count)] : Entity;
            var (sin, cos) = MathF.SinCos(Random.Shared.NextSingle() * MathF.Tau);
            var at = from.Transform.WorldPosition() + new Vector3(sin, 0, cos) * (MathF.Sqrt(Random.Shared.NextSingle()) * MathF.Max(Radius, 0));
            if (OnGround)
            {
                if (Physics.Raycast(at + new Vector3(0, 1.5f, 0), -Vector3.UnitY, out var ground, 12)) at = ground.Point;
                if (NavMesh.IsReady) { if (!NavMesh.SamplePosition(at, 1.5f, out var walk)) continue; at = walk; }
            }
            if (player is { } p && Vector3.Distance(p, at) < KeepAway) continue;
            if (_alive.Any(e => Vector3.Distance(e.Transform.WorldPosition(), at) < 1)) continue;
            var turn = points.Count > 0 ? Quaternions.ToEuler(from.Transform.WorldRotation()).Y : Random.Shared.NextSingle() * 360;
            if (camera is not null && Sees(camera, at + new Vector3(0, 1, 0))) { seen = (at, turn); continue; }
            return (at, turn);
        }
        return seen;
    }

    static bool Sees(Camera camera, Vector3 at)
    {
        var eye = camera.Entity!.Transform.WorldPosition();
        var way = at - eye;
        var far = way.Length();
        if (far < 1) return true;
        if (Vector3.Dot(way / far, camera.Entity.Transform.Forward()) < MathF.Cos(float.DegreesToRadians(MathF.Min(camera.VerticalFieldOfView * 1.05f, 89)))) return false;
        return !Physics.Raycast(eye, way / far, out _, far - .5f);
    }
}
