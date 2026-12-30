using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")]
public class ComponentWorkflowTests
{
    [Fact]
    public void UndoAndRedoNeverLeaveDetachedInspectorTargets()
    {
        var editor = new EditorContext();
        var a = editor.Scenes.CreateEntity("A");
        var b = editor.Scenes.CreateEntity("B");
        editor.Undo.Undo();
        Assert.Null(editor.Selection.Active);
        editor.Undo.Redo();
        editor.Selection.Select(new[] { a, b });
        editor.Scenes.Delete([b]);
        Assert.Same(a, editor.Selection.Active);
        editor.Undo.Undo();
        editor.Selection.Select(b);
        editor.Undo.Redo();
        Assert.Null(editor.Selection.Active);
        editor.Scenes.Duplicate([a]);
        editor.Undo.Undo();
        Assert.Null(editor.Selection.Active);
    }

    [Fact]
    public void DuplicatePointsEveryKindOfReferenceAtTheCopies()
    {
        var editor = new EditorContext();
        var group = editor.Scenes.CreateEntity("Group");
        var eye = editor.Scenes.CreateEntity("Eye", group);
        var outside = editor.Scenes.CreateEntity("Outside");
        var user = editor.Scenes.CreateEntity("User", group);
        eye.Add(new Camera());
        user.Add(new UIImage { View = eye });
        user.Add(new UIMap { Target = eye });
        user.Add(new CameraRig { TargetId = eye.Id });
        user.Add(new IKRig { LookTargetId = eye.Id, LeftHandTargetId = outside.Id });
        var copy = editor.Scenes.Duplicate([group]).Single();
        var (seen, by) = (copy.Children.Single(c => c.Name == "Eye").Id, copy.Children.Single(c => c.Name == "User"));
        Assert.NotEqual(eye.Id, seen);
        Assert.Equal([seen, seen, seen, seen, outside.Id],
            new[] { by.Get<UIImage>()!.ViewId, by.Get<UIMap>()!.TargetId, by.Get<CameraRig>()!.TargetId, by.Get<IKRig>()!.LookTargetId, by.Get<IKRig>()!.LeftHandTargetId }.Select(i => i!.Value));
    }

    [Fact]
    public void DuplicateRemapsInternalJointsOnly()
    {
        var editor = new EditorContext();
        var a = editor.Scenes.CreateEntity("Body");
        var b = editor.Scenes.CreateEntity("Anchor");
        var external = editor.Scenes.CreateEntity("External");
        var child = editor.Scenes.CreateEntity("Wheel", a);
        child.Add<Joint>().ConnectedBody = b;
        child.Add<Joint>().ConnectedBody = external;
        var copies = editor.Scenes.Duplicate([a, b]);
        var joints = copies[0].Children.Single().Components.OfType<Joint>().ToArray();
        Assert.Same(copies[1], joints[0].ConnectedBody);
        Assert.Same(external, joints[1].ConnectedBody);
        editor.Undo.Undo();
        editor.Undo.Redo();
        Assert.Same(copies[1], joints[0].ConnectedBody);
        Assert.Same(b, child.Get<Joint>()!.ConnectedBody);
        Assert.False(editor.Scenes.SetParent([a], new Scene().Create("Elsewhere")));
        Assert.Same(editor.Scenes.Active, a.Scene);
    }

    [Fact]
    public void SettingsTemplateAndInspectorProvideUsableControls()
    {
        var editor = new EditorContext();
        var canvas = SettingsMenuTemplate.Create(editor);
        Assert.All(canvas.Children.Select(e => e.Get<UIMenu>()!).Where(m => !m.StartVisible),
            menu => Assert.Equal("Settings", menu.BackMenu));
        var owner = editor.Scenes.CreateEntity("Volume");
        var binding = owner.Add<UISettingBinding>();
        UISettingInspector.Draw(new FakeGui { Click = { "Add Slider" } }, editor, binding, new MemberEditor());
        var slider = owner.Get<UISlider>()!;
        Assert.NotNull(slider);
        binding.Setting = GameSetting.ShadowCascades;
        UISettingInspector.Draw(new FakeGui { Click = { "Use full range" } }, editor, binding, new MemberEditor());
        Assert.Equal((1f, 4f), (slider.Min, slider.Max));
        editor.Undo.Undo();
        Assert.Equal((0f, 1f), (slider.Min, slider.Max));
    }

