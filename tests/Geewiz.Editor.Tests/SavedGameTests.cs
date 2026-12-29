using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Saved games: what is ticked comes back, in the right scene, after Start, and nothing else does.</summary>
[Collection("Prefabs")] // ScriptTypes, Prefabs.ProjectRoot and SavedGame.Folder are shared
public sealed class SavedGameTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("geewiz-saves-").FullName;
    readonly string? _previous = Prefabs.ProjectRoot;
    readonly List<GameSession> _sessions = [];

    public SavedGameTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Scenes"));
        Directory.CreateDirectory(Path.Combine(_root, "Assets", "Prefabs"));
        Prefabs.ProjectRoot = _root;
        SavedGame.Folder = Path.Combine(_root, "Saves");
        ScriptTypes.Set([typeof(SaveHero), typeof(SaveSpawner), typeof(SaveCounter)]);
    }

    public void Dispose()
    {
        foreach (var session in _sessions) session.Dispose();
        SavedGame.DefaultFolder();
        ScriptTypes.Set([]);
        Prefabs.ProjectRoot = _previous;
        Directory.Delete(_root, recursive: true);
    }

    Scene Write(string name, Action<Scene> fill, SceneKind kind = SceneKind.World)
    {
        var scene = new Scene { Name = name, Kind = kind };
        fill(scene);
        SceneFile.Save(scene, Path.Combine(_root, "Assets", "Scenes", name + ".scene"));
        return scene;
    }

    static Entity Put(Scene scene, string name, Vector3 at, params Component[] components)
    {
        var entity = scene.Create(name);
        entity.Transform.Position = at;
        foreach (var c in components) entity.Add(c);
        return entity;
    }

    GameSession Play(Scene scene)
    {
        foreach (var old in _sessions) old.Dispose();
        _sessions.Clear();
        var session = new GameSession(SceneFile.Copy(scene), projectRoot: _root);
        _sessions.Add(session);
        session.Tick(1 / 60f);
        return session;
    }

    static Entity Get(GameSession session, string name) => session.Scene.All().Single(e => e.Name == name);
    static bool Has(GameSession session, string name) => session.Scene.All().Any(e => e.Name == name);
    static void Tick(GameSession session, int frames = 2) { for (var i = 0; i < frames; i++) session.Tick(1 / 60f); }

    [Fact]
    public void WhatWasExploredOfAGrid_IsKept_WithoutATick()
    {
        var level = Write("Maze", s =>
        {
            var board = Put(s, "Board", default, new Grid { Columns = 8, Rows = 1, Palette = [new() { Name = "Floor" }] }, new GridVeil { FadeTime = 0 });
            for (var x = 0; x < 8; x++) board.Get<Grid>()!.Place(new(x, 0), 0);
            Put(s, "Hero", default, new GridMover { Sight = 1 });
        });
        var game = Play(level);
        Get(game, "Board").Get<GridVeil>()!.Reveal([new(5, 0)]);
        Tick(game);
        Assert.True(SavedGame.Save("Map"));
        game = Play(level);
        Assert.False(Get(game, "Board").Get<GridVeil>()!.IsExplored(new(5, 0)));
        Assert.True(SavedGame.Load("Map"));
        Tick(game);
        var veil = Get(game, "Board").Get<GridVeil>()!;
        Assert.Equal((true, true, false), (veil.IsExplored(new(5, 0)), veil.IsSeen(new(1, 0)), veil.IsExplored(new(4, 0))));
        Assert.True(veil.Grid!.Get<MeshRenderer>(new(5, 0))!.Enabled);
        Assert.False(veil.Grid.Get<MeshRenderer>(new(4, 0))!.Enabled);
    }

    [Fact]
    public void WhatIsTicked_ComesBack_AndTheRestStartsAfresh()
    {
        var level = Write("Level", s =>
        {
            Put(s, "Hero", new(0, 1, 0), new SaveHero(), new SaveThis { Values = ["SaveHero.health", "SaveHero.bag", "SaveHero._secret", "SaveHero.friend"] });
            Put(s, "Lamp", default, new Light { Intensity = 1 }, new SaveThis { Place = false, Values = ["Light.Intensity", "Light.Color", "Light.Enabled"] });
            Put(s, "Coin", default, new SaveThis());
            Put(s, "Door", default, new SaveThis());
            Put(s, "Plain", default);
        });
        var game = Play(level);
        var hero = Get(game, "Hero").Get<SaveHero>()!;
        Assert.Equal(100, hero.health);                                       // its Start sets it
        (hero.health, hero.coins, hero.other, hero.friend, hero.Secret) = (37, 12, 99, Get(game, "Door"), 5);
        hero.bag.Add(new() { name = "Rope", count = 3 });
        hero.Entity!.Transform.Position = new(5, 1, -3);
        hero.Entity.Transform.Rotation = new(0, 90, 0);
        var lamp = Get(game, "Lamp").Get<Light>()!;
        (lamp.Intensity, lamp.Color, lamp.Enabled) = (4.5f, new(1, 0, 0, 1), false);
        Get(game, "Lamp").Transform.Position = new(9, 9, 9);                  // not ticked
        ScriptRunner.QueueDestroy(Get(game, "Coin"));
        Get(game, "Door").Active = false;
        Get(game, "Plain").Transform.Position = new(7, 0, 0);
        SavedGame.Set("chapter", 3);
        SavedGame.Title = "The Cellar";
        game.DialogueVariables.Set("met", 1);
        Assert.True(SavedGame.Save("One"));                                   // the coin is only on its way out: still gone
        Assert.Equal(1, hero.savings);

        // Another day.
        game = Play(level);
        Assert.Equal(0, SavedGame.Get("chapter", 0));
        Assert.True(SavedGame.Load("One"));
        Tick(game);
        hero = Get(game, "Hero").Get<SaveHero>()!;
        Assert.Equal((37, 12, 0, 5), (hero.health, hero.coins, hero.other, hero.Secret));
        Assert.Equal(("Rope", 3), (hero.bag.Single().name, hero.bag.Single().count));
        Assert.Same(Get(game, "Door"), hero.friend);
        Assert.Equal(1, hero.loads);
        Assert.Equal(37, hero.healthWhenLoaded);
        Assert.Equal(new Vector3(5, 1, -3), hero.Entity!.Transform.Position);
        Assert.Equal(new Vector3(0, 90, 0), hero.Entity.Transform.Rotation);
        lamp = Get(game, "Lamp").Get<Light>()!;
        Assert.Equal((4.5f, new Vector4(1, 0, 0, 1), false), (lamp.Intensity, lamp.Color, lamp.Enabled));
        Assert.Equal(default, Get(game, "Lamp").Transform.Position);
        Assert.False(Has(game, "Coin"));
        Assert.False(Get(game, "Door").Active);
        Assert.Equal(default, Get(game, "Plain").Transform.Position);
        Assert.Equal(3, SavedGame.Get("chapter", 0));
        Assert.Equal(1, game.DialogueVariables.GetNumber("met"));
        var slot = Assert.Single(SavedGame.Slots);
        Assert.Equal(("One", "Level", "The Cellar"), (slot.Name, slot.Scene, slot.Title));
    }

    [Fact]
    public void ObjectsMadeWhilePlaying_AreMadeAgain_FromTheirPrefab_OrWhole()
    {
        var enemy = new Entity { Name = "Enemy" };
        enemy.Add(new SaveCounter());
        enemy.Add(new SaveThis { Values = ["SaveCounter.count"] });
        var hat = new Entity { Name = "Hat" };
        var arm = new Entity { Name = "Arm" };
        var workshop = new Scene();
        workshop.Attach(enemy, null);
        workshop.Attach(hat, enemy);
        workshop.Attach(arm, enemy);
        Prefabs.Create(enemy, "Assets/Prefabs/Enemy.prefab");

        var level = Write("Level", s => Put(s, "Spawner", default, new SaveSpawner()));
        var game = Play(level);
        Assert.Equal(1, game.Scene.All().Count(e => e.Name == "Enemy"));      // its Start makes one
        var first = Get(game, "Enemy");
        first.Transform.Position = new(1, 2, 3);
        first.Get<SaveCounter>()!.count = 8;
        ScriptRunner.QueueDestroy(first.Children.Single(c => c.Name == "Hat"));
        var second = Get(game, "Spawner").Get<SaveSpawner>()!.Make("Enemy", new(4, 0, 0));
        second.Name = "Boss";
        var plain = Put(game.Scene, "Crate", new(0, 5, 0), new MeshRenderer { Shape = PrimitiveShape.Sphere }, new SaveThis());
        Put(game.Scene, "Spark", default);                                    // nobody asked to keep it
        Tick(game);
        var ids = (first.Id, second.Id, plain.Id);
        Assert.True(SavedGame.Save("Two"));

        game = Play(level);
        Assert.True(SavedGame.Load("Two"));
        Tick(game, 3);
        Assert.Equal(["Boss", "Crate", "Enemy", "Spawner"], game.Scene.Roots.Select(e => e.Name).Order());     // not a second Enemy from Start
        first = Get(game, "Enemy");
        Assert.Equal(ids, (first.Id, Get(game, "Boss").Id, Get(game, "Crate").Id));
        Assert.Equal((new Vector3(1, 2, 3), 8), (first.Transform.Position, first.Get<SaveCounter>()!.count));
        Assert.Equal(["Arm"], first.Children.Select(c => c.Name));
        Assert.Equal(2, Get(game, "Boss").Children.Count);
        Assert.Equal(PrimitiveShape.Sphere, Get(game, "Crate").Get<MeshRenderer>()!.Shape);

        // Saved again from there, it is the same.
        Assert.True(SavedGame.Save("Two"));
        Assert.True(SavedGame.Load("Two"));
        Tick(game, 3);
        Assert.Equal(4, game.Scene.Roots.Count);
    }

    [Fact]
    public void MovingBodies_CarryOnMoving_AndThingsStayOnWhatTheyWerePutOn()
    {
        var level = Write("Level", s =>
        {
            Put(s, "Ball", new(0, 50, 0), new Rigidbody(), Collider.Sphere(), new SaveThis { Movement = true });
            Put(s, "Cart", new(3, 0, 0), new SaveThis());
            Put(s, "Box", default, new SaveThis());
            var group = Put(s, "Group", default, new SaveThis { Children = true });
            s.Create("Inside", group);
        });
        var game = Play(level);
        Tick(game, 30);
        var ball = Get(game, "Ball");
        var (height, speed) = (ball.Transform.Position.Y, ball.Get<Rigidbody>()!.Velocity.Y);
        Assert.True(speed < -3);
        var box = Get(game, "Box");
        game.Scene.Detach(box);
        game.Scene.Attach(box, Get(game, "Cart"));
        Get(game, "Inside").Transform.Position = new(0, 2, 0);
        SavedGame.Save("Three");

        game = Play(level);
        SavedGame.Load("Three");
        Tick(game, 1);
        ball = Get(game, "Ball");
        Assert.InRange(ball.Transform.Position.Y, height - 0.2f, height + 0.01f);
        game.Tick(1 / 60f);
        Assert.InRange(ball.Get<Rigidbody>()!.Velocity.Y, speed - 0.6f, speed + 0.1f);
        Assert.Equal("Cart", Get(game, "Box").Parent?.Name);
        Assert.Equal(new Vector3(0, 2, 0), Get(game, "Inside").Transform.Position);
    }

    [Fact]
    public void BetweenScenes_WhatIsTickedForIt_IsRemembered_UntilTheSceneIsStartedAgain()
    {
        var level = Write("Level", s =>
        {
            Put(s, "Chest", default, new SaveThis { AcrossScenes = true, Values = ["SaveCounter.count"] }, new SaveCounter());
            Put(s, "Coin", default, new SaveThis { AcrossScenes = true });
            Put(s, "Hero", default, new SaveThis());
        });
        Write("Cave", s => Put(s, "Bat", default, new SaveThis()));
        var game = Play(level);
        Get(game, "Chest").Get<SaveCounter>()!.count = 4;
        Get(game, "Hero").Transform.Position = new(8, 0, 0);
        ScriptRunner.QueueDestroy(Get(game, "Coin"));
        Tick(game);
        Game.LoadScene("Cave");
        Tick(game);
        Assert.True(Has(game, "Bat"));
        Assert.True(SavedGame.Save("Cave Save"));
        Game.LoadScene("Level");
        Tick(game);
        Assert.Equal(4, Get(game, "Chest").Get<SaveCounter>()!.count);
        Assert.False(Has(game, "Coin"));
        Assert.Equal(default, Get(game, "Hero").Transform.Position);          // not ticked for it

        Game.LoadScene("Level");                                              // "try again"
        Tick(game);
        Assert.Equal(0, Get(game, "Chest").Get<SaveCounter>()!.count);
        Assert.True(Has(game, "Coin"));

        // The save made in the cave knows about the level too.
        game = Play(level);
        Assert.True(SavedGame.Load("Cave Save"));
        Tick(game);
        Assert.Equal("Cave", game.Scene.Name);
        Game.LoadScene("Level");
        Tick(game);
        Assert.Equal(4, Get(game, "Chest").Get<SaveCounter>()!.count);

        // A new game knows nothing.
        Assert.True(SavedGame.New("Level"));
        Tick(game);
        Assert.Equal(0, Get(game, "Chest").Get<SaveCounter>()!.count);
        Assert.True(Has(game, "Coin"));
    }

    [Fact]
    public void ADamagedSave_FallsBackOnTheOneBefore_AndABadOneChangesNothing()
    {
        var level = Write("Level", s => Put(s, "Counter", default, new SaveCounter(), new SaveThis { Values = ["SaveCounter.count"] }));
        var game = Play(level);
        Assert.False(SavedGame.Load("Nothing"));
        Assert.False(SavedGame.Load());
        Get(game, "Counter").Get<SaveCounter>()!.count = 1;
        SavedGame.Save("A");
        Get(game, "Counter").Get<SaveCounter>()!.count = 2;
        SavedGame.Save("A");
        var path = Path.Combine(SavedGame.Folder, "A.save");
        File.WriteAllText(path, File.ReadAllText(path)[..60]);                // cut short, as by a power cut
        Assert.Single(SavedGame.Slots);
        Assert.True(SavedGame.Load("A"));
        Tick(game);
        Assert.Equal(1, Get(game, "Counter").Get<SaveCounter>()!.count);

        File.WriteAllText(path, "{}x");
        File.WriteAllText(path + ".bak", "");
        Get(game, "Counter").Get<SaveCounter>()!.count = 6;
        Assert.False(SavedGame.Load("A"));
        Tick(game);
        Assert.Equal(6, Get(game, "Counter").Get<SaveCounter>()!.count);

        // Names can't reach outside the folder.
        Assert.False(SavedGame.Save("../.."));
        Assert.True(SavedGame.Save("../Out"));
        Assert.True(File.Exists(Path.Combine(SavedGame.Folder, "Out.save")));
        Assert.True(SavedGame.Delete("Out"));
        Assert.True(SavedGame.Delete("A"));
        Assert.Empty(SavedGame.Slots);
    }

    [Fact]
    public void ASaveFromAnOlderVersionOfTheGame_StillLoads()
    {
        var game = Play(Write("Level", s =>
        {
            Put(s, "Counter", new(1, 0, 0), new SaveCounter(), new SaveThis { Values = ["SaveCounter.count"] });
            Put(s, "Removed", default, new SaveThis());
        }));
        Get(game, "Counter").Transform.Position = new(2, 0, 0);
        var id = Get(game, "Counter").Id;
        SavedGame.Save("Old");
        var level = Write("Level", s =>
        {
            var counter = new Entity { Id = id, Name = "Counter" };          // its script is gone, and so is an object; another is new
            counter.Add(new SaveThis());
            s.Attach(counter, null);
            Put(s, "New", new(3, 0, 0), new SaveThis());
        });
        game = Play(level);
        Assert.True(SavedGame.Load("Old"));
        Tick(game);
        Assert.Equal(new Vector3(2, 0, 0), Get(game, "Counter").Transform.Position);
        Assert.Equal(new Vector3(3, 0, 0), Get(game, "New").Transform.Position);
    }

    [Fact]
    public void ASceneThatIsBeingEdited_LoadsAsItIsInTheEditor()
    {
        var scene = new Scene { Name = "Untitled" };                         // never saved to a file
        Put(scene, "Counter", default, new SaveCounter(), new SaveThis { Values = ["SaveCounter.count"] });
        var session = new GameSession(SceneFile.Copy(scene), projectRoot: _root, again: () => SceneFile.Copy(scene));
        _sessions.Add(session);
        Tick(session);
        Get(session, "Counter").Get<SaveCounter>()!.count = 3;
        Assert.True(SavedGame.Save("Draft"));
        Get(session, "Counter").Get<SaveCounter>()!.count = 30;
        Assert.True(SavedGame.Load("Draft"));
        Tick(session);
        Assert.Equal(3, Get(session, "Counter").Get<SaveCounter>()!.count);
    }

    [Fact]
    public void ASavePoint_SavesWhenThePlayerWalksIn_AndContinueLoadsTheNewest()
    {
        var level = Write("Level", s =>
        {
            Put(s, "Point", default, new Collider { Shape = ColliderShape.Box, Size = new(2, 2, 2), IsTrigger = true }, new SaveAction { OnlyTagged = "player", Slot = "Auto" });
            Put(s, "Crate", new(0, 3, 0), new Rigidbody(), Collider.Box());
            Put(s, "Hero", new(0.3f, 9, 0), new Rigidbody(), Collider.Sphere(), new SaveThis()).Tags.Add("player");
        });
        var menu = Write("Menu", s =>
        {
            var canvas = Put(s, "Canvas", default, new Canvas());
            foreach (var (name, action) in new[] { ("Continue", new SaveAction { Does = SaveActionKind.Load, When = SaveActionTrigger.Manual, Slot = "" }), ("Grey", new SaveAction { Does = SaveActionKind.Load, When = SaveActionTrigger.OnClick, Slot = "" }) })
            {
                var button = s.Create(name, canvas);
                button.Add(new UIButton());
                button.Add(action);
            }
        }, SceneKind.Menu);
        var game = Play(menu);
        Assert.False(Get(game, "Grey").Get<UIButton>()!.Interactable);
        Assert.False(SavedGame.Save("Menu"));                                 // nothing to save in a menu

        game = Play(level);
        Tick(game, 45);
        Assert.True(Get(game, "Crate").Transform.Position.Y < 1.5f);
        Assert.False(SavedGame.Exists("Auto"));                               // only a crate so far
        Tick(game, 60);
        Assert.True(SavedGame.Exists("Auto"));

        game = Play(menu);
        Assert.True(Get(game, "Grey").Get<UIButton>()!.Interactable);
        Assert.True(Get(game, "Continue").Get<SaveAction>()!.Go());
        Tick(game);
        Assert.Equal("Level", game.Scene.Name);
        Assert.InRange(Get(game, "Hero").Transform.Position.Y, 0.5f, 2.5f);
        SavedGame.Delete("Auto");
        Tick(game, 60);
        Assert.False(SavedGame.Exists("Auto"));                               // still standing on it isn't walking into it
    }

    [Fact]
    public void ButtonsWork_WhenThePointerClicksThem()
    {
        Write("Next", s => Put(s, "There", default));
        var level = Write("Level", s =>
        {
            Put(s, "Counter", default, new SaveCounter(), new SaveThis { Values = ["SaveCounter.count"] });
            var canvas = Put(s, "Canvas", default, new Canvas());
            Component[] does =
            [
                new SaveAction { When = SaveActionTrigger.OnClick }, new SaveAction { When = SaveActionTrigger.OnClick, Does = SaveActionKind.Load },
                new SaveAction { When = SaveActionTrigger.OnClick, Does = SaveActionKind.NewGame, Scene = "Level" }, new SceneLink { When = SceneLinkTrigger.OnClick, Target = "Next" },
            ];
            for (var i = 0; i < does.Length; i++)
            {
                var button = s.Create($"Button {i}", canvas);
                button.Add(new UIButton { Anchor = UIAnchor.TopLeft, Offset = new(0, i * 100), Size = new(200, 80) });
                button.Add(does[i]);
            }
        });
        var game = Play(level);
        void Click(int button)
        {
            foreach (var down in new[] { false, true, false })
            {
                UISystem.HandlePointer(game.Scene, new(1920, 1080), new Vector2(100, button * 100 + 40), down);
                game.Tick(1 / 60f);
            }
            Tick(game);
        }
        SaveCounter Counter() => Get(game, "Counter").Get<SaveCounter>()!;
        Click(1);
        Assert.False(Get(game, "Button 1").Get<UIButton>()!.Interactable);     // nothing to load yet
        Counter().count = 5;
        Click(0);
        Assert.True(SavedGame.Exists("Save 1"));
        Counter().count = 9;
        Tick(game, 40);
        Click(1);
        Assert.Equal(5, Counter().count);
        Click(2);
        Assert.Equal(0, Counter().count);
        Click(3);
        Assert.Equal("Next", game.Scene.Name);
    }

    [Fact]
    public void TheInspectorsTicks_AreOneUndoStepEach()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Hero", setup: e => { e.Add(new SaveHero()); e.Add(new Light()); });
        var hero = entity.Get<SaveHero>()!;

        // Right-click on a field: Keep in Saved Games.
        FakeGui Inspector(Action<FakeGui> setup)
        {
            var gui = new FakeGui();
            setup(gui);
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);
            return gui;
        }
        editor.Selection.Select(entity);
        SaveTicks.Set(editor, [hero], ["health"], true);
        var ticks = entity.Get<SaveThis>()!;
        Assert.Equal((false, false, false), (ticks.Place, ticks.OnOff, ticks.Destroyed));     // only what was asked for
        Assert.Equal(["SaveHero.health"], ticks.Values);
        editor.Undo.Undo();
        Assert.Null(entity.Get<SaveThis>());

        editor.Scenes.AddComponent(entity, new SaveThis());
        ticks = entity.Get<SaveThis>()!;
        Inspector(g => g.FlipToggles.Add("Other##other"));
        Assert.Equal(["SaveHero.other"], ticks.Values);
        editor.Undo.Undo();
        Assert.Empty(ticks.Values);
        Assert.Equal("place, on or off, destroyed, coins", SaveTicks.Summary(entity));       // coins says so itself

        foreach (var page in new[] { "This Scene", "Saved Games" })
        {
            var gui = new FakeGui();
            gui.Pages["saved"] = page;
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.savedGames") ?? editor.Panels.Open("geewiz.savedGames")).OnGui(gui);
            Assert.Empty(gui.ItemIds.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key));
        }
        ticks.Values.Add("Gone.field");
        Assert.Contains(ComponentChecks.Problems(ticks), p => p.Message.Contains("Gone.field"));
    }

    [Fact]
    public void EveryComponentsFields_CanBeReadAndPutBack()
    {
        foreach (var type in EntityInspector.ComponentTypes)
        {
            var scene = new Scene();
            var entity = scene.Create("Thing");
            var component = entity.Add((Component)Activator.CreateInstance(type)!);
            foreach (var field in SavedField.Of(type))
                if (field.Read(component) is { } value)
                {
                    field.Write(component, value);
                    Assert.True(field.Read(component)?.GetRawText() == value.GetRawText(), $"{type.Name}.{field.Name} came back different");
                }
        }
    }
}

public sealed class SaveItem { public string name = ""; public int count; }

public sealed class SaveHero : Script
{
    public int health;
    [Saved] public int coins;
    public int other;
    int _secret;
    public List<SaveItem> bag = [];
    public Entity? friend;
    [NonSerialized] public int savings, loads, healthWhenLoaded;
    public int Secret { get => _secret; set => _secret = value; }
    void Start() => health = 100;
    void OnSaving() => savings++;
    void OnLoaded() { loads++; healthWhenLoaded = health; }
}

public sealed class SaveCounter : Script { public int count; }

public sealed class SaveSpawner : Script
{
    void Start() => Make("Enemy", default);
    public Entity Make(string name, Vector3 at) => Spawn(name, at);
}
