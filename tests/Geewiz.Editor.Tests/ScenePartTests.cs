using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Scenes loaded into the running one: at the start, by distance and from scripts; their ids, what is switched off in them, and saved games.</summary>
[Collection("Prefabs")] // ScriptTypes and SavedGame.Folder are shared
public sealed class ScenePartTests : IDisposable
{
    readonly TempDir _dir = new(), _saves = new();

    public ScenePartTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir.Path, "Assets/Scenes"));
        SavedGame.Folder = _saves.Path;
    }

    public void Dispose() { SavedGame.DefaultFolder(); ScriptTypes.Set([]); _dir.Dispose(); _saves.Dispose(); }

    static Entity Put(Scene scene, string name, Entity? parent, Vector3 at, params Component[] components)
    {
        var entity = new Entity { Name = name };
        foreach (var c in components) entity.Add(c);
        entity.Transform.Position = at;
        scene.Attach(entity, parent);
        return entity;
    }

    void Write(Scene scene) => File.WriteAllText(Path.Combine(_dir.Path, "Assets/Scenes", scene.Name + SceneFile.Extension), SceneFile.Serialize(scene));

    /// <summary>A room with a lamp, a light switch that knows its lamp, a crate that is kept in saved games, and a camera and sun of its own.</summary>
    void WriteRoom()
    {
        var room = new Scene { Name = "Room" };
        Put(room, "Room Camera", null, default, new Camera(), new AudioListener());
        Put(room, "Room Sun", null, default, new Light());
        var lamp = Put(room, "Lamp", null, new(1, 2, 0), new Light { Kind = LightType.Point });
        Put(room, "Switch", null, default, new RoomSwitch { lamp = lamp });
        Put(room, "Crate", null, new(2, 0, 0), new SaveThis { Place = true, Destroyed = true, AcrossScenes = true });
        Write(room);
    }

    public sealed class RoomSwitch : Script { public Entity? lamp; public int started; public string found = ""; public void Start() { started++; found = Find("Lamp")!.Id + " " + Find("Main Camera")!.Name; } }

    static (Scene Scene, Entity Camera) World(params ScenePart[] parts)
    {
        var world = new Scene { Name = "World" };
        var camera = Put(world, "Main Camera", null, default, new Camera());
        for (var i = 0; i < parts.Length; i++) Put(world, $"Place {i}", null, new(i * 100, 0, 0), parts[i]);
        return (world, camera);
    }

    static void Until(GameSession session, Func<bool> done)
    {
        var start = DateTime.UtcNow;
        while (!done() && DateTime.UtcNow - start < TimeSpan.FromSeconds(10)) { session.Tick(1 / 60f); Thread.Sleep(1); }
        Assert.True(done());
        session.Tick(1 / 60f);
    }

    static Entity In(GameSession session, string place, string name) => session.Scene.All().Single(e => e.Name == place).SelfAndDescendants().Single(e => e.Name == name);
    static ScenePart Part(GameSession session, string place) => session.Scene.All().Single(e => e.Name == place).Get<ScenePart>()!;

    [Fact]
    public void TwoOfTheSameRoom_AreApart_AndLeaveTheWorldsCameraAndSunAlone()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var (world, _) = World(new ScenePart { Scene = "Room" }, new ScenePart { Scene = "Room" });
        using var session = new GameSession(world, projectRoot: _dir.Path);
        Until(session, () => Part(session, "Place 0").IsLoaded && Part(session, "Place 1").IsLoaded);
        Assert.Equal(new Vector3(101, 2, 0), In(session, "Place 1", "Lamp").Transform.WorldPosition());
        // Each switch has its own room's lamp, and has started.
        foreach (var place in new[] { "Place 0", "Place 1" })
        {
            var script = In(session, place, "Switch").Get<RoomSwitch>()!;
            Assert.Same(In(session, place, "Lamp"), script.lamp);
            Assert.Equal(1, script.started);
            Assert.Equal($"{script.lamp!.Id} Main Camera", script.found);     // by name too, its own first, then the world's
        }
        Assert.Equal(session.Scene.All().Count(), session.Scene.All().Select(e => e.Id).Distinct().Count());
        Assert.Equal("Main Camera", session.Scene.Active<Camera>().Single(c => c.Enabled).Entity!.Name);
        Assert.DoesNotContain(session.Scene.Active<Light>(), l => l is { Enabled: true, Kind: LightType.Directional });
        Assert.Contains(session.Scene.Active<Light>(), l => l is { Enabled: true, Kind: LightType.Point });
    }

    [Fact]
    public void WhenNear_ComesAndGoes_WithTheCamera_AndRemembersWhatIsTicked()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var (world, camera) = World(new ScenePart { Scene = "Room", When = ScenePartTrigger.WhenNear, Distance = 20 });
        camera.Transform.Position = new(0, 0, 50);
        using var session = new GameSession(world, projectRoot: _dir.Path);
        for (var i = 0; i < 20; i++) session.Tick(1 / 60f);
        var part = Part(session, "Place 0");
        Assert.False(part.IsLoaded || part.IsLoading);
        camera.Transform.Position = new(0, 0, 10);
        Until(session, () => part.IsLoaded);
        In(session, "Place 0", "Crate").Transform.Position = new(5, 0, 5);
        camera.Transform.Position = new(0, 0, 23);                       // just outside: it stays, so that standing on the line doesn't flicker
        for (var i = 0; i < 5; i++) session.Tick(1 / 60f);
        Assert.True(part.IsLoaded);
        camera.Transform.Position = new(0, 0, 60);
        Until(session, () => !part.IsLoaded);
        Assert.Empty(part.Entity!.Children);
        camera.Transform.Position = new(0, 0, 10);
        Until(session, () => part.IsLoaded);
        Assert.Equal(new Vector3(5, 0, 5), In(session, "Place 0", "Crate").Transform.Position);
    }

    [Fact]
    public void WhatWasCarriedOff_Stays_AndIsNotThereTwiceWhenTheRoomComesBack()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var (world, camera) = World(new ScenePart { Scene = "Room", When = ScenePartTrigger.Manual });
        using var session = new GameSession(world, projectRoot: _dir.Path);
        var part = Part(session, "Place 0");
        part.Load();
        Until(session, () => part.IsLoaded);
        var crate = In(session, "Place 0", "Crate");
        session.Scene.Detach(crate);
        session.Scene.Attach(crate, camera);
        part.Unload();
        Until(session, () => !part.IsLoaded);
        Assert.Same(session.Scene, crate.Scene);
        part.Load();
        Until(session, () => part.IsLoaded);
        Assert.Same(crate, session.Scene.All().Single(e => e.Name == "Crate"));
    }

    [Fact]
    public void ASavedGame_FindsTheRoomsObjectsAgain()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var (world, _) = World(new ScenePart { Scene = "Room" });
        Write(world);
        using (var session = new GameSession(SceneFile.Copy(world), projectRoot: _dir.Path))
        {
            Until(session, () => Part(session, "Place 0").IsLoaded);
            In(session, "Place 0", "Crate").Transform.Position = new(7, 0, 7);
            Assert.True(SavedGame.Save("one"));
        }
        using (var session = new GameSession(SceneFile.Copy(world), projectRoot: _dir.Path))
        {
            Assert.True(SavedGame.Load("one"));
            session.Tick(1 / 60f);
            session.Tick(1 / 60f);
            Until(session, () => Part(session, "Place 0").IsLoaded);
            Assert.Equal(new Vector3(7, 0, 7), session.Scene.All().Single(e => e.Name == "Crate").Transform.Position);
        }
    }

    [Fact]
    public void StartingTheLevelAgain_StartsItsRoomsAgain_AndGoingAwayAndBackDoesNot()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var (world, _) = World(new ScenePart { Scene = "Room" });
        Write(world);
        var (other, _) = World();
        other.Name = "Other";
        Write(other);
        using var session = new GameSession(SceneFile.Copy(world), projectRoot: _dir.Path);
        void Go(string scene) { var was = session.Scene; Game.LoadScene(scene); Until(session, () => session.Scene != was); }
        Until(session, () => Part(session, "Place 0").IsLoaded);
        In(session, "Place 0", "Crate").Transform.Position = new(7, 0, 7);
        Go("Other");
        Go("World");
        Until(session, () => Part(session, "Place 0").IsLoaded);
        Assert.Equal(new Vector3(7, 0, 7), In(session, "Place 0", "Crate").Transform.Position);
        Go("World");
        Until(session, () => Part(session, "Place 0").IsLoaded);
        Assert.Equal(new Vector3(2, 0, 0), In(session, "Place 0", "Crate").Transform.Position);
    }

    [Fact]
    public void FromAScript_ItIsAddedAndTakenAway_AndMistakesAreSaid()
    {
        ScriptTypes.Set([typeof(RoomSwitch)]);
        WriteRoom();
        var loop = new Scene { Name = "Loop" };
        Put(loop, "Again", null, default, new ScenePart { Scene = "Loop" });
        Write(loop);
        var (world, _) = World();
        using var session = new GameSession(world, projectRoot: _dir.Path);
        Assert.Null(Game.AddScene("Nowhere"));
        var (a, b) = (Game.AddScene("Room", new(0, 5, 0))!, Game.AddScene("Room")!);
        Assert.NotEqual(a.Entity!.Id, b.Entity!.Id);
        Until(session, () => a.IsLoaded && b.IsLoaded);
        Assert.Equal(7, a.Objects.Single(o => o.Name == "Lamp").Transform.WorldPosition().Y);
        a.Unload();
        Until(session, () => !a.IsLoaded);
        Assert.True(b.IsLoaded);
        var endless = Game.AddScene("Loop")!;
        Until(session, () => endless.IsLoaded);
        for (var i = 0; i < 30; i++) { session.Tick(1 / 60f); Thread.Sleep(1); }
        Assert.Single(session.Scene.All(), e => e.Name == "Again");       // it stops there, instead of going on for ever
    }
}
