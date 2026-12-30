using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What a scene is for.</summary>
public enum SceneKind
{
    /// <summary>Gameplay: a level, a world.</summary>
    World,
    /// <summary>A menu: the mouse is free and shown when it starts.</summary>
    Menu,
    /// <summary>A loading screen: shown while another scene loads in the background, then makes way for it.</summary>
    Loading,
}

/// <summary>When a loading screen lets the game carry on, once the next scene is ready.</summary>
public enum ContinueMode { Automatically, OnKeyPress }

/// <summary>A loading scene's settings (see <see cref="Scene.Loading"/>).</summary>
public sealed class LoadingSettings
{
    /// <summary>The scene to load when this one is started directly. When the game asks for a scene "via" this one, that scene is loaded instead.</summary>
    public string? Target { get; set; }

    /// <summary>Named exits through this loading screen. A menu button supplies an ID; the loading screen resolves it to the scene to load.</summary>
    public Dictionary<string, string> Routes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Show the loading screen at least this long (seconds), so it doesn't just flash.</summary>
    public float MinimumSeconds { get; set; } = 1f;

    public ContinueMode Continue { get; set; } = ContinueMode.Automatically;

    /// <summary>Fade to black and back when changing scene (seconds each way; 0: cut).</summary>
    public float FadeSeconds { get; set; } = 0.3f;

    /// <summary>Draw a simple progress bar along the bottom (for loading scenes without their own).</summary>
    public bool ShowProgressBar { get; set; } = true;
}

/// <summary>When a <see cref="SceneLink"/> goes to its scene.</summary>
public enum SceneLinkTrigger
{
    /// <summary>When the scene starts (after <see cref="SceneLink.Delay"/>): splash screens, intros.</summary>
    OnStart,
    /// <summary>When a UIButton on the same object is clicked: menus.</summary>
    OnClick,
    /// <summary>When something enters a trigger collider on the same object: a door, a level exit.</summary>
    OnTriggerEnter,
    /// <summary>When a script calls <see cref="SceneLink.Go"/>.</summary>
    Manual,
}

/// <summary>
/// Goes to another scene, optionally through a loading scene. The scenes a playing scene links to are read in the
/// background ahead of time, so changing scene is quick.
/// </summary>
public sealed class SceneLink : Component
{
    /// <summary>The scene to go to: its name ("Level 2") or path ("Assets/Scenes/Level 2.scene").</summary>
    public string Target { get; set; } = "";

    /// <summary>A loading scene to show while <see cref="Target"/> loads (empty: straight there).</summary>
    public string? Via { get; set; }

    /// <summary>When set with <see cref="Via"/>, use this named route from the loading scene instead of <see cref="Target"/>.</summary>
    public string? TransitionId { get; set; }

    public SceneLinkTrigger When { get; set; } = SceneLinkTrigger.OnClick;

    /// <summary>On Start: seconds to wait first.</summary>
    public float Delay { get; set; }

    [JsonIgnore, Hide] internal bool Used;

    /// <summary>Goes to the target scene now (from a script).</summary>
    public void Go()
    {
        if (!string.IsNullOrWhiteSpace(TransitionId) && !string.IsNullOrWhiteSpace(Via)) { Game.LoadRoute(TransitionId, Via); return; }
        if (string.IsNullOrWhiteSpace(Target)) { Log.Warning($"The scene link on \"{Entity?.Name}\" has no target scene."); return; }
        Game.LoadScene(Target, string.IsNullOrWhiteSpace(Via) ? null : Via);
    }
}

/// <summary>The running game, for scripts: change scene, see loading progress, quit.</summary>
public static class Game
{
    /// <summary>Goes to a scene by name or path, optionally showing a loading scene while it loads.</summary>
    public static void LoadScene(string scene, string? via = null)
    {
        if (GameSession.Current is { } session) session.Request(scene, via);
        else Log.Warning($"Scenes load while the game is playing; can't load {scene}.");
    }

