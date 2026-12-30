using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>
/// ImGui tells widgets apart by their label within the same scope, so two with the same one (a section called "Auto Paint" and a
/// button called "Auto Paint") act as one: clicking the button just toggles the section. Every built-in Inspector must give each of its widgets its own ID.
/// </summary>
[Collection("Audio")] // the audio inspector reads global mixer settings
public class InspectorIdTests
{
    static IEnumerable<Component> Components() =>
    [
        new Terrain { Resolution = 65 },
        new MeshRenderer(), new Camera(), new Light(), new Light { Kind = LightType.Spot, Shadows = ShadowMode.Soft },
        new Rigidbody(), new Collider(), new Joint(), new Outline(), new SceneLink(), new Volume(), new ReflectionProbe(), new AudioSource { Clip = null },
        new AudioListener(), new ParticleSystem(), new LevelBlock(), new LevelBlockSurface(), new Breakable(), new Breakable { Pattern = BreakPattern.Bricks, Style = BreakStyle.WhereItIsHit, OwnInside = true }, new Explosive(), new SaveThis(), new SaveAction(), new Feedback(), new Feedback { Effects = [.. Enum.GetValues<FeedbackPreset>().SelectMany(FeedbackPresets.Make), new SpawnEffect(), new CallScriptEffect(), new PlayFeedbackEffect(), new WaitEffect(), new SoundEffect { Others = ["", ""] }] }, new Cloth(), new Cloth { UseModel = true, HoldPoints = [new(), new()] }, new SpringBones { Chains = [new() { Bone = "Hair" }, new() { Bone = "Tail" }] }, new Decal(), new Decal { ShineAmount = 1, Columns = 2, Lifetime = 3 }, new LineRenderer(), new TrailRenderer { Texture = "Assets/a.png", Picture = RibbonPicture.Tile }, new CharacterController(),
        new Canvas(), new UIPanel(), new UIText(), new UIButton(), new UISlider(), new UIToggle(), new UITextBox(), new UIDropdown(),
    ];

    [Fact]
    public void FieldsWithOneSuffix_AreStillTwoFields()
    {
        // The part before ## used to be dropped where labels stand on the left, so a slider's click also flipped a tick box with the same suffix.
        Assert.NotEqual(ImGuiGui.FieldId("Show Cracks##breakable"), ImGuiGui.FieldId("Pull Apart##breakable"));
        Assert.StartsWith("##", ImGuiGui.FieldId("Seed"));
    }

    [Fact]
    public void EveryBuiltInInspector_GivesItsWidgetsDistinctIds()
    {
        foreach (var component in Components())
        {
            var editor = new EditorContext();
            new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
            var parent = component is UIElement ? editor.Scenes.CreateEntity("Canvas", setup: e => e.Add(new Canvas())) : null;
            var entity = editor.Scenes.CreateEntity("Thing", parent, e => e.Add(component));
            editor.Selection.Select(entity);

            var gui = new FakeGui();
            (editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector")).OnGui(gui);

            var clashes = gui.ItemIds.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(clashes.Count == 0, $"{component.GetType().Name}'s Inspector draws more than one widget with the ID: {string.Join(", ", clashes)}");
        }
    }
}
