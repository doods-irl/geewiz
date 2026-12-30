using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>When a <see cref="ScenePart"/>'s scene is there.</summary>
public enum ScenePartTrigger
{
    /// <summary>From the start: a shared HUD, a level split into files.</summary>
    AtStart,
    /// <summary>While the camera is near: rooms and districts that come and go as the player moves.</summary>
    WhenNear,
    /// <summary>When a script calls <see cref="ScenePart.Load"/>.</summary>
    Manual,
}

/// <summary>
/// Another scene's objects, put here while the game plays. The file is read in the background, so the game doesn't stop for it, and its objects arrive together under this one (moving or turning
/// this object places them). Its cameras, listeners, sun and whole-scene Volumes stay off, so a scene made to be played by itself doesn't fight the one it is in.
/// </summary>
public sealed class ScenePart : Component
{
    /// <summary>The scene's name ("Kitchen") or path.</summary>
    public string Scene { get; set; } = "";

    public ScenePartTrigger When { get; set; } = ScenePartTrigger.AtStart;

    /// <summary>When Near: how close the camera comes, in metres, before it is loaded. It goes again a quarter further out.</summary>
    [Range(1, 2000)] public float Distance { get; set; } = 60;

    /// <summary>When Near: it stays once it has been loaded.</summary>
    public bool StayLoaded { get; set; }

    /// <summary>Leave its cameras, listeners, sun and whole-scene Volumes on.</summary>
    public bool KeepCamerasAndSun { get; set; }

    [JsonIgnore, Hide] internal Task<Scene>? Reading;
    [JsonIgnore, Hide] internal List<Entity> Roots = [];
    [JsonIgnore, Hide] internal SavedPart? Saved;
    bool _wanted, _failed;

    /// <summary>Its objects are in the game.</summary>
    [JsonIgnore, Hide] public bool IsLoaded { get; private set; }

    /// <summary>Its file is being read.</summary>
    [JsonIgnore, Hide] public bool IsLoading => Reading is not null;

    /// <summary>Its top-level objects, once it is loaded.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Entity> Objects => Roots;

    /// <summary>Asks for the scene; its objects are here in a few frames (<see cref="IsLoaded"/>).</summary>
    public void Load() => (_wanted, _failed) = (true, false);

    /// <summary>Takes its objects away again.</summary>
    public void Unload() => _wanted = false;

    /// <summary>What it brought that is still under it. What was carried off (a key in the player's hand) belongs to the game from then on, and stays when this goes.</summary>
    internal IEnumerable<Entity> Here => Roots.Where(r => r.Scene is not null && r.Parent == Entity);

    /// <summary>
    /// The first object with a name, as something in <paramref name="from"/>'s place would mean it: in the scene it came from first (two copies of a room each have their own "Door"), then in
    /// whatever that was loaded into.
    /// </summary>
    internal static Entity? Named(Scene scene, string name, Entity? from)
    {
        for (var above = from?.Parent; above is not null; above = above.Parent)
            if (above.Get<ScenePart>() is { IsLoaded: true })
                foreach (var entity in above.SelfAndDescendants())
                    if (entity.Name == name) return entity;
        return scene.All().FirstOrDefault(e => e.Name == name);
    }

    internal static void UpdateAll(GameSession session)
    {
        List<ScenePart>? parts = null;
        foreach (var part in session.Scene.Active<ScenePart>()) (parts ??= []).Add(part);
        if (parts is null) return;
        Vector3? eye = null;
        foreach (var camera in session.Scene.Active<Camera>())
            if (camera.Enabled) { eye = camera.Entity!.Transform.WorldPosition(); break; }
        foreach (var part in parts)
            if (part.Entity?.Scene == session.Scene) part.Update(session, eye);     // (one inside another may have just gone with it)
    }

    void Update(GameSession session, Vector3? eye)
    {
        if (!Enabled) return;
        if (When == ScenePartTrigger.AtStart && !IsLoaded && Reading is null && !_failed && !_started) (_wanted, _started) = (true, true);
        else if (When == ScenePartTrigger.WhenNear && eye is { } at)
        {
            var away = Vector3.Distance(at, Entity!.Transform.WorldPosition());
            if (away <= Distance) _wanted = true;
            else if (away > Distance * 1.25f && !StayLoaded) (_wanted, _failed) = (false, false);
        }

        if (!_wanted)
        {
            Reading = null;             // (what was being read is dropped when it's done)
            if (IsLoaded) TakeAway(session);
            return;
        }
        if (IsLoaded || _failed) return;
        if (Reading is null)
        {
            if (session.Resolve(Scene) is not { } path) { Fail($"there's no scene called \"{Scene}\" in the project"); return; }
            for (var above = Entity!.Parent; above is not null; above = above.Parent)
                if (above.Get<ScenePart>() is { } outer && session.Resolve(outer.Scene) == path) { Fail($"{outer.Scene} would be inside itself, over and over"); return; }
            if (session.PathOf(session.Scene) is { } own && session.Resolve(own) == path) { Fail($"{Scene} would be inside itself, over and over"); return; }
            var place = Entity!.Id;
            Reading = Task.Run(() => Read(path, place));
        }
        if (!Reading.IsCompleted) return;
        var task = Reading;
        Reading = null;
        if (task.IsFaulted) { Fail(task.Exception!.GetBaseException().Message); return; }
        Arrive(session, task.Result);
    }