    /// <summary>Shows a loading scene and follows one of its named routes to the destination scene.</summary>
    public static void LoadRoute(string id, string loadingScene)
    {
        if (GameSession.Current is { } session) session.RequestRoute(id, loadingScene);
        else Log.Warning($"Scene routes run while the game is playing; can't follow {id} through {loadingScene}.");
    }

    /// <summary>
    /// Puts another scene's objects into the running one, at <paramref name="at"/>, without leaving it. They are here a few frames later: see <see cref="ScenePart.IsLoaded"/> on what this returns,
    /// and <see cref="ScenePart.Unload"/> to take them away.
    /// </summary>
    public static ScenePart? AddScene(string scene, Vector3 at = default)
    {
        if (GameSession.Current is not { } session) { Log.Warning($"Scenes load while the game is playing; can't add {scene}."); return null; }
        if (session.Resolve(scene) is null) { Log.Error($"There's no scene called \"{scene}\" in the project."); return null; }
        var number = 0;
        while (session.Scene.Find(ScenePart.IdFor(scene, number)) is not null) number++;
        var entity = new Entity { Id = ScenePart.IdFor(scene, number), Name = Path.GetFileNameWithoutExtension(scene) };
        entity.Transform.Position = at;
        var part = new ScenePart { Scene = scene, When = ScenePartTrigger.Manual };
        entity.Add(part);
        session.Scene.Attach(entity, null);
        part.Load();
        return part;
    }

    /// <summary>The scene running now.</summary>
    public static Scene? CurrentScene => GameSession.Current?.Scene;

    /// <summary>True while a loading scene waits for the next one.</summary>
    public static bool IsLoading => GameSession.Current?.IsLoading ?? false;

    /// <summary>How far the next scene has loaded, 0..1.</summary>
    public static float LoadProgress => GameSession.Current?.Progress ?? 0;

    /// <summary>The name of the scene being loaded, or null.</summary>
    public static string? LoadingScene => GameSession.Current?.LoadingName;

    /// <summary>For loading screens that wait for a key: carry on now (if the next scene is ready).</summary>
    public static void Continue() => GameSession.Current?.ContinueNow();

    /// <summary>How dark the screen is from a scene-change fade, 0..1 (the Game view draws it).</summary>
    public static float Fade => GameSession.Current?.Fade ?? 0;

    /// <summary>Ends the game (in the editor: stops Play mode).</summary>
    public static void Quit()
    {
        if (GameSession.Current is { } session) session.QuitRequested = true;
    }
}

/// <summary>
/// A game being played: the running scene and its scripts, changing scene when asked (straight away, or through a
/// loading scene while the next one loads in the background), and reading linked scenes ahead of time.
/// </summary>
public sealed class GameSession : IDisposable
{
    [ThreadStatic] internal static GameSession? Current;

    readonly PhysicsSettings? _physics;
    readonly string? _projectRoot;
    readonly Dictionary<string, Task<Scene>> _preloads = new(StringComparer.Ordinal);
    readonly Dictionary<string, float> _progress = new(StringComparer.Ordinal);

    (string Target, string? Via)? _request;
    string? _target;          // what the loading scene is waiting for (a resolved path)
    float _loadingTime;
    bool _continue;
    float _fade, _fadeDirection; // fading out (+1) before a change, in (−1) after it
    Scene? _next;

    readonly AudioSystem _audio = new(Geewiz.Audio.Backend); // shared by every scene, so music carries on through a scene change

    public Scene Scene { get; private set; }
    public ScriptRunner Runner { get; private set; }

    /// <summary>This game's sound.</summary>
    public AudioSystem Audio => _audio;

    /// <summary>The dialogue variables of this game (see <see cref="Dialogue.Variables"/>): kept through scene changes.</summary>
    public DialogueVariables DialogueVariables { get; } = new();

    /// <summary>Raised when another scene takes over (the editor shows it).</summary>
    public event Action<Scene>? SceneChanged;

