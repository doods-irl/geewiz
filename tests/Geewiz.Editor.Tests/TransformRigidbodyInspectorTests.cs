using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Transform and Rigidbody Inspectors: resets, proportional scale, the orientation drawing, drag and mass.</summary>
public class TransformRigidbodyInspectorTests
{
    // ---------------------------------------------------------------- proportional scale

    [Fact]
    public void KeepProportions_MovesTheOtherAxesByTheSameFactor()
    {
        var before = new Vector3(1, 2, 3);
        Assert.Equal(new Vector3(2, 4, 6), TransformInspector.KeepProportions(before, new Vector3(2, 2, 3)));      // X doubled
        Assert.Equal(new Vector3(0.5f, 1, 1.5f), TransformInspector.KeepProportions(before, new Vector3(1, 1, 3)));  // Y halved
        Assert.Equal(new Vector3(3, 6, 9), TransformInspector.KeepProportions(before, new Vector3(1, 2, 9)));       // Z tripled
        Assert.Equal(before, TransformInspector.KeepProportions(before, before));                                   // nothing moved
    }

    [Fact]
    public void KeepProportions_FromAZeroAxis_SetsAllToTheNewValue()
    {
        Assert.Equal(new Vector3(2), TransformInspector.KeepProportions(new Vector3(0, 1, 1), new Vector3(2, 1, 1)));
    }

    // ---------------------------------------------------------------- drag and mass

    // ---------------------------------------------------------------- Transform inspector

    static (EditorContext Editor, Entity Entity) NewEntity(Action<Entity>? setup = null, Entity? parent = null)
    {
        var editor = new EditorContext();
        return (editor, editor.Scenes.CreateEntity("Thing", parent, setup));
    }

    [Fact]
    public void TransformInspector_ShowsThreeRows_AndNoDiagram()
    {
        var (editor, entity) = NewEntity();
        var gui = new FakeGui();
        TransformInspector.Draw(gui, editor, entity, new MemberEditor(), TransformSpaceView.Local);
        foreach (var row in new[] { "Position", "Rotation", "Scale", "Keep proportions" }) Assert.Contains(row, gui.Drawn);
        Assert.Empty(gui.Canvases);                                  // numbers and reset buttons only: no drawing in the way
        Assert.DoesNotContain(gui.Drawn, d => d.StartsWith("Faces ("));
    }

    [Fact]
    public void ResetButton_PutsPositionBack_AndUndoes()
    {
        var (editor, entity) = NewEntity();
        entity.Transform.Position = new Vector3(3, 4, 5);
        var gui = new FakeGui();
        gui.Click.Add("0");   // the Position and Rotation buttons are both "0"; rotation is already zero
        TransformInspector.Draw(gui, editor, entity, new MemberEditor(), TransformSpaceView.Local);
        Assert.Equal(Vector3.Zero, entity.Transform.Position);
        editor.Undo.Undo();
        Assert.Equal(new Vector3(3, 4, 5), entity.Transform.Position);
    }

    [Fact]
    public void ScaleResetButton_GoesToOne()
    {
        var (editor, entity) = NewEntity();
        entity.Transform.Scale = new Vector3(2, 3, 4);
        var gui = new FakeGui();
        gui.Click.Add("1");
        TransformInspector.Draw(gui, editor, entity, new MemberEditor(), TransformSpaceView.Local);
        Assert.Equal(Vector3.One, entity.Transform.Scale);
    }

    [Fact]
    public void ResetAll_IsOneUndoStep()
    {
        var (editor, entity) = NewEntity();
        entity.Transform.Position = new Vector3(1, 2, 3);
        entity.Transform.Rotation = new Vector3(10, 20, 30);
        entity.Transform.Scale = new Vector3(2, 2, 2);
        var gui = new FakeGui();
        gui.Click.Add("Reset All");
        TransformInspector.Draw(gui, editor, entity, new MemberEditor(), TransformSpaceView.Local);
        Assert.Equal((Vector3.Zero, Vector3.Zero, Vector3.One), (entity.Transform.Position, entity.Transform.Rotation, entity.Transform.Scale));
        editor.Undo.Undo();
        Assert.Equal((new Vector3(1, 2, 3), new Vector3(10, 20, 30), new Vector3(2, 2, 2)), (entity.Transform.Position, entity.Transform.Rotation, entity.Transform.Scale));
    }

