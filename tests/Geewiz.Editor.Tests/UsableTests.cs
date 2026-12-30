using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Walking up to things and using them: which one, holding, keys, and doors.</summary>
public class UsableTests
{
    static (Scene Scene, Entity Player) World()
    {
        var scene = new Scene { Name = "S" };
        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Add(new Inventory { Slots = 4 });
        var camera = scene.Create("Camera", player);
        camera.Add(new Camera());
        return (scene, player);
    }

    static Usable Put(Scene scene, string name, Vector3 at, Usable usable)
    {
        var entity = scene.Create(name);
        entity.Transform.Position = at;
        entity.Add(Collider.Box());
        return (Usable)entity.Add(usable);
    }

    static void Frame(GameSession session, bool down, float seconds = .1f)
    {
        var frame = new InputFrame();
        if (down) frame.Values["E"] = 1;
        Input.Update(frame);
        session.Tick(seconds);
    }

    sealed class Hears : Script
    {
        public List<string> Log = [];
        void OnUsed(Entity by) => Log.Add($"used {by.Name}");
        void OnLocked(Entity by) => Log.Add($"locked {by.Name}");
    }

    [Fact]
    public void TheOneLookedAt_IsUsed_NotOneBehind_TooFar_OrPastAWall()
    {
        var (scene, _) = World();
        var near = Put(scene, "Near", new(1.2f, 0, -1.6f), new());
        var ahead = Put(scene, "Ahead", new(0, 0, -2), new());
        Put(scene, "Behind", new(0, 0, 1.5f), new());
        Put(scene, "Far", new(0, 0, -4), new());
        using var session = new GameSession(scene);
        Frame(session, false);
        Assert.Same(ahead, Usable.Current);
        Frame(session, true);
        Frame(session, true);                   // one press is one use
        Assert.Equal((1, 0), (ahead.Used, near.Used));
        Frame(session, false);
        ahead.Enabled = false;
        Frame(session, false);
        Assert.Same(near, Usable.Current);
        var wall = scene.Create("Wall");
        (wall.Transform.Position, wall.Transform.Scale) = (new(0, 0, -.6f), new(6, 3, .1f));
        wall.Add(Collider.Box());
        Frame(session, false);
        Frame(session, false);
        Assert.Null(Usable.Current);
        near.NeedsSight = false;
        Frame(session, false);
        Assert.Same(near, Usable.Current);
    }

    [Fact]
    public void Holding_AndAKey()
    {
        var (scene, player) = World();
        var key = new GameItem { Title = "Key" };
        var chest = Put(scene, "Chest", new(0, 0, -2), new() { Prompt = "Open", Hold = .5f, Needs = key, TakesIt = true, Times = 1 });
        var hears = (Hears)chest.Entity!.Add(new Hears());
        using var session = new GameSession(scene);
        void Hold(int frames) { for (var i = 0; i < frames; i++) Frame(session, true); Frame(session, false); }
        Frame(session, false);
        Assert.Equal("Locked", chest.Says(player));
        Hold(6);
        Assert.Equal(0, chest.Used);
        Assert.Equal(["locked Player"], hears.Log);
        player.Get<Inventory>()!.Add(key);
        Assert.Equal("Open", chest.Says(player));
        Hold(3);                                // let go too soon
        Hold(3);
        Assert.Equal(0, chest.Used);
        for (var i = 0; i < 3; i++) Frame(session, true);
        Assert.InRange(Usable.Progress, .5f, .7f);
        Hold(9);
        Assert.Equal((1, "used Player"), (chest.Used, hears.Log[^1]));
        Assert.False(player.Get<Inventory>()!.Has(key));
        Assert.Null(Usable.Current);            // only once
    }

    [Fact]
    public void ADoor_SwingsAboutItsHinge_AndBackToExactlyWhereItWas()
    {
        var (scene, player) = World();
        var usable = Put(scene, "Door", new(0, 0, -2), new() { Prompt = "Open" });
        var entity = usable.Entity!;
        entity.Transform.Scale = new(1, 2, .1f);
        var door = (Geewiz.Door)entity.Add(new Geewiz.Door { Seconds = .5f, AwayFromUser = true });
        using var session = new GameSession(scene);
        Vector3 Hinge() => entity.Transform.TransformPoint(door.Hinge);
        Vector3 Edge() => entity.Transform.TransformPoint(-door.Hinge);
        var (hinge, start) = (Hinge(), entity.Transform.Position);
        Frame(session, true);
        for (var i = 0; i < 8; i++) { Frame(session, false); Assert.True(Vector3.Distance(hinge, Hinge()) < 1e-3f); }
        Assert.Equal((1f, "Close"), (door.Amount, usable.Says(player)));
        Assert.InRange(Edge().Z, -3.01f, -2.99f);           // away from the player, who stands at 0
        door.Toggle();
        for (var i = 0; i < 8; i++) Frame(session, false);
        Assert.Equal(start, entity.Transform.Position);
        player.Transform.Position = new(0, 0, -4);
        door.Open(player);
        for (var i = 0; i < 8; i++) Frame(session, false);
        Assert.InRange(Edge().Z, -1.01f, -.99f);            // the other way
        door.ShutsAfter = .3f;
        for (var i = 0; i < 12; i++) Frame(session, false);
        Assert.False(door.IsOpen);
        Assert.Equal(start, entity.Transform.Position);
    }

    [Fact]
    public void ALever_OpensAGate_AndEverythingIsKeptInTheFile()
    {
        var (scene, _) = World();
        var gate = scene.Create("Gate");
        gate.Add(new Geewiz.Door { Turn = default, Slide = new(0, 3, 0), Seconds = 0 });
        Put(scene, "Lever", new(0, 0, -2), new() { Prompt = "Pull", Also = null }).AlsoId = gate.Id;
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene));
        using var session = new GameSession(copy);
        Frame(session, false);
        Frame(session, true);
        Frame(session, false);
        Assert.Equal(3, copy.All().Single(e => e.Name == "Gate").Transform.Position.Y, 3);
    }
}