    public bool QuitRequested { get; set; }
    public bool IsLoading => _target is not null;
    public float Fade => _fade;
    public string? LoadingName => _target is { } t ? Path.GetFileNameWithoutExtension(t) : null;
    public float Progress => _target is { } t ? _progress.GetValueOrDefault(t) : 0;

    /// <summary>What saving the game would keep.</summary>
    internal SavedState Saved { get; }

    readonly Func<Scene>? _again;       // the scene it started with, afresh (it may be new, or changed since it was saved)
    readonly string _first;
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, string> _paths = new();

    /// <param name="again">Makes a fresh copy of <paramref name="scene"/>, for loading a game that was saved in it. Without this its file is read.</param>
    public GameSession(Scene scene, PhysicsSettings? physics = null, string? projectRoot = null, Func<Scene>? again = null)
    {
        (_physics, _projectRoot, _again, _first) = (physics, projectRoot, again, scene.Name);
        Scene = scene;
        Current = this;
        Controls.Load();
        AudioSystem.Active = _audio;        // (the player's volumes go to it)
        PlayerSettings.Load();
        Input.EnableAllGroups();
        Quests.Forget();
        Items.Forget();
        Crafting.Forget();
        UIInventory.Release();
        UITrade.Reset();
        Subtitles.Reset();
        Usable.Reset();
        Health.Reset();
        DayAndNight.Reset();
        Platform.Begin();
        Saved = new(this);
        StreamedWorld.CutAll(scene);
        Saved.Arrive(scene);
        StreamedWorld.Begin(this);
        Runner = Run(scene);
        Started(scene);
    }

    ScriptRunner Run(Scene scene) => new(scene, _physics, _audio) { ScriptStarted = Saved.Started, AllStarted = Saved.AllStarted };

    /// <summary>What a scene is called in saved games: its file's name.</summary>
    internal string KeyOf(Scene scene) => _paths.TryGetValue(scene, out var path) ? Path.GetFileNameWithoutExtension(path) : scene.Name;

    /// <summary>A scene's file in the project, or null when it didn't come from one.</summary>
    internal string? PathOf(Scene scene) => _projectRoot is { } root && (_paths.TryGetValue(scene, out var path) ? path : Resolve(scene.Name)) is { } file ? Path.GetRelativePath(root, file).Replace('\\', '/') : null;

    bool IsFirst(string scene) => _again is not null && string.Equals(Path.GetFileNameWithoutExtension(scene), _first, StringComparison.OrdinalIgnoreCase);
    internal bool CanGo(string scene) => IsFirst(scene) || Resolve(scene) is not null;

    bool _gameLoading;

    /// <summary>Goes to a scene for a loaded or a new game.</summary>
    internal void GoTo(string scene, string? via) => (_request, _gameLoading) = ((scene, via), true);

    float _questsAt;

    /// <summary>One frame: the scene's scripts and physics, then scene links, then any scene change.</summary>
    public void Tick(float seconds)
    {
        Current = this;
        MainThread.Pump(); // finishes background jobs (Jobs.Run(...).Then(...)) on the game's thread
        if (Platform.OverlayOpen && PlatformSettings.Current.PauseInOverlay && !Network.IsConnected) { Platform.Update(); Runner.Hold(seconds); return; }
        if (PhotoMode.UpdateAll(this, seconds)) { Runner.Hold(seconds); return; }
        UISettingBinding.SyncAll(Scene);
        ControlsMenu.UpdateAll(Scene);
        Controls.Tick(seconds);
        PlayerSettings.Tick(seconds);
        Runner.Tick(seconds);
        Saved.Played(Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds);
        SaveAction.UpdateAll(Scene, Time.Delta, Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds);
        if ((_questsAt -= seconds) <= 0) { _questsAt = .25f; Quests.Update(); }
        QuestAction.UpdateAll(Scene);
        AchievementAction.UpdateAll(Scene);
        DayAndNight.UpdateAll(Scene, Time.Delta);
        Distortion.UpdateAll(Scene, Time.Delta);
        Spawner.UpdateAll(Scene, Time.Delta);
        CraftStation.UpdateAll(Scene, Time.Delta);
        Shop.UpdateAll(Scene, Time.Delta);
        Footsteps.UpdateAll(Scene, Time.Delta);
        Usable.UpdateAll(Scene, Time.Delta);
        Door.UpdateAll(Scene, Time.Delta);
        Hurts.UpdateAll(Scene, Time.Delta);
        Health.UpdateAll(Scene, Time.Delta);
        CheckLinks();
        ScenePart.UpdateAll(this);
        StreamedWorld.UpdateAll(this, seconds);
        Advance(seconds);
    }