    [Fact]
    public void GlobalView_ResetsInWorldSpace()
    {
        var editor = new EditorContext();
        var parent = editor.Scenes.CreateEntity("Parent");
        parent.Transform.Position = new Vector3(10, 0, 0);
        var child = editor.Scenes.CreateEntity("Child", parent);
        child.Transform.Position = new Vector3(1, 0, 0);   // local; world (11, 0, 0)
        var gui = new FakeGui();
        gui.Click.Add("0");
        TransformInspector.Draw(gui, editor, child, new MemberEditor(), TransformSpaceView.Global);
        Assert.Equal(Vector3.Zero, child.Transform.WorldPosition());
        Assert.Equal(new Vector3(-10, 0, 0), child.Transform.Position);
    }

    [Fact]
    public void ChildShowsItsParent_AndSelectParentSelectsIt()
    {
        var editor = new EditorContext();
        var parent = editor.Scenes.CreateEntity("Rig");
        var child = editor.Scenes.CreateEntity("Wheel", parent);
        var gui = new FakeGui();
        gui.Click.Add("Select Parent");
        TransformInspector.Draw(gui, editor, child, new MemberEditor(), TransformSpaceView.Local);
        Assert.Contains("Inside Rig", gui.Drawn);
        Assert.Same(parent, editor.Selection.Active);

        var none = new FakeGui();
        TransformInspector.Draw(none, editor, parent, new MemberEditor(), TransformSpaceView.Local);
        Assert.DoesNotContain("Select Parent", none.Drawn);
    }

    [Fact]
    public void TheEntityInspector_UsesTheTransformInspector()
    {
        var (editor, entity) = NewEntity();
        var gui = new FakeGui();
        EntityInspector.Draw(gui, editor, entity, new MemberEditor());
        Assert.Contains("Keep proportions", gui.Drawn);
        Assert.Contains("Reset All", gui.Drawn);
    }

    // ---------------------------------------------------------------- Rigidbody inspector

    [Fact]
    public void Rigidbody_DynamicShowsItsSettings_AndNothingElse()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Collider()); e.Add(new Rigidbody { Mass = 70 }); });
        var gui = new FakeGui();
        RigidbodyInspector.Draw(gui, editor, entity.Get<Rigidbody>()!, new MemberEditor());
        Assert.Equal(["By physics", "By you"], gui.SegmentOptions["Moves"]);
        foreach (var field in new[] { "Use Gravity", "Mass", "Drag", "Angular Drag", "Freeze Rotation" }) Assert.Contains(field, gui.Drawn);
        Assert.Empty(gui.Canvases);
        Assert.DoesNotContain(gui.Drawn, d => d.Contains("kg:") || d.Contains("halves every"));
        Assert.Empty(gui.Meters);                                       // nothing is moving while editing
        Assert.Empty(gui.Callouts);                                     // it has a collider
    }

    [Fact]
    public void Rigidbody_KinematicHidesWhatDoesntApply()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Collider()); e.Add(new Rigidbody { IsKinematic = true }); });
        var gui = new FakeGui();
        RigidbodyInspector.Draw(gui, editor, entity.Get<Rigidbody>()!, new MemberEditor());
        Assert.DoesNotContain("Mass", gui.Drawn);
        Assert.DoesNotContain("Drag", gui.Drawn);
        Assert.Empty(gui.Callouts);
    }

    [Fact]
    public void Rigidbody_MovesIsASegmentedChoiceThatEditsKinematic()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Collider()); e.Add(new Rigidbody()); });
        var body = entity.Get<Rigidbody>()!;
        var gui = new FakeGui();
        gui.Segments["Moves"] = 1;
        RigidbodyInspector.Draw(gui, editor, body, new MemberEditor());
        Assert.True(body.IsKinematic);
    }

    [Fact]
    public void Rigidbody_WithoutAColliderWarns_AndMasslessBodiesToo()
    {
        var (editor, entity) = NewEntity(e => e.Add(new Rigidbody { Mass = 0 }));
        var gui = new FakeGui();
        RigidbodyInspector.Draw(gui, editor, entity.Get<Rigidbody>()!, new MemberEditor());
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("Collider"));
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("no mass"));
    }

    [Fact]
    public void Rigidbody_ShowsLiveSpeedWhilePlaying()
    {
        var (editor, entity) = NewEntity(e => { e.Add(new Collider()); e.Add(new Rigidbody()); });
        editor.PlayMode.Play();
        try
        {
            var body = editor.Scenes.Active.All().Single(e => e.Name == "Thing").Get<Rigidbody>()!;
            var gui = new FakeGui();
            RigidbodyInspector.Draw(gui, editor, body, new MemberEditor());
            Assert.Contains(gui.Meters, m => m.StartsWith("Speed:"));
            Assert.Contains(gui.Meters, m => m.StartsWith("Spin:"));
        }
        finally { editor.PlayMode.Stop(); }
    }
}
