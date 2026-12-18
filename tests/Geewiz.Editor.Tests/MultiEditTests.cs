using Geewiz;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Xunit;

namespace Geewiz.Editor.Tests;

public class MultiEditTests
{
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