    internal void Request(string scene, string? via)
    {
        (_request, _gameLoading) = ((scene, via), false);
        Saved.Diverted();
    }

    internal void RequestRoute(string id, string loadingScene)
    {
        var path = Resolve(loadingScene);
        if (path is null) { Log.Error($"There's no loading scene called \"{loadingScene}\"."); return; }
        var screen = SceneFile.Load(path);
        if (screen.Kind != SceneKind.Loading) { Log.Error($"{loadingScene} is not a loading scene."); return; }
        if (!screen.Loading.Routes.TryGetValue(id, out var target) || string.IsNullOrWhiteSpace(target))
        { Log.Error($"The loading scene {screen.Name} has no route called \"{id}\"."); return; }
        Request(target, loadingScene);
    }

    internal void ContinueNow() => _continue = true;

    // ---------------------------------------------------------------- scene links

    void CheckLinks()
    {
        foreach (var link in Scene.Active<SceneLink>().Where(l => l.Enabled && !l.Used).ToList())
        {
            var go = link.When switch
            {
                SceneLinkTrigger.OnStart => Time.Elapsed >= link.Delay,
                _ => false,
            };
            if (!go) continue;
            link.Used = true;
            link.Go();
        }
    }

    /// <summary>A button was clicked: links and save actions on it fire. (Straight away: the click itself is forgotten once scripts have seen it.)</summary>
    internal static void ButtonClicked(Entity button)
    {
        SaveAction.ButtonClicked(button);
        QuestAction.ButtonClicked(button);
        AchievementAction.ButtonClicked(button);
        ResetControls.ButtonClicked(button);
        foreach (var link in button.Components.OfType<SceneLink>())
            if (link.Enabled && link.When == SceneLinkTrigger.OnClick && !link.Used)
            {
                link.Used = true;
                link.Go();
            }
    }

    /// <summary>Called by physics trigger events: links on the trigger's object fire.</summary>
    internal static void TriggerEntered(Entity trigger, Entity? other)
    {
        SaveAction.Entered(trigger, other);
        QuestAction.Entered(trigger, other);
        AchievementAction.Entered(trigger, other);
        Checkpoint.Entered(trigger, other);
        Hurts.Touched(trigger, other, true);
        ItemPickup.Entered(trigger, other);
        foreach (var link in trigger.Components.OfType<SceneLink>())
            if (link.Enabled && link.When == SceneLinkTrigger.OnTriggerEnter && !link.Used)
            {
                link.Used = true;
                link.Go();
            }
    }

    // ---------------------------------------------------------------- changing scene

    void Advance(float seconds)
    {
        var dt = Time.UnscaledDelta > 0 ? Time.UnscaledDelta : seconds;
        if (_request is { } request)
        {
            _request = null;
            Begin(request.Target, request.Via);
        }

        // Fading: out to black, swap, then back in.
        if (_fadeDirection != 0)
        {
            var speed = 1 / MathF.Max(FadeSeconds, 1e-3f);
            _fade = Math.Clamp(_fade + _fadeDirection * speed * dt, 0, 1);
            if (_fadeDirection > 0 && _fade >= 1)
            {
                if (_next is { } next) SwitchTo(next);
                _next = null;
                _fadeDirection = -1;
            }
            else if (_fadeDirection < 0 && _fade <= 0) _fadeDirection = 0;
            return;
        }

        // A loading scene waits for its target, its minimum time, and (maybe) a key.
        if (_target is { } target)
        {
            _loadingTime += dt;
            if (Input.AnyKeyPressed) _continue = true;
            var task = Preload(target);
            if (task.IsFaulted)
            {
                Log.Error($"Couldn't load {target}: {task.Exception?.GetBaseException().Message}");
                _target = null;
                return;
            }
            var settings = Scene.Kind == SceneKind.Loading ? Scene.Loading : new LoadingSettings { MinimumSeconds = 0 };
            if (!task.IsCompleted || _loadingTime < settings.MinimumSeconds) return;
            if (settings.Continue == ContinueMode.OnKeyPress && !_continue) return;
            _target = null;
            _preloads.Remove(target);
            ChangeTo(task.Result, settings.FadeSeconds);
        }
    }

