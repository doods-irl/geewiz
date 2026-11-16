using System.Text.Json.Nodes;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Presets as files: a component's values in a <c>.preset</c>, the editor's own ready-made ones, and a project's replacing them by name.</summary>
[Collection("Prefabs")]
public class PresetTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();

    public PresetTests()
    {
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        Root = ProjectSession.Create("Presets", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(Root, Path.Combine(_dir.Path, "cache"));
        PresetLibrary.Refresh();
    }

    string Root { get; }

    public void Dispose() { PresetLibrary.Refresh(); _dir.Dispose(); }

    void WritePreset(string relative, string text)
    {
        var file = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        PresetLibrary.Refresh();
    }

    (Entity Entity, ParticleSystem System) Particles(Action<ParticleSystem>? setup = null)
    {
        var entity = _editor.Scenes.CreateEntity("Smoker", null, e => e.Add(new ParticleSystem()));
        var system = entity.Get<ParticleSystem>()!;
        setup?.Invoke(system);
        return (entity, system);
    }

    // ---------------------------------------------------------------- the format

    [Fact]
    public void ACapturedPreset_RoundTripsThroughItsText()
    {
        var light = new Light { Intensity = 4, Range = 12 };
        var preset = ComponentPreset.Capture(light, "Warm");
        Assert.Equal("Light", preset.Component);
        Assert.False(preset.Values.ContainsKey("enabled"));
        Assert.Equal(4f, preset.Values["intensity"]!.GetValue<float>());

        var read = ComponentPreset.Parse(preset.ToText(), "Warm", out var problem)!;
        Assert.Null(problem);
        Assert.Equal(("Light", "Warm"), (read.Component, read.Name));
        var target = (Light)read.Instantiate(new Light());
        Assert.Equal((4f, 12f), (target.Intensity, target.Range));
    }

    [Fact]
    public void APresetThatListsFewValues_ChangesOnlyThose_AndKeepsTheComponentOn_OrOff()
    {
        var preset = ComponentPreset.Parse("""{ "component": "Light", "values": { "intensity": 9 } }""", "Bright", out _)!;
        var current = new Light { Intensity = 1, Range = 33, Enabled = false };
        var applied = (Light)preset.Instantiate(current);
        Assert.Equal((9f, 33f, false), (applied.Intensity, applied.Range, applied.Enabled));
        Assert.NotSame(current, applied);
        Assert.Equal(1f, current.Intensity);   // the original is untouched until the swap
    }

    [Fact]
    public void AFileThatIsNotAPreset_IsRefusedWithAReason()
    {
        Assert.Null(ComponentPreset.Parse("{ \"values\": {} }", "x", out var missing));
        Assert.Contains("component", missing);
        Assert.Null(ComponentPreset.Parse("not json", "x", out var broken));
        Assert.NotNull(broken);
    }

    [Fact]
    public void SettingsTheComponentDoesntHave_AreNamed()
    {
        var preset = ComponentPreset.Parse("""{ "component": "Light", "values": { "intensity": 2, "warmth": 5 } }""", "Odd", out _)!;
        Assert.Equal(["warmth"], preset.Unknown(new Light()));
    }

    // ---------------------------------------------------------------- the editor's own

    [Fact]
    public void TheEditorsOwnPresets_AreTheParticleEffects_AsFiles()
    {
        var names = ComponentPreset.BuiltIn.Where(p => p.Component == "ParticleSystem").Select(p => p.Name).ToList();
        Assert.Equal(Enum.GetNames<ParticlePreset>(), names);
        var fire = ComponentPreset.BuiltIn.First(p => p.Name == "Fire");
        Assert.Equal(40f, fire.Values["rate"]!.GetValue<float>());
        Assert.False(fire.Values.ContainsKey("playOnAwake"));   // where it plays from is the object's business
        Assert.False(fire.Values.ContainsKey("space"));
    }

    [Fact]
    public void ApplyingABuiltInPreset_GivesTheSameSettingsAsTheCodeDoes()
    {
        foreach (var effect in Enum.GetValues<ParticlePreset>())
        {
            var byCode = new ParticleSystem();
            byCode.ApplyPreset(effect);
            var byFile = (ParticleSystem)ComponentPreset.BuiltIn.First(p => p.Name == effect.ToString()).Instantiate(new ParticleSystem());
            Assert.Equal(Json(byCode), Json(byFile));
        }
    }

    static string Json(Component c) => System.Text.Json.JsonSerializer.Serialize(c, c.GetType(), new System.Text.Json.JsonSerializerOptions { IncludeFields = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });

    // ---------------------------------------------------------------- the library

    [Fact]
    public void TheLibrary_ListsTheEditorsPresets_ForTheirComponentOnly()
    {
        Assert.Equal(Enum.GetNames<ParticlePreset>(), PresetLibrary.For(_editor, typeof(ParticleSystem)).Select(p => p.Name));
        Assert.All(PresetLibrary.For(_editor, typeof(ParticleSystem)), p => Assert.True(p.IsBuiltIn));
        Assert.Empty(PresetLibrary.For(_editor, typeof(Light)));
    }

    [Fact]
    public void AProjectPreset_ReplacesTheEditorsOfTheSameName_AndOthersAreAdded()
    {
        WritePreset("Assets/Presets/ParticleSystem/Fire.preset", """{ "component": "ParticleSystem", "values": { "rate": 999 } }""");
        WritePreset("Assets/Elsewhere/Campfire.preset", """{ "component": "ParticleSystem", "values": { "rate": 7 } }""");
        WritePreset("Assets/Presets/Light/Warm.preset", """{ "component": "Light", "values": { "intensity": 5 } }""");

        var presets = PresetLibrary.For(_editor, typeof(ParticleSystem));
        var fire = presets.Single(p => p.Name == "Fire");
        Assert.Equal("Assets/Presets/ParticleSystem/Fire.preset", fire.File);
        Assert.Equal(presets.Select(p => p.Name).Count(), presets.Select(p => p.Name).Distinct().Count());
        Assert.Equal("Campfire", presets[^1].Name);                              // added after the editor's
        Assert.Equal("Fire", presets[0].Name);                                    // and the replaced one keeps its place
        Assert.Equal(["Warm"], PresetLibrary.For(_editor, typeof(Light)).Select(p => p.Name));
    }

    [Fact]
    public void ABrokenPresetFile_IsSkipped_WithoutHidingTheRest()
    {
        WritePreset("Assets/Presets/Light/Bad.preset", "{ nope");
        WritePreset("Assets/Presets/Light/Good.preset", """{ "component": "Light", "values": { "range": 3 } }""");
        Assert.Equal(["Good"], PresetLibrary.For(_editor, typeof(Light)).Select(p => p.Name));
    }

    [Fact]
    public void Apply_ChangesTheComponent_KeepsItsPlace_AndUndoes()
    {
        var entity = _editor.Scenes.CreateEntity("Thing", null, e => { e.Add(new Rigidbody()); e.Add(new ParticleSystem { Rate = 5, Enabled = false }); e.Add(new Collider()); });
        var system = entity.Get<ParticleSystem>()!;
        PresetLibrary.Apply(_editor, entity, system, ComponentPreset.BuiltIn.First(p => p.Name == "Sparks"));

        Assert.IsType<ParticleSystem>(entity.Components[1]);
        var applied = (ParticleSystem)entity.Components[1];
        Assert.Equal(25f, applied.Rate);
        Assert.False(applied.Enabled);
        Assert.Same(entity, applied.Entity);

        _editor.Undo.Undo();
        Assert.Equal(5f, entity.Get<ParticleSystem>()!.Rate);
        Assert.Same(system, entity.Components[1]);
    }

    [Fact]
    public void Save_WritesAFileThatLoadsBackAndApplies_UnderAFreshNameEachTime()
    {
        var (_, source) = Particles(s => s.Rate = 77);
        var first = PresetLibrary.Save(_editor, source)!;
        var second = PresetLibrary.Save(_editor, source)!;
        Assert.Equal(Path.Combine(Root, "Assets/Presets/ParticleSystem/ParticleSystem.preset"), first);
        Assert.Equal(Path.Combine(Root, "Assets/Presets/ParticleSystem/ParticleSystem 2.preset"), second);

        var saved = PresetLibrary.For(_editor, typeof(ParticleSystem)).Single(p => p.Name == "ParticleSystem");
        var (entity, target) = Particles();
        PresetLibrary.Apply(_editor, entity, target, saved.Preset);
        Assert.Equal(77f, entity.Get<ParticleSystem>()!.Rate);
    }

    [Fact]
    public void CopyToAssets_UsesTheEditorsName_SoItReplacesIt_AndNeverOverwrites()
    {
        var fire = ComponentPreset.BuiltIn.First(p => p.Name == "Fire");
        var path = PresetLibrary.CopyToAssets(_editor, fire)!;
        Assert.Equal(Path.Combine(Root, "Assets/Presets/ParticleSystem/Fire.preset"), path);
        Assert.False(PresetLibrary.For(_editor, typeof(ParticleSystem)).Single(p => p.Name == "Fire").IsBuiltIn);

        File.WriteAllText(path, File.ReadAllText(path).Replace("40", "41"));   // the user's change
        Assert.Equal(path, PresetLibrary.CopyToAssets(_editor, fire));
        Assert.Contains("41", File.ReadAllText(path));
    }

    [Fact]
    public void ANewFireFromTheCreateMenu_FollowsTheProjectsFirePreset()
    {
        WritePreset("Assets/Presets/ParticleSystem/Fire.preset", """{ "component": "ParticleSystem", "values": { "rate": 123 } }""");
        var fire = SceneCommands.CreateParticles(_editor, ParticlePreset.Fire);
        Assert.Equal(123f, fire.Get<ParticleSystem>()!.Rate);
        var smoke = SceneCommands.CreateParticles(_editor, ParticlePreset.Smoke);
        Assert.Equal(12f, smoke.Get<ParticleSystem>()!.Rate);   // the editor's own
    }

    // ---------------------------------------------------------------- where they show

    [Fact]
    public void TheParticleInspectorsPresetList_IsTheLibrary_AndChoosingOneApplies()
    {
        WritePreset("Assets/Presets/ParticleSystem/Mine.preset", """{ "component": "ParticleSystem", "values": { "rate": 321 } }""");
        var (entity, _) = Particles();
        var gui = new FakeGui();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        var options = gui.DropdownOptions["Preset"];
        Assert.Equal("Choose a preset...", options[0]);
        Assert.Contains("Fire", options);
        Assert.Contains("Mine", options);

        var choose = new FakeGui();
        choose.DropdownChoice["Preset"] = options.ToList().IndexOf("Mine");
        EntityInspector.Draw(choose, _editor, entity, new MemberEditor());
        Assert.Equal(321f, entity.Get<ParticleSystem>()!.Rate);
    }

    FakeGui Menu(params string[] click)
    {
        var gui = new FakeGui();
        gui.OpenContextMenus.Add("##componentMenu");
        gui.OpenMenus.Add("Presets");
        foreach (var item in click) gui.Click.Add(item);
        return gui;
    }

    [Fact]
    public void TheComponentMenu_HasAPresetsSubmenu_ToApplyAndToSave()
    {
        WritePreset("Assets/Presets/ParticleSystem/Mine.preset", """{ "component": "ParticleSystem", "values": { "rate": 321 } }""");
        var (entity, _) = Particles();

        var look = Menu();
        EntityInspector.Draw(look, _editor, entity, new MemberEditor());
        Assert.Contains("Presets", look.Drawn);
        Assert.Contains("Fire", look.Drawn);
        Assert.Contains("Mine  (project)", look.Drawn);
        Assert.Contains("Save as Preset", look.Drawn);

        EntityInspector.Draw(Menu("Mine  (project)"), _editor, entity, new MemberEditor());
        Assert.Equal(321f, entity.Get<ParticleSystem>()!.Rate);

        EntityInspector.Draw(Menu("Save as Preset"), _editor, entity, new MemberEditor());
        Assert.True(File.Exists(Path.Combine(Root, "Assets/Presets/ParticleSystem/ParticleSystem.preset")));
        Assert.IsType<ProjectItem>(_editor.Selection.Active);
    }

    [Fact]
    public void AnyComponentCanBeSavedAsAPreset_ButScriptsDoNotOfferThem()
    {
        var entity = _editor.Scenes.CreateEntity("Lamp", null, e => e.Add(new Light { Intensity = 6 }));
        EntityInspector.Draw(Menu("Save as Preset"), _editor, entity, new MemberEditor());
        var saved = PresetLibrary.For(_editor, typeof(Light)).Single();
        Assert.Equal(6f, saved.Preset.Values["intensity"]!.GetValue<float>());

        var scripted = _editor.Scenes.CreateEntity("Spinner", null, e => e.Add(new Spin()));
        var gui = Menu();
        EntityInspector.Draw(gui, _editor, scripted, new MemberEditor());
        Assert.DoesNotContain("Presets", gui.Drawn);
    }

    [Fact]
    public void BuiltIn_ShowsThePresetsAndTheInspectorsAsFilesToCopy()
    {
        var preset = new BuiltInItem(BuiltInKind.Preset, "ParticleSystem/Fire");
        var gui = new FakeGui();
        gui.Click.Add("Copy to Assets to Edit");
        preset.OnInspectorGui(gui, _editor);
        Assert.Contains("Rate: 40", gui.Drawn.Select(d => d.Replace("  ", " ")));
        Assert.True(File.Exists(Path.Combine(Root, "Assets/Presets/ParticleSystem/Fire.preset")));

        _editor.Inspectors.Sources = new InspectorSources(_editor);
        var component = new BuiltInItem(BuiltInKind.Component, "Light");
        var click = new FakeGui();
        click.Click.Add("Copy Inspector to Assets to Edit");
        component.OnInspectorGui(click, _editor);
        Assert.True(File.Exists(Path.Combine(Root, "Assets/Editor/Inspectors/LightInspector.cs")));
    }
}