    bool _started;

    void Fail(string why)
    {
        _failed = true;
        Log.Error($"Couldn't load the scene \"{Scene}\" into {Entity?.Name}: {why}.");
    }

    void Arrive(GameSession session, Scene scene)
    {
        if (!KeepCamerasAndSun)
            foreach (var component in scene.All().SelectMany(e => e.Components))
                if (component is Camera or AudioListener or Volume { IsGlobal: true } or ILightSource { Kind: LightType.Directional } or EnvironmentDirector) component.Enabled = false;
        ControlsMenu.StartAll(scene);
        UIMenu.Start(scene);
        Saved = session.Saved.ArrivePart($"{Path.GetFileNameWithoutExtension(Scene)}@{Entity!.Id:N}", scene);
        Roots = [.. scene.Roots];
        foreach (var root in Roots)
        {
            scene.Detach(root);
            Entity.Scene!.Attach(root, Entity);
        }
        foreach (var root in Roots) ComponentReferences.Fill(root);
        IsLoaded = true;
    }

    internal void TakeAway(GameSession session)
    {
        // What it brought in itself goes first, so that it is remembered too.
        foreach (var inner in Entity!.SelfAndDescendants().Select(e => e.Get<ScenePart>()).OfType<ScenePart>().Where(p => p != this && p.IsLoaded).ToList()) inner.TakeAway(session);
        if (Saved is not null) session.Saved.LeavePart(this);
        foreach (var root in Here) ScriptRunner.QueueDestroy(root);
        (Roots, Saved, IsLoaded) = ([], null, false);
    }

    /// <summary>
    /// Reads a scene to be put at <paramref name="place"/>. Its objects get other ids, always the same ones for the same place: two copies of a room don't get mixed up, and a saved game finds
    /// each one's objects again.
    /// </summary>
    internal static Scene Read(string path, Guid place)
    {
        var json = JsonNode.Parse(File.ReadAllText(path)) ?? throw new InvalidDataException("The scene file is empty.");
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Collect(JsonNode? entities)
        {
            if (entities is not JsonArray list) return;
            foreach (var entity in list)
            {
                if (entity is not JsonObject o) continue;
                if (o["id"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var guid)) ids[id] = At(guid, place).ToString();
                Collect(o["children"]);
            }
        }
        Collect(json["roots"]);
        // Every mention of one of its objects, except the ids things have inside their prefabs (which can be the same).
        void Rename(JsonNode node)
        {
            if (node is JsonObject o)
            {
                foreach (var (name, value) in o.ToList())
                    if (value is JsonValue v && name != "prefabId" && v.TryGetValue<string>(out var text) && ids.TryGetValue(text, out var id)) o[name] = id;
                    else if (value is JsonObject or JsonArray) Rename(value);
            }
            else if (node is JsonArray a)
                for (var i = 0; i < a.Count; i++)
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var text) && ids.TryGetValue(text, out var id)) a[i] = id;
                    else if (a[i] is JsonObject or JsonArray) Rename(a[i]!);
        }
        Rename(json);
        var scene = SceneFile.Deserialize(json.ToJsonString());
        foreach (var model in scene.All().Select(e => e.Get<MeshRenderer>()?.Model).OfType<string>().Distinct()) Models.Load(model);    // ready for when it is drawn
        return scene;
    }

    static Guid At(Guid id, Guid place)
    {
        Span<byte> both = stackalloc byte[32], hash = stackalloc byte[32];
        id.TryWriteBytes(both);
        place.TryWriteBytes(both[16..]);
        SHA256.HashData(both, hash);
        return new Guid(hash[..16]);
    }

    /// <summary>The id of the object a script's <see cref="Game.AddScene"/> makes: the same each time the game adds the same scene as many times.</summary>
    internal static Guid IdFor(string scene, int number) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{Path.GetFileNameWithoutExtension(scene).ToLowerInvariant()}#{number}")).AsSpan(0, 16));
}

/// <summary>What a saved game knows a loaded part by, and what was in it when it came from its file.</summary>
internal sealed record SavedPart(string Key, Dictionary<Guid, (bool Destroyed, bool Across)> Original, HashSet<Guid> FromFile);
