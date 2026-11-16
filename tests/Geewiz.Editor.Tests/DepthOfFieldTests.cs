using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Depth of field: the volume effect, its blending, and what it asks of the renderer.</summary>
public class DepthOfFieldTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static Volume AddVolume(Scene scene, Action<Volume> setup, Vector3 position = default)
    {
        var entity = new Entity { Name = "Volume" };
        entity.Transform.Position = position;
        var volume = new Volume();
        setup(volume);
        entity.Add(volume);
        scene.Attach(entity, null);
        return volume;
    }

    [Fact]
    public void IsOffByDefault_AndNeedsThePostPassWhenOn()
    {
        Assert.False(new DepthOfFieldOverride().Active);
        var off = new Scene();
        AddVolume(off, v => v.DepthOfField.BlurSize = 0.05f); // not active: ignored
        Assert.True(PostSettings.Blend(off, Vector3.Zero).IsNeutral);

        var on = new Scene();
        AddVolume(on, v => v.DepthOfField.Active = true);
        var settings = PostSettings.Blend(on, Vector3.Zero);
        Assert.False(settings.IsNeutral);
        Assert.Equal((10f, 2f, 0.02f), (settings.FocusDistance, settings.FocusRange, settings.BlurSize));

        var none = new Scene();
        AddVolume(none, v => (v.DepthOfField.Active, v.DepthOfField.BlurSize) = (true, 0));
        Assert.True(PostSettings.Blend(none, Vector3.Zero).IsNeutral); // no blur: nothing to do
    }

    [Fact]
    public void Settings_AreBlended_AndClamped()
    {
        var scene = new Scene();
        AddVolume(scene, v => (v.DepthOfField.Active, v.DepthOfField.FocusDistance, v.DepthOfField.FocusRange, v.DepthOfField.BlurSize) = (true, 25f, 4f, 0.04f));
        var s = PostSettings.Blend(scene, Vector3.Zero);
        Assert.Equal((25f, 4f, 0.04f), (s.FocusDistance, s.FocusRange, s.BlurSize));

        var wild = new Scene();
        AddVolume(wild, v => (v.DepthOfField.Active, v.DepthOfField.FocusDistance, v.DepthOfField.FocusRange, v.DepthOfField.BlurSize) = (true, -5f, -1f, 9f));
        var c = PostSettings.Blend(wild, Vector3.Zero);
        Assert.Equal(0.1f, c.FocusDistance, 3); // never zero: the blur is worked out relative to it
        Assert.Equal(0f, c.FocusRange);
        Assert.Equal(0.2f, c.BlurSize);

        var local = new Scene();
        AddVolume(local, v =>
        {
            (v.IsGlobal, v.Size, v.BlendDistance) = (false, new Vector3(10, 10, 10), 4);
            (v.DepthOfField.Active, v.DepthOfField.BlurSize) = (true, 0.04f);
        }, new Vector3(20, 0, 0));
        Assert.Equal(0.02f, PostSettings.Blend(local, new Vector3(27, 0, 0)).BlurSize, 4); // half way through the fade
    }

    [Fact]
    public void Volumes_SaveAndLoad_TheirFocus()
    {
        var scene = new Scene { Name = "Focus" };
        AddVolume(scene, v => (v.DepthOfField.Active, v.DepthOfField.FocusDistance, v.DepthOfField.FocusRange, v.DepthOfField.BlurSize) = (true, 7f, 0.5f, 0.03f));
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Volume>()!.DepthOfField;
        Assert.True(loaded.Active);
        Assert.Equal((7f, 0.5f, 0.03f), (loaded.FocusDistance, loaded.FocusRange, loaded.BlurSize));
    }

    [Fact]
    public void ScriptsCanPullFocus_ByChangingTheVolume()
    {
        var scene = new Scene();
        var volume = AddVolume(scene, v => (v.DepthOfField.Active, v.DepthOfField.FocusDistance) = (true, 3f));
        Assert.Equal(3f, PostSettings.Blend(scene, Vector3.Zero).FocusDistance);
        volume.DepthOfField.FocusDistance = 12;
        Assert.Equal(12f, PostSettings.Blend(scene, Vector3.Zero).FocusDistance);
    }

    [Fact]
    public void TheRenderer_HandsTheFocusToTheGpu()
    {
        var scene = new Scene { Name = "Blur" };
        var cube = new Entity { Name = "Cube" };
        cube.Add(new MeshRenderer());
        scene.Attach(cube, null);
        AddVolume(scene, v => (v.DepthOfField.Active, v.DepthOfField.FocusDistance, v.DepthOfField.BlurSize) = (true, 9f, 0.03f));
        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));
        Assert.NotNull(context.Post);
        Assert.Equal((9f, 0.03f), (context.Post!.FocusDistance, context.Post.BlurSize));
        Assert.True(context.PostView.Hdr);
    }

    [Fact]
    public void Inspector_OffersDepthOfField_WithItsSettings_Undoably()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(InspectorPanel).Assembly, "Standard");
        var entity = SceneCommands.CreateVolume(editor, global: true);
        var volume = entity.Get<Volume>()!;
        editor.Selection.Select(entity);
        var inspector = editor.Panels.Open("geewiz.inspector");
        var gui = new FakeGui();
        inspector.OnGui(gui);
        Assert.Contains("Depth Of Field", gui.Drawn);

        inspector.OnGui(new FakeGui { ToggleSection = { "Depth Of Field" } });
        Assert.True(volume.DepthOfField.Active);
        var open = new FakeGui();
        inspector.OnGui(open);
        var names = open.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "FocusDistance", "FocusRange", "BlurSize" }) Assert.Contains(field, names);
        editor.Undo.Undo();
        Assert.False(volume.DepthOfField.Active);
    }
}