    [Fact]
    public void JointSetupAddsMissingPartsWithOneUndo()
    {
        var editor = new EditorContext();
        var owner = editor.Scenes.CreateEntity("Door");
        var joint = owner.Add<Joint>();
        JointInspector.Draw(new FakeGui { Click = { "Add missing physics components" } }, editor, joint, new MemberEditor());
        Assert.NotNull(owner.Get<Collider>());
        Assert.NotNull(owner.Get<Rigidbody>());
        editor.Undo.Undo();
        Assert.Same(joint, Assert.Single(owner.Components));
        editor.Undo.Redo();
        Assert.True(EntityInspector.AddByName(editor, owner, "Joint"));
        Assert.True(EntityInspector.AddByName(editor, owner, "SphereCollider"));
        Assert.False(EntityInspector.AddByName(editor, owner, "Rigidbody"));
        var copy = SceneFile.Copy(editor.Scenes.Active).Find(owner.Id)!;
        Assert.Equal(2, copy.Components.OfType<Joint>().Count());
        Assert.Equal(ColliderShape.Sphere, copy.Components.OfType<Collider>().Last().Shape);
    }

    [Fact]
    public void DisabledBindingsAndMenusCannotTakeControl()
    {
        var scene = new Scene();
        var first = scene.Create("Off");
        first.Add(new UIMenu { Enabled = false, Id = "Off", StartVisible = true });
        var second = scene.Create("On");
        second.Add(new UIMenu { Id = "On" });
        UIMenu.Start(scene);
        Assert.True(second.Active);
        Assert.False(UIMenu.Show(scene, "Off"));
        var slider = second.Add<UISlider>();
        var binding = second.Add<UISettingBinding>();
        binding.Setting = GameSetting.ShadowCascades;
        int saved = GraphicsSettings.Current.ShadowCascades;
        try
        {
            GraphicsSettings.Current.ShadowCascades = 2;
            binding.Enabled = false;
            slider.Value = 4;
            binding.Apply();
            Assert.Equal(2, GraphicsSettings.Current.ShadowCascades);
            binding.Enabled = true;
            binding.Sync();
            slider.Value = 3.2f;
            binding.Sync();
            Assert.Equal(3, GraphicsSettings.Current.ShadowCascades);
            Assert.Equal(3f, slider.Value);
        }
        finally { GraphicsSettings.Current.ShadowCascades = saved; }
    }

    [Fact]
    public void SearchAddsComponentAndClearsFilter()
    {
        var editor = new EditorContext();
        var owner = editor.Scenes.CreateEntity("Player");
        var gui = new FakeGui { Searches = { ["##componentSearch"] = "network transform" }, Click = { "Add NetworkTransform" } };
        var members = new MemberEditor();
        EntityInspector.Draw(gui, editor, owner, members);
        Assert.NotNull(owner.Get<NetworkTransform>());
        editor.Undo.Undo();
        Assert.Empty(owner.Components);
        var next = new FakeGui { Click = { "Add NetworkTransform" } };
        EntityInspector.Draw(next, editor, owner, members);
        Assert.Empty(owner.Components);
    }

    [Fact]
    public void ComponentCannotBeSharedOrRemovedFromTheWrongOwner()
    {
        var editor = new EditorContext();
        var a = editor.Scenes.CreateEntity("A");
        var b = editor.Scenes.CreateEntity("B");
        var shape = a.Add<Collider>();
        Assert.Throws<InvalidOperationException>(() => b.Add(shape));
        editor.Scenes.RemoveComponent(b, shape);
        editor.Undo.Undo();
        Assert.Null(b.Scene);
        Assert.Same(a, shape.Entity);
    }

    [Fact]
    public void RedoAfterTierChangeTargetsTheLiveComponent()
    {
        var editor = new EditorContext();
        var owner = editor.Scenes.CreateEntity("Object");
        var source = owner.Add<Light>();
        Assert.True(ComponentTierBar.Draw(new FakeGui { DropdownChoice = { [""] = 1 } }, editor, owner, source));
        var converted = owner.Components.Single();
        EntityInspector.SetEnabled(editor, converted, false, "Converted");
        editor.Undo.Undo();
        editor.Undo.Undo();
        editor.Undo.Redo();
        editor.Undo.Redo();
        Assert.False(owner.Components.Single().Enabled);
    }
}
