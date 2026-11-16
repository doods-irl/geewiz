using System.Numerics;

namespace Geewiz.Editor.Tests;

public class SceneLoadingTests
{
    sealed class Project : IDisposable
    {
        readonly TempDir _dir = new();
        public string Root => _dir.Path;
        public Project() => Directory.CreateDirectory(Path.Combine(Root, "Assets/Scenes"));
        public string Write(Scene scene)
        {
            var path = Path.Combine(Root, "Assets/Scenes", scene.Name + SceneFile.Extension);
            File.WriteAllText(path, SceneFile.Serialize(scene));
            return path;
        }
        public void Dispose() => _dir.Dispose();
    }

    static Scene Make(string name, SceneKind kind = SceneKind.World, Action<Scene>? setup = null)
    {
        var scene = new Scene { Name = name, Kind = kind };
        setup?.Invoke(scene);
        return scene;
    }

    static Entity Add(Scene scene, string name, params Component[] components)
    {
        var entity = new Entity { Name = name };
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    /// <summary>Ticks frames until <paramref name="done"/> (or 10 s of real time), giving background loading real time too.</summary>
    static void RunUntil(GameSession session, Func<bool> done)
    {
        var start = DateTime.UtcNow;
        while (!done() && DateTime.UtcNow - start < TimeSpan.FromSeconds(10))
        {
            session.Tick(1 / 60f);
            if (!done()) Thread.Sleep(1); // reading happens in the background
        }
    }

    /// <summary>Waits (without playing) until background reading has done something.</summary>
    static void WaitFor(Func<bool> done) => SpinWait.SpinUntil(done, TimeSpan.FromSeconds(10));

    [Fact]
    public void Menu_LinksThroughALoadingScreen_ToTheLevel_PreloadingThem()
    {
        using var project = new Project();
        project.Write(Make("Level", setup: s => Add(s, "Goal")));
        project.Write(Make("Loading", SceneKind.Loading, s => s.Loading.MinimumSeconds = 0.5f));
        var menu = Make("Menu", SceneKind.Menu, s => Add(s, "Start", new SceneLink { Target = "Level", Via = "Loading", When = SceneLinkTrigger.Manual }));
        project.Write(menu);

        Cursor.Locked = true;
        using var session = new GameSession(SceneFile.Copy(menu), projectRoot: project.Root);
        Assert.False(Cursor.Locked); // menus free the mouse
        var changes = new List<string>();
        session.SceneChanged += s => changes.Add(s.Name);
        WaitFor(() => session.IsPreloaded("Level") && session.IsPreloaded("Loading"));
        Assert.True(session.IsPreloaded("Level"));   // read while the menu plays
        Assert.Equal("Menu", session.Scene.Name);

        session.Scene.All().First(e => e.Name == "Start").Get<SceneLink>()!.Go(); // as a script would
        RunUntil(session, () => changes.Count == 1);
        Assert.Equal(["Loading"], changes);
        Assert.True(Game.IsLoading);
        Assert.Equal("Level", Game.LoadingScene);
        session.Tick(1 / 60f);
        Assert.Equal("Loading", session.Scene.Name); // shown for its minimum time

        RunUntil(session, () => changes.Count == 2);
        Assert.Equal(["Loading", "Level"], changes);
        Assert.NotNull(session.Scene.All().FirstOrDefault(e => e.Name == "Goal"));
        Assert.False(Game.IsLoading);
    }

    [Fact]
    public void LoadingScreens_CanWaitForAKey_AndFade()
    {
        using var project = new Project();
        project.Write(Make("Level"));
        var loading = Make("Loading", SceneKind.Loading, s => (s.Loading.Target, s.Loading.Continue, s.Loading.MinimumSeconds, s.Loading.FadeSeconds) = ("Level", ContinueMode.OnKeyPress, 0, 0.2f));
        project.Write(loading);

        using var session = new GameSession(SceneFile.Copy(loading), projectRoot: project.Root);
        WaitFor(() => Game.LoadProgress >= 1);
        for (var i = 0; i < 30; i++) session.Tick(1 / 60f);
        Assert.Equal("Loading", session.Scene.Name); // ready, but waiting for a key

        Game.Continue();
        session.Tick(1 / 60f);
        session.Tick(1 / 60f);
        Assert.True(Game.Fade > 0);                  // fading out first
        Assert.Equal("Loading", session.Scene.Name);
        RunUntil(session, () => session.Scene.Name == "Level");
        Assert.Equal("Level", session.Scene.Name);
        RunUntil(session, () => Game.Fade == 0);      // and back in
        Assert.Equal(0, Game.Fade);
    }

    [Fact]
    public void Scripts_LoadScenesByName_AndTriggersCanToo()
    {
        using var project = new Project();
        project.Write(Make("Other"));
        var start = Make("Start", setup: s =>
        {
            var floor = Add(s, "Exit", new Collider { Shape = ColliderShape.Box, Size = new Vector3(4, 1, 4), IsTrigger = true },
                new SceneLink { Target = "Other", When = SceneLinkTrigger.OnTriggerEnter });
            Add(s, "Ball", Collider.Sphere(0.3f), new Rigidbody()).Transform.Position = new Vector3(0, 3, 0);
        });
        using var session = new GameSession(start, projectRoot: project.Root);
        RunUntil(session, () => session.Scene.Name == "Other");
        Assert.Equal("Other", session.Scene.Name); // the ball fell into the exit

        Game.LoadScene("Nowhere"); // a missing scene: an error, and the game carries on
        session.Tick(1 / 60f);
        Assert.Equal("Other", session.Scene.Name);

        Game.Quit();
        Assert.True(session.QuitRequested);
    }
}

public class SampleSceneTests
{
    [Fact]
    public void SampleScenes_AllLoad_AndTheTitleMenuLinksResolve()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*.scene", SearchOption.AllDirectories))
            SceneFile.Deserialize(File.ReadAllText(file)); // throws if any is broken

        var title = SceneFile.Deserialize(File.ReadAllText(Path.Combine(root, "Assets/Scenes/Title.scene")));
        Assert.Equal(SceneKind.Menu, title.Kind);
        using var session = new GameSession(title, projectRoot: root);
        foreach (var linked in GameSession.LinkedScenes(title)) Assert.NotNull(session.Resolve(linked));
        Assert.Equal(SceneKind.Loading, SceneFile.Deserialize(File.ReadAllText(session.Resolve("Loading")!)).Kind);
    }
}
