using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>One object's kept things. What wasn't ticked is null and stays as it is in the scene.</summary>
public sealed class SavedObject
{
    public string Name { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3? Position { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3? Rotation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3? Scale { get; set; }

    /// <summary>With a place: what it was under (null: nothing).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? Parent { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? On { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3? Velocity { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Vector3? Spin { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float? Falling { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Tags { get; set; }

    /// <summary>"Component.Field" → its value.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, JsonElement>? Values { get; set; }
}

/// <summary>An object made while playing, and how to make it again: from its prefab, or as a whole.</summary>
public sealed class SavedMade
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? Parent { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Prefab { get; set; }

    /// <summary>With a prefab: the prefab's object id → this copy's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? Ids { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonObject? Whole { get; set; }
}

/// <summary>What the game being played would save: gathers it from the running scene, and puts it back into one.</summary>
internal sealed class SavedState(GameSession session)
{
    public SavedData Data { get; private set; } = new();

    // The running scene as it came from its file: what is missing later was destroyed, and what is new was made.
    readonly Dictionary<Guid, (bool Destroyed, bool Across)> _original = [];
    readonly HashSet<Guid> _fromFile = [];

    string? _loading;                   // the scene a loaded (or new) game is on its way to: nothing on the way there is remembered
    string? _lastWorld;                 // the gameplay scene before this one
    SavedScene? _applied;               // what was just put into this scene, until its scripts have started
    bool _whole;                        // it came from a save, not from having been here before
    readonly Dictionary<Script, Dictionary<string, JsonElement>> _afterStart = [];

    // ---------------------------------------------------------------- saving

    public bool Save(string slot)
    {
        var scene = session.Scene;
        if (SavedGame.PathOf(slot) is not { } path) { Log.Error($"A saved game needs a name with letters or digits in it, not \"{slot}\"."); return false; }
        if (scene.Kind != SceneKind.World) { Log.Warning($"{scene.Name} is a {(scene.Kind == SceneKind.Menu ? "menu" : "loading screen")}: there is no game in it to save."); return false; }
        foreach (var entity in scene.All().ToList()) ScriptRunner.Send(entity, "OnSaving");
        session.Runner.PutBackFeedback();        // (a shake or a squash isn't where things are)
        var key = session.KeyOf(scene);
        try
        {
            Data.Scenes[key] = Capture(scene, leaving: false);
            CaptureParts(scene, leaving: false);
            (Data.Scene, Data.ScenePath, Data.SavedUtc, Data.Version) = (key, session.PathOf(scene), DateTime.UtcNow, SavedData.Current);
            Data.Dialogue = session.DialogueVariables.ToJson();
            SavedGame.Write(path, Data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Log.Error($"Couldn't save the game as \"{slot}\": {e.Message}");
            return false;
        }
        Log.Info($"Saved the game as \"{slot}\": {Data.Scenes[key].Objects.Count} objects.");
        return true;
    }

    SavedScene Capture(Scene scene, bool leaving) => Capture(scene.Roots, _original, _fromFile, leaving);

    /// <summary>The scenes loaded into this one (see <see cref="ScenePart"/>), each kept under its own name.</summary>
    void CaptureParts(Scene scene, bool leaving)
    {
        foreach (var part in scene.All().Select(e => e.Get<ScenePart>()).OfType<ScenePart>().Where(p => p is { IsLoaded: true, Saved: not null }).ToList()) CapturePart(part, leaving);
        foreach (var cell in scene.All().Select(e => e.Get<StreamedWorld>()).OfType<StreamedWorld>().SelectMany(w => w.CellList))
        {
            cell.FinishArriving(session);
            if (cell.Saved is { } known) Keep(known.Key, Capture(cell.Here, known.Original, known.FromFile, leaving));
            else if (leaving && cell.Across is { } across) Keep(CellKey(cell), across);
        }
    }

    void CapturePart(ScenePart part, bool leaving)
    {
        var known = part.Saved!;
        Keep(known.Key, Capture(part.Here, known.Original, known.FromFile, leaving));
    }

    void Keep(string key, SavedScene saved)
    {
        if (saved.Objects.Count + saved.Made.Count + saved.Gone.Count > 0) Data.Scenes[key] = saved;
        else Data.Scenes.Remove(key);
    }

    string CellKey(StreamedCell cell) => $"{session.KeyOf(session.Scene)}/{cell.Name}";

    /// <summary>A cell of a streamed world is about to go. The game is still in its scene, so everything ticked is kept; what goes on to other scenes is noted for when it leaves.</summary>
    public void LeaveCell(StreamedCell cell)
    {
        if (_loading is not null || cell.Saved is not { } known) return;
        Keep(known.Key, Capture(cell.Here, known.Original, known.FromFile, leaving: false));
        cell.Across = Capture(cell.Here, known.Original, known.FromFile, leaving: true);
    }

    /// <summary>A part is about to go: what is ticked to be remembered is there again when it comes back.</summary>
    public void LeavePart(ScenePart part)
    {
        if (_loading is null) CapturePart(part, leaving: true);
    }

    /// <summary>A part fresh from its file, still a scene by itself: puts back what was remembered of it.</summary>
    /// <param name="original">What it was in its file, when it isn't quite that any more.</param>
    public SavedPart ArrivePart(string name, Scene scene, List<Entity>? original = null)
    {
        var key = $"{session.KeyOf(session.Scene)}/{name}";       // (the same room in another level is another room)
        var part = new SavedPart(key, [], []);
        Note(original ?? scene.Roots, null, part.Original, part.FromFile);
        if (Data.Scenes.TryGetValue(key, out var saved)) Apply(scene, saved);
        return part;
    }

    SavedScene Capture(IEnumerable<Entity> roots, Dictionary<Guid, (bool Destroyed, bool Across)> original, HashSet<Guid> fromFile, bool leaving)
    {
        var saved = new SavedScene();
        var here = new HashSet<Guid>();
        foreach (var root in roots.ToList()) Visit(root, null, null, false);
        foreach (var (id, was) in original)
            if (was.Destroyed && (!leaving || was.Across) && !here.Contains(id)) saved.Gone.Add(id);
        return saved;

        // by: the Save This above that also speaks for what is under it. madeBy: the prefab copy, made while playing, that this is part of.
        void Visit(Entity entity, SaveThis? by, Entity? madeBy, bool inWhole)
        {
            if (ScriptRunner.IsGoing(entity)) return;       // destroyed this frame
            here.Add(entity.Id);
            var brought = entity.Get<ScenePart>()?.Roots;   // another scene's, kept under its own name
            var own = entity.Get<SaveThis>() is { Enabled: true } mine ? mine : null;
            var ticks = own ?? by;
            var keep = !leaving || ticks?.AcrossScenes == true;

            if (!fromFile.Contains(entity.Id) && !inWhole)
            {
                var part = madeBy is not null && entity.PrefabId is not null && Prefabs.InstanceRootOf(entity) == madeBy;
                if (!part && own is not null && keep)
                {
                    var made = new SavedMade { Id = entity.Id, Name = entity.Name, Parent = entity.Parent?.Id };
                    if (Prefabs.IsOwnCopy(entity) && entity.Get<PrefabInstance>() is { } link && Prefabs.Load(link.Prefab) is not null)
                    {
                        made.Prefab = link.Prefab;
                        made.Ids = entity.SelfAndDescendants().Where(e => e.PrefabId is not null && Prefabs.InstanceRootOf(e) == entity && !ScriptRunner.IsGoing(e))
                            .DistinctBy(e => e.PrefabId).ToDictionary(e => e.PrefabId!.Value.ToString(), e => e.Id.ToString());
                        madeBy = entity;
                    }
                    else (made.Whole, inWhole) = (Prefabs.ToNode(entity), true);
                    saved.Made.Add(made);
                }
                else if (!part) return;             // something made that nobody asked to keep
            }

            if (keep)
            {
                var values = new Dictionary<string, JsonElement>();
                foreach (var component in entity.Components)
                    foreach (var field in SavedField.Of(component.GetType()))
                        if (field.Always && field.Read(component) is { } value) values[$"{SaveThis.NameOf(component)}.{field.Name}"] = value;
                foreach (var name in own?.Values ?? [])
                    if (!values.ContainsKey(name) && SaveThis.Find(entity, name) is var (component, field) && field.Read(component) is { } value) values[name] = value;
                if (ticks is not null || values.Count > 0)
                {
                    var state = saved.Objects[entity.Id] = new SavedObject { Name = entity.Name, Values = values.Count > 0 ? values : null };
                    if (ticks?.Place == true) (state.Position, state.Rotation, state.Scale, state.Parent) = (entity.Transform.Position, entity.Transform.Rotation, entity.Transform.Scale, entity.Parent?.Id);
                    if (ticks?.OnOff == true) state.On = entity.Active;
                    if (ticks?.Tags == true) state.Tags = [.. entity.Tags.Select(t => t.Value)];
                    if (ticks?.Movement == true)
                    {
                        if (entity.Get<Rigidbody>() is { } body) (state.Velocity, state.Spin) = (body.Velocity, body.AngularVelocity);
                        if (entity.Get<CharacterController>() is { } walker) state.Falling = walker.VerticalSpeed;
                    }
                }
            }
            var under = own is not null ? own.Children ? own : null : by;
            foreach (var child in entity.Children.ToList())
                if (brought?.Contains(child) != true && child.Cell?.Holds(child) != true) Visit(child, under, madeBy, inWhole);
        }
    }

    // ---------------------------------------------------------------- loading

    public bool Load(string? slot, string? via)
    {
        slot ??= SavedGame.Newest;
        if (slot is null || !SavedGame.Exists(slot)) { Log.Warning(slot is null ? "There is no saved game to load." : $"There is no saved game \"{slot}\"."); return false; }
        if (SavedGame.Read(slot) is not { } data) { Log.Error($"The saved game \"{slot}\" can't be loaded."); return false; }
        var target = data.ScenePath is { } path && session.CanGo(path) ? path : data.Scene;
        if (!session.CanGo(target)) { Log.Error($"The saved game \"{slot}\" is in the scene \"{data.Scene}\", which isn't in the project."); return false; }
        Data = data;
        Data.Scenes = new(data.Scenes, StringComparer.OrdinalIgnoreCase);
        try { if (data.Dialogue is { } dialogue) session.DialogueVariables.FromJson(dialogue); else session.DialogueVariables.Clear(); }
        catch (JsonException e) { Log.Warning($"The saved game's dialogue variables couldn't be read ({e.Message})."); }
        _loading = data.Scene;
        session.GoTo(target, via);
        return true;
    }

    public bool New(string? scene, string? via)
    {
        if (!string.IsNullOrWhiteSpace(scene) && !session.CanGo(scene)) { Log.Error($"There's no scene called \"{scene}\" to start a new game in."); return false; }
        Data = new();
        session.DialogueVariables.Clear();
        if (string.IsNullOrWhiteSpace(scene)) return true;
        _loading = Path.GetFileNameWithoutExtension(scene);
        session.GoTo(scene, string.IsNullOrWhiteSpace(via) ? null : via);
        return true;
    }

    /// <summary>The script asked for another scene after all: what was loaded stays, but the game isn't on its way there.</summary>
    public void Diverted() => _loading = null;

    /// <summary>A loaded game has only just begun: whoever was saved standing on a save point hasn't walked into it again.</summary>
    public bool JustLoaded => _sinceLoad < 0.25f;
    float _sinceLoad = 1;

    public void Played(float seconds)
    {
        _sinceLoad = MathF.Min(_sinceLoad + seconds, 1);
        if (session.Scene.Kind == SceneKind.World && !session.IsLoading) Data.PlaySeconds += seconds;
    }

    /// <summary>A scene is about to go: remember what is ticked to be remembered.</summary>
    public void Leave(Scene scene)
    {
        if (_loading is not null || scene.Kind != SceneKind.World) return;
        session.Runner.PutBackFeedback();
        var key = session.KeyOf(scene);
        var left = Capture(scene, leaving: true);
        if (left.Objects.Count + left.Made.Count + left.Gone.Count > 0) Data.Scenes[key] = left;
        else Data.Scenes.Remove(key);
        CaptureParts(scene, leaving: true);
        _lastWorld = key;
    }

    /// <summary>A scene fresh from its file, before anything runs in it.</summary>
    public void Arrive(Scene scene)
    {
        _original.Clear();
        _fromFile.Clear();
        _afterStart.Clear();
        _applied = null;
        Note(scene.Roots, null, _original, _fromFile);
        if (scene.Kind != SceneKind.World) return;
        var key = session.KeyOf(scene);
        _whole = string.Equals(_loading, key, StringComparison.OrdinalIgnoreCase);
        _loading = null;
        if (_whole && Data.Scenes.ContainsKey(key)) _sinceLoad = 0;
        if (!_whole && string.Equals(key, _lastWorld, StringComparison.OrdinalIgnoreCase))        // started again, and so are the scenes loaded into it
            foreach (var old in Data.Scenes.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)).ToList()) Data.Scenes.Remove(old);
        if (!Data.Scenes.TryGetValue(key, out var saved)) return;
        _applied = saved;
        var missing = Apply(scene, saved);
        if (_whole && missing.Count > 0) Log.Warning($"{missing.Count} of the {saved.Objects.Count} objects in the saved game aren't in {scene.Name} any more: {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? "..." : "")}.");
    }

    /// <summary>Puts saved values into a scene fresh from its file; returns the names of the objects that aren't in it any more.</summary>
    List<string> Apply(Scene scene, SavedScene saved)
    {
        foreach (var id in saved.Gone) if (scene.Find(id) is { } gone) scene.Detach(gone);
        foreach (var made in saved.Made) Make(scene, made);
        var all = scene.All().ToDictionary(e => e.Id);
        foreach (var (id, state) in saved.Objects)
        {
            if (!all.TryGetValue(id, out var entity)) continue;         // the game has changed since: that object isn't in it now
            if (state.Position is not null && state.Parent != entity.Parent?.Id && (state.Parent is not { } to || all.ContainsKey(to)))
            {
                var parent = state.Parent is { } p ? all[p] : null;
                if (parent is null || !entity.SelfAndDescendants().Contains(parent)) { scene.Detach(entity); scene.Attach(entity, parent); }
            }
            Put(entity, state);
            foreach (var (name, value) in state.Values ?? [])
                if (SaveThis.Find(entity, name) is var (component, field))
                {
                    field.Write(component, value);
                    if (component is not Script script) continue;
                    if (!_afterStart.TryGetValue(script, out var later)) _afterStart[script] = later = [];
                    later[name] = value;
                }
        }
        ComponentConverter.ResolveEntityReferences(scene);
        return saved.Objects.Where(o => !all.ContainsKey(o.Key)).Select(o => o.Value.Name).ToList();
    }

    static void Note(List<Entity> entities, SaveThis? by, Dictionary<Guid, (bool Destroyed, bool Across)> original, HashSet<Guid> fromFile)
    {
        foreach (var entity in entities)
        {
            fromFile.Add(entity.Id);
            var own = entity.Get<SaveThis>() is { Enabled: true } mine ? mine : null;
            if ((own ?? by) is { } ticks) original[entity.Id] = (ticks.Destroyed, ticks.AcrossScenes);
            Note(entity.Children, own is not null ? own.Children ? own : null : by, original, fromFile);
        }
    }

    static void Put(Entity entity, SavedObject state)
    {
        if (state.Position is { } position) entity.Transform.Position = position;
        if (state.Rotation is { } rotation) entity.Transform.Rotation = rotation;
        if (state.Scale is { } scale) entity.Transform.Scale = scale;
        if (state.On is { } on) entity.Active = on;
        if (state.Tags is { } tags) entity.SavedTags = tags;
        if (entity.Get<Rigidbody>() is { } body)
        {
            if (state.Velocity is { } velocity) body.Velocity = velocity;
            if (state.Spin is { } spin) body.AngularVelocity = spin;
        }
        if (state.Falling is { } falling && entity.Get<CharacterController>() is { } walker) walker.VerticalSpeed = falling;
    }

    static void Make(Scene scene, SavedMade made)
    {
        if (scene.Find(made.Id) is not null) return;
        Entity? entity;
        try { entity = made.Prefab is { } prefab ? Prefabs.Instantiate(prefab, made.Ids) : made.Whole is { } whole ? Prefabs.FromNode((JsonObject)whole.DeepClone()) : null; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { Log.Warning($"The saved game's {made.Name} couldn't be made again: {e.Message}"); return; }
        if (entity is null) { Log.Warning($"The saved game has a {made.Name} made from {made.Prefab}, which isn't in the project."); return; }
        if (made.Parent is { } id && scene.Find(id) is null) return;            // what it was on isn't there
        entity.Name = made.Name;
        scene.Attach(entity, made.Parent is { } parent ? scene.Find(parent) : null);
        ComponentReferences.Fill(entity);
    }

    /// <summary>A script's Start has run, and may have set things to what a new game begins with: the saved values win.</summary>
    public void Started(Script script)
    {
        if (!_afterStart.Remove(script, out var values) || script.Entity is not { Scene: { } scene } entity) return;
        foreach (var (name, value) in values)
            if (SaveThis.Find(entity, name) is var (component, field)) field.Write(component, value);
        ComponentConverter.ResolveEntityReferences(scene);
    }

    /// <summary>Every script of a scene that was just put back has started.</summary>
    public void AllStarted()
    {
        if (_applied is not { } saved) return;
        _applied = null;
        var scene = session.Scene;
        foreach (var entity in scene.All().ToList())
        {
            if (saved.Objects.TryGetValue(entity.Id, out var state))
            {
                Put(entity, state);
                foreach (var (name, value) in state.Values ?? [])
                    if (SaveThis.Find(entity, name) is var (component, field) && component is not Script) field.Write(component, value);
            }
            // What a Start makes was made the first time as well, and is there already if it still was when the game was saved.
            else if (!_fromFile.Contains(entity.Id) && entity.Get<SaveThis>() is { Enabled: true } ticks && (_whole || ticks.AcrossScenes)) ScriptRunner.QueueDestroy(entity);
        }
        ComponentConverter.ResolveEntityReferences(scene);
        if (_whole) foreach (var entity in scene.All().ToList()) ScriptRunner.Send(entity, "OnLoaded");
    }
}