    float FadeSeconds { get; set; }

    void Begin(string scene, string? via)
    {
        var gameLoading = _gameLoading;
        _gameLoading = false;
        var target = Resolve(scene);
        // In the editor, the scene as it is being edited rather than as it was last saved.
        if (gameLoading && IsFirst(scene) && (via is null || target is null)) { ChangeTo(_again!(), Scene.Kind == SceneKind.Loading ? Scene.Loading.FadeSeconds : 0); return; }
        if (target is null) { Log.Error($"There's no scene called \"{scene}\" in the project."); return; }
        if (via is not null)
        {
            if (Resolve(via) is not { } loading) { Log.Error($"There's no loading scene called \"{via}\"."); return; }
            Preload(target); // start reading it now
            var screen = Take(loading);
            _pendingTarget = target; // before the change: an instant one starts the loading scene straight away
            ChangeTo(screen, screen.Kind == SceneKind.Loading ? screen.Loading.FadeSeconds : 0.3f);
            return;
        }
        ChangeTo(Take(target), Scene.Kind == SceneKind.Loading ? Scene.Loading.FadeSeconds : 0);
    }

    string? _pendingTarget; // the target to wait for once the loading scene is up

    void ChangeTo(Scene next, float fadeSeconds)
    {
        FadeSeconds = fadeSeconds;
        if (fadeSeconds <= 0) { SwitchTo(next); return; }
        _next = next;
        _fadeDirection = 1;
    }

    void SwitchTo(Scene next)
    {
        Saved.Leave(Scene);
        Runner.Dispose();
        Scene = next;
        Current = this;
        StreamedWorld.CutAll(next);
        Saved.Arrive(next);      // before anything runs, so bodies are made where they were left
        StreamedWorld.Begin(this);
        Runner = Run(next);
        SceneChanged?.Invoke(next);
        Started(next);
    }

    /// <summary>A scene just started: menus free the mouse, loading scenes start waiting, and linked scenes start loading.</summary>
    void Started(Scene scene)
    {
        if (scene.Kind == SceneKind.Menu) (Cursor.Visible, Cursor.Locked) = (true, false);
        ControlsMenu.StartAll(scene);
        UIMenu.Start(scene);
        if (scene.Kind == SceneKind.Loading)
        {
            var target = _pendingTarget ?? (scene.Loading.Target is { } t ? Resolve(t) : null);
            _pendingTarget = null;
            if (target is null) Log.Warning($"The loading scene {scene.Name} has nothing to load: set its Target, or load a scene via it.");
            else (_target, _loadingTime, _continue) = (target, 0, false);
        }
        foreach (var linked in LinkedScenes(scene))
            if (Resolve(linked) is { } path) Preload(path);
    }

