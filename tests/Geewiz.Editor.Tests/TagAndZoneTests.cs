using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class TagAndZoneTests
{
    static Entity Add(Scene scene, string name, Vector3 at, params Component[] parts)
    {
        var e = new Entity { Name = name };
        e.Transform.Position = at;
        foreach (var part in parts) e.Add(part);
        scene.Attach(e, null);
        return e;
    }

    [Fact]
    public void Tags_AreSavedWithTheScene_AndFoundWhateverTheirCase()
    {
        var scene = new Scene();
        var orc = Add(scene, "Orc", default);
        orc.Tags.Add("Enemy");
        orc.Tags.Add("burning");
        Add(scene, "Door", default);
        var json = SceneFile.Serialize(scene);
        Assert.Equal(1, json.Split("\"tags\"").Length - 1);          // an object without any says nothing
        var back = SceneFile.Deserialize(json);
        var found = Assert.Single(back.WithTag("ENEMY"));
        Assert.Equal("Orc", found.Name);
        Assert.True(found.HasTag("Burning"));
        Assert.Equal(json, SceneFile.Serialize(back));
        found.Active = false;
        Assert.Empty(back.WithTag("enemy"));
    }

    [Fact]
    public void TheTagsRow_AddsAndRemoves_AsUndoSteps_OnEverySelectedObject()
    {
        var editor = new EditorContext();
        var a = editor.Scenes.CreateEntity("A");
        var b = editor.Scenes.CreateEntity("B");
        TagField.Change(editor, [a, b], TagField.Clean(" #Guard Dog "), add: true);
        Assert.True(a.HasTag("guard-dog") && b.HasTag("guard-dog"));
        Assert.Equal(["guard-dog"], TagField.Known(editor.Scenes.Active));
        Assert.True(HierarchyPanel.Matches(a, ["#guard"]));
        Assert.False(HierarchyPanel.Matches(a, ["#cat"]));
        TagField.Change(editor, [b], "guard-dog", add: false);
        editor.Undo.Undo();
        Assert.True(b.HasTag("guard-dog"));
        editor.Undo.Undo();
        Assert.False(a.HasTag("guard-dog") || b.HasTag("guard-dog"));
    }

    [Fact]
    public void AZone_KnowsWhatIsInside_ByTag_AndTellsWhenItComesAndGoes()
    {
        var scene = new Scene();
        var zone = new Zone { Size = new(4, 4, 4) };
        Add(scene, "Room", default, zone, Collider.Box());
        var hero = Add(scene, "Hero", new(10, 0, 0), new CharacterController());
        hero.Tags.Add("player");
        var crate = Add(scene, "Crate", new(0, 0, 1), new Rigidbody { UseGravity = false }, Collider.Box());
        Add(scene, "Wall", default, Collider.Box());                      // doesn't move: not looked for
        List<string> log = [];
        zone.Entered += e => log.Add("+" + e.Name);
        zone.Left += e => log.Add("-" + e.Name);

        Zone.UpdateAll(scene);
        Assert.Equal([crate], zone.Inside);
        Assert.Empty(zone["player"]);

        hero.Transform.Position = new(2.2f, 0, 0);                         // its side is in, its middle isn't
        Zone.UpdateAll(scene);
        Assert.Equal([hero], zone["Player"]);
        Assert.Equal((2, 1), (zone.Count(), zone.Count("player")));
        Assert.True(zone.Contains(hero));
        Assert.Same(crate, zone.First());
        zone.CountsWhen = ZoneEntry.Middle;
        Zone.UpdateAll(scene);
        Assert.False(zone.Contains(hero));

        zone.CountsWhen = ZoneEntry.Whole;
        hero.Transform.Position = new(1.5f, 0, 0);
        crate.Transform.Position = new(0, 0, 1.8f);
        Zone.UpdateAll(scene);
        Assert.Equal([hero], zone.Inside);

        zone.OnlyTagged = "enemy, boss";
        Zone.UpdateAll(scene);
        Assert.Equal(0, zone.Count());
        Assert.Equal(["+Crate", "+Hero", "-Hero", "-Crate", "+Hero", "-Hero"], log);
    }

    [Fact]
    public void AZone_TurnsAndScalesWithItsObject_AndLetsGoOfWhatIsGone()
    {
        var scene = new Scene();
        var zone = new Zone { Size = new(10, 2, 1), CountsWhen = ZoneEntry.Middle, Finds = ZoneFinds.Everything };
        var room = Add(scene, "Room", default, zone);
        var lamp = Add(scene, "Lamp", new(0, 0, 4));
        Assert.Empty(zone.Preview());
        room.Transform.Rotation = new(0, 90, 0);
        Assert.Equal([lamp], zone.Preview());
        Zone.UpdateAll(scene);
        scene.Detach(lamp);
        Zone.UpdateAll(scene);
        Assert.Empty(zone.Inside);

        var ball = new Zone { Shape = ZoneShape.Ball, Radius = 1 };
        var bubble = Add(scene, "Bubble", new(100, 0, 0), ball);
        bubble.Transform.Scale = new(3);
        var stone = Add(scene, "Stone", new(103.4f, 0, 0), new Rigidbody(), Collider.Sphere(.5f));
        Assert.Equal([stone], ball.Preview());
        stone.Transform.Position = new(103.6f, 0, 0);
        Assert.Empty(ball.Preview());
    }

    [Fact]
    public void AZone_IsSaved_AndShowsWhatIsInsideInTheInspector()
    {
        var editor = new EditorContext();
        var entity = editor.Scenes.CreateEntity("Goal", null, e => e.Add(new Zone { Radius = 7, Shape = ZoneShape.Ball, OnlyTagged = "ball" }));
        var back = SceneFile.Deserialize(SceneFile.Serialize(editor.Scenes.Active)).Active<Zone>().Single();
        Assert.Equal((7f, ZoneShape.Ball, "ball"), (back.Radius, back.Shape, back.OnlyTagged));
        editor.Scenes.CreateEntity("Football", null, e => { e.Add(new Rigidbody()); e.Tags.Add("ball"); });
        var gui = new FakeGui();
        ZoneInspector.Draw(gui, editor, entity.Get<Zone>()!, new MemberEditor());
        Assert.Contains(gui.Drawn, t => t.Contains("Football"));
    }
}
