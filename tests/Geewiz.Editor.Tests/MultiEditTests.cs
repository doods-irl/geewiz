using Geewiz;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Xunit;

namespace Geewiz.Editor.Tests;

public class MultiEditTests
{
    [Fact]
    public void BatchKeepsExistingComponentsAndAlignsParentBeforeChild()
    {
        var editor = new EditorContext();
        var scene = editor.Scenes.Active;
        var a = scene.Create("Root");
        var b = scene.Create("Child", a);
        var c = scene.Create("Anchor");
        b.Transform.Position = new(3, 2, 1);
        c.Transform.Position = new(8, 7, 6);
        var original = a.Add<Collider>();
        SelectionTools.Change(editor, [a,b,c], typeof(Collider), 0, true);
        Assert.Single(a.Components);
        Assert.NotNull(b.Get<Collider>());
        original.Enabled = false;
        SelectionTools.SetEnabled(editor, [a,b,c], typeof(Collider), 0, false);
        Assert.False(b.Get<Collider>()!.Enabled);
        Assert.False(c.Get<Collider>()!.Enabled);
        editor.Undo.Undo();
        Assert.True(b.Get<Collider>()!.Enabled);
        Assert.True(c.Get<Collider>()!.Enabled);
        Assert.False(original.Enabled);
        SelectionTools.Change(editor, [a,b,c], typeof(Collider), 0, false);
        Assert.Null(a.Get<Collider>());
        editor.Undo.Undo();
        Assert.Same(original, a.Get<Collider>());
        editor.Undo.Undo();
        Assert.Null(b.Get<Collider>());
        SelectionTools.Align(editor, [b,a,c], 0);
        Assert.Equal(new System.Numerics.Vector3(8,2,1), b.Transform.WorldPosition());
        editor.Undo.Undo();
        Assert.Equal(3f, b.Transform.WorldPosition().X);
    }

    [Fact]
    public void DraggingOneAxisPreservesOtherAxesThroughRedo()
    {
        var editor = new EditorContext();
        var a = new Transform { Position = new(1, 2, 3) };
        var b = new Transform { Position = new(4, 5, 6) };
        var members = new MemberEditor { Peers = _ => [b], Selected = 2 };
        var field = ReflectionInspector.Members(typeof(Transform)).Single(m => m.Name == "Position");
        members.Draw(new FakeGui { EndGestures = true }, editor, a, field, custom: (ref object? value) =>
        {
            value = new System.Numerics.Vector3(9, 2, 3);
            return true;
        });
        Assert.Equal(new System.Numerics.Vector3(9, 5, 6), b.Position);
        editor.Undo.Undo();
        Assert.Equal(4, b.Position.X);
        editor.Undo.Redo();
        Assert.Equal(new System.Numerics.Vector3(9, 5, 6), b.Position);
    }

    public sealed class Dial { public float Speed { get; set; } public string Note { get; set; } = ""; }

    static InspectorMember Member(string name) => ReflectionInspector.Members(typeof(Dial)).Single(m => m.Name == name);

    [Fact]
    public void AnEdit_ReachesEverySelectedObject_AndUndoesInOneStep_ToEachOwnValue()
    {
        var editor = new EditorContext();
        var (a, b, c) = (new Dial { Speed = 1 }, new Dial { Speed = 2 }, new Dial { Speed = 3 });
        var members = new MemberEditor { Peers = o => ReferenceEquals(o, a) ? [b, c] : [], Selected = 3 };
        var gui = new FakeGui { NumberEdits = { ["≠ Speed###Speed"] = 7 }, EndGestures = true };   // (they differ before the edit, so the field is marked)
        members.Draw(gui, editor, a, Member(nameof(Dial.Speed)));
        Assert.Equal([7f, 7f, 7f], new[] { a.Speed, b.Speed, c.Speed });
        editor.Undo.Undo();
        Assert.Equal([1f, 2f, 3f], new[] { a.Speed, b.Speed, c.Speed });
        editor.Undo.Redo();
        Assert.Equal([7f, 7f, 7f], new[] { a.Speed, b.Speed, c.Speed });
    }

    [Fact]
    public void DifferingValues_AreMarked_AndEqualOnesAreNot()
    {
        var editor = new EditorContext();
        var (a, b) = (new Dial { Speed = 1 }, new Dial { Speed = 2 });
        var members = new MemberEditor { Peers = o => ReferenceEquals(o, a) ? [b] : [], Selected = 2 };
        var gui = new FakeGui();
        members.Draw(gui, editor, a, Member(nameof(Dial.Speed)));
        Assert.Contains("≠ Speed", gui.Drawn);
        b.Speed = 1;
        var same = new FakeGui();
        members.Draw(same, editor, a, Member(nameof(Dial.Speed)));
        Assert.Contains("Speed", same.Drawn);
        Assert.DoesNotContain("≠ Speed", same.Drawn);
    }

    [Fact]
    public void Peers_MatchTheEntityTransformAndComponentsByTypeAndPlace()
    {
        var editor = new EditorContext();
        var active = editor.Scenes.CreateEntity("Active");
        var other = editor.Scenes.CreateEntity("Other");
        var bare = editor.Scenes.CreateEntity("Bare");
        var first = active.Add<Collider>();
        var second = active.Add<Collider>();
        var otherFirst = other.Add<Collider>();
        var otherSecond = other.Add<Collider>();
        var others = new[] { other, bare };
        Assert.Equal(others, MultiEdit.Peers(active, others, active));
        Assert.Equal([other.Transform, bare.Transform], MultiEdit.Peers(active, others, active.Transform));
        Assert.Equal([otherFirst], MultiEdit.Peers(active, others, first));
        Assert.Equal([otherSecond], MultiEdit.Peers(active, others, second));       // the second collider matches the second, not the first
        Assert.Empty(MultiEdit.Peers(active, others, otherFirst));                    // only the active entity's own objects have peers
    }

    [Fact]
    public void TheInspector_ShowsAComponentOnlySomeSelectedObjectsHave()
    {
        var editor = new EditorContext();
        var active = editor.Scenes.CreateEntity("Active");
        var other = editor.Scenes.CreateEntity("Other");
        active.Add<Rigidbody>();
        var members = new MemberEditor { Peers = o => MultiEdit.Peers(active, [other], o), Selected = 2 };
        var gui = new FakeGui();
        EntityInspector.Draw(gui, editor, active, members);
        Assert.Contains(gui.Drawn, d => d.StartsWith("Rigidbody · on 1 of 2"));
    }
}