    /// <summary>The scenes a scene can go to: its links (and their loading scenes), and a loading scene's target.</summary>
    public static IEnumerable<string> LinkedScenes(Scene scene)
    {
        foreach (var link in scene.All().SelectMany(e => e.Components.OfType<SceneLink>()))
        {
            if (!string.IsNullOrWhiteSpace(link.Target)) yield return link.Target;
            if (!string.IsNullOrWhiteSpace(link.Via)) yield return link.Via!;
        }
        foreach (var button in scene.All().SelectMany(e => e.Components.OfType<UIButton>()))
        {
            if (!string.IsNullOrWhiteSpace(button.SceneTarget)) yield return button.SceneTarget;
            if (!string.IsNullOrWhiteSpace(button.LoadingScene)) yield return button.LoadingScene;
        }
        foreach (var action in scene.All().SelectMany(e => e.Components.OfType<SaveAction>()))
            if (action.Does == SaveActionKind.NewGame && !string.IsNullOrWhiteSpace(action.Scene)) yield return action.Scene;
        foreach (var script in scene.All().SelectMany(e => e.Components.OfType<VisualScript>()))
            foreach (var block in VisualGraphs.Find(script.graph)?.Graph.Blocks.Where(b => b.Type == nameof(Blocks.GoToScene)) ?? [])
                foreach (var input in (string[])["scene", "loadingScene"])
                    if (block.Set.GetValueOrDefault(input) is { } to && !string.IsNullOrWhiteSpace(to)) yield return to;
        if (scene.Kind == SceneKind.Loading && !string.IsNullOrWhiteSpace(scene.Loading.Target)) yield return scene.Loading.Target!;
        if (scene.Kind == SceneKind.Loading)
            foreach (var target in scene.Loading.Routes.Values.Where(t => !string.IsNullOrWhiteSpace(t))) yield return target;
    }

    // ---------------------------------------------------------------- reading scenes

    /// <summary>A scene file by name ("Level 2") or path, in the project; null if there's no such scene.</summary>
    public string? Resolve(string scene)
    {
        if (File.Exists(scene)) return Path.GetFullPath(scene);
        if (_projectRoot is not { } root) return null;
        var relative = Path.Combine(root, scene);
        if (File.Exists(relative)) return Path.GetFullPath(relative);
        if (File.Exists(relative + SceneFile.Extension)) return Path.GetFullPath(relative + SceneFile.Extension);
        var assets = Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) return null;
        var name = Path.GetFileNameWithoutExtension(scene);
        return Directory.EnumerateFiles(assets, "*" + SceneFile.Extension, SearchOption.AllDirectories)
            .FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Starts reading a scene in the background (once), with its models, so it's ready when wanted.</summary>
    Task<Scene> Preload(string path)
    {
        if (_preloads.TryGetValue(path, out var task)) return task;
        _progress[path] = 0;
        return _preloads[path] = Task.Run(() =>
        {
            var json = File.ReadAllText(path);
            _progress[path] = 0.2f;
            var scene = SceneFile.Deserialize(json);
            _paths.Add(scene, path);
            _progress[path] = 0.5f;
            var models = scene.All().Select(e => e.Get<MeshRenderer>()?.Model).OfType<string>().Distinct().ToList();
            for (var i = 0; i < models.Count; i++)
            {
                Models.Load(models[i]); // cached for when the scene draws
                _progress[path] = 0.5f + 0.5f * (i + 1) / models.Count;
            }
            _progress[path] = 1;
            return scene;
        });
    }

    /// <summary>A scene to switch to now: the preloaded copy if it's ready (then read again for next time), else read now.</summary>
    Scene Take(string path)
    {
        var task = Preload(path);
        _preloads.Remove(path); // each preloaded scene is used once
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Whether a scene has been read ahead of time and is ready (for tests and tools).</summary>
    public bool IsPreloaded(string scene) => Resolve(scene) is { } path && _preloads.TryGetValue(path, out var task) && task.IsCompletedSuccessfully;

    public void Dispose()
    {
        PlayerSettings.Finish();
        Runner.Dispose();
        _audio.Dispose();
        Controls.Finish();
        Input.EnableAllGroups();
        if (Current == this) Current = null;
        Quests.Reset();
        Inventory.Reset();
        UIInventory.Release();
        UITrade.Reset();
        Subtitles.Reset();
        Usable.Reset();
        Health.Reset();
        DayAndNight.Reset();
        Prefabs.EmptyStocks();
    }
}
