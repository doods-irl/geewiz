using System.Reflection;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>An Inspector a test registers in place of the built-in Light one.</summary>
public static class TestLightInspector
{
    public static int Calls;

    [ComponentInspector(typeof(Light))]
    public static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members)
    {
        Calls++;
        gui.Text("My own light inspector");
    }
}

public static class FailingLightInspector
{
    [ComponentInspector(typeof(Light))]
    public static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members) => throw new InvalidOperationException("boom");
}

public static class WrongSignatureInspector
{
    [ComponentInspector(typeof(Light))]
    public static void Draw(Gui gui, Light light) { }

    [ComponentInspector(typeof(string))]
    public static void NotAComponent(Gui gui, IEditorContext editor, Light light, MemberEditor members) { }
}

/// <summary>
/// Inspectors are files: the editor's own are registered like anyone's, a project's takes over by naming the component, any built-in can be copied
/// into the project, and the right-click menu on a component's title does the rest.
/// </summary>
[Collection("Prefabs")]
public class ComponentInspectorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    readonly ExtensionHost _extensions;

    public ComponentInspectorTests()
    {
        _extensions = new ExtensionHost(_editor);
        _extensions.LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        _editor.Inspectors.Sources = new InspectorSources(_editor);
        var project = ProjectSession.Create("Inspectors", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(project, Path.Combine(_dir.Path, "cache"));
        Root = project;
        TestLightInspector.Calls = 0;
    }

    string Root { get; }

    void WriteInProject(string relative, string contents)
    {
        var file = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
    }

    public void Dispose() => _dir.Dispose();

    static ScanResult Scan(params Type[] types) => ExtensionScanner.Scan(types, new EditorContext());

    void Override(string origin, Type type)
    {
        foreach (var found in Scan(type).Inspectors)
            _editor.Inspectors.Register(new ComponentInspector(found.Component, found.Draw, origin, IsBuiltin: false, found.Method));
    }

    (Entity Entity, Light Light) Lit()
    {
        var entity = _editor.Scenes.CreateEntity("Lamp", null, e => e.Add(new Light { Intensity = 7 }));
        return (entity, entity.Get<Light>()!);
    }

    // ---------------------------------------------------------------- the registry

    [Fact]
    public void TheEditorsOwnInspectors_AreRegisteredByTheSameAttribute()
    {
        foreach (var type in new[] { typeof(MeshRenderer), typeof(Camera), typeof(Light), typeof(Rigidbody), typeof(Collider), typeof(Joint), typeof(Outline), typeof(SceneLink), typeof(Volume),
                     typeof(ReflectionProbe), typeof(AudioSource), typeof(ParticleSystem), typeof(Terrain), typeof(CharacterController), typeof(NavMeshSurface), typeof(NavAgent), typeof(Planner), typeof(Canvas), typeof(UIElement), typeof(UIButton) })
            Assert.True(_editor.Inspectors.FindBuiltin(type)?.IsBuiltin, type.Name);
        Assert.Null(_editor.Inspectors.FindBuiltin(typeof(AudioListener)));
        Assert.Null(_editor.Inspectors.FindOverride(typeof(Light)));
        Assert.Equal(typeof(UIElement), _editor.Inspectors.FindBuiltin(typeof(UIText))!.Component);   // a subclass uses its base's
        Assert.Equal(typeof(Canvas), _editor.Inspectors.FindBuiltin(typeof(Canvas))!.Component);
    }

    [Fact]
    public void AProjectsInspector_TakesTheBuiltinsPlace_AndGivesItBackWhenItGoes()
    {
        var (entity, light) = Lit();
        Override("Inspectors", typeof(TestLightInspector));

        var gui = new FakeGui();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        Assert.Contains("My own light inspector", gui.Drawn);
        Assert.DoesNotContain("Intensity", gui.Drawn);

        _editor.Inspectors.Unregister("Inspectors");   // the script was deleted or fails to compile
        var back = new FakeGui();
        EntityInspector.Draw(back, _editor, entity, new MemberEditor());
        Assert.DoesNotContain("My own light inspector", back.Drawn);
        Assert.Contains("Intensity", back.Drawn);
        _ = light;
    }

    [Fact]
    public void SwitchingToTheBuiltin_KeepsTheProjectsFileButShowsTheEditors()
    {
        var (entity, _) = Lit();
        Override("Inspectors", typeof(TestLightInspector));
        var changes = 0;
        _editor.Inspectors.Changed += () => changes++;

        _editor.Inspectors.SetUsesBuiltin(typeof(Light), true);
        Assert.True(_editor.Inspectors.UsesBuiltin(typeof(Light)));
        Assert.True(changes > 0);
        var gui = new FakeGui();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        Assert.DoesNotContain("My own light inspector", gui.Drawn);
        Assert.NotNull(_editor.Inspectors.FindOverride(typeof(Light)));   // still there

        _editor.Inspectors.SetUsesBuiltin(typeof(Light), false);
        var again = new FakeGui();
        EntityInspector.Draw(again, _editor, entity, new MemberEditor());
        Assert.Contains("My own light inspector", again.Drawn);
    }

    [Fact]
    public void AnInspectorThatThrows_IsReported_AndTheBuiltinDrawsInstead()
    {
        var (entity, _) = Lit();
        Override("Inspectors", typeof(FailingLightInspector));
        var gui = new FakeGui();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Error && c.Text.Contains("boom"));
        Assert.Contains("Intensity", gui.Drawn);   // the editor's own still shows
    }

    [Fact]
    public void ABadlyShapedMethod_IsReportedAndSkipped_WithoutHidingTheRest()
    {
        var scan = Scan(typeof(WrongSignatureInspector), typeof(TestLightInspector));
        Assert.Single(scan.Inspectors);
        Assert.Equal(2, scan.Errors.Count);
        Assert.Contains(scan.Errors, e => e.Contains("must be 'static void Name(Gui gui, IEditorContext editor, Light component, MemberEditor members)'"));
        Assert.Contains(scan.Errors, e => e.Contains("isn't a component type"));
    }

    [Fact]
    public void AScriptFolder_RegistersItsInspectors_AndTheyGoWhenItUnloads()
    {
        WriteInProject("Assets/Editor/Inspectors/MyLight.cs", """
            public static class MyLight
            {
                [ComponentInspector(typeof(Light))]
                public static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members) => gui.Text("Compiled in the project");
            }
            """);
        var result = ScriptCompilerTests.Compiler().Compile("Editor.Inspectors", [Path.Combine(Root, "Assets/Editor/Inspectors/MyLight.cs")]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));

        var loaded = _extensions.LoadScript("Editor.Inspectors", Path.Combine(Root, "Assets/Editor/Inspectors"), result.Image!, result.Pdb, replacing: null);
        Assert.Empty(loaded.Errors);
        var (entity, _) = Lit();
        var gui = new FakeGui();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        Assert.Contains("Compiled in the project", gui.Drawn);

        _extensions.Unload(loaded);
        var after = new FakeGui();
        EntityInspector.Draw(after, _editor, entity, new MemberEditor());
        Assert.DoesNotContain("Compiled in the project", after.Drawn);
        Assert.Contains("Intensity", after.Drawn);
    }

    // ---------------------------------------------------------------- copying the editor's own

    [Fact]
    public void CopyBuiltin_WritesTheEditorsInspectorIntoTheProject_WithAFingerprint()
    {
        var path = _editor.Inspectors.Sources!.CopyBuiltin(typeof(Light), out var problem);
        Assert.Null(problem);
        Assert.Equal(Path.Combine(Root, "Assets/Editor/Inspectors/LightInspector.cs"), path);
        var text = File.ReadAllText(path!);
        Assert.StartsWith("// geewiz-inspector: LightInspector ", text);
        Assert.Contains("[ComponentInspector(typeof(Light))]", text);
        Assert.Contains("public static class LightInspector", text);
        Assert.Contains("using Geewiz.Editor.Builtins;", text);

        Assert.Equal(path, _editor.Inspectors.Sources.FileFor(typeof(Light)));
        Assert.Equal(path, _editor.Inspectors.Sources.CopyBuiltin(typeof(Light), out _));   // again: the same file, nothing new
        Assert.Single(Directory.GetFiles(Path.Combine(Root, "Assets/Editor/Inspectors")));
        Assert.False(_editor.Inspectors.Sources.IsOutdated(typeof(Light)));
    }

    [Fact]
    public void EveryBuiltinInspector_CopiesIntoCodeThatCompilesAsAProjectScript()
    {
        var sources = _editor.Inspectors.Sources!;
        var types = new[] { typeof(MeshRenderer), typeof(Camera), typeof(Light), typeof(Rigidbody), typeof(Collider), typeof(Joint), typeof(Outline), typeof(SceneLink), typeof(Volume),
            typeof(ReflectionProbe), typeof(AudioSource), typeof(ParticleSystem), typeof(Terrain), typeof(CharacterController), typeof(UIElement), typeof(Canvas), typeof(AudioListener) };
        var files = types.Select(t => sources.CopyBuiltin(t, out var problem) ?? throw new InvalidOperationException($"{t.Name}: {problem}")).Distinct().ToList();

        var result = ScriptCompilerTests.Compiler().Compile("Copies", files);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == ScriptSeverity.Error).Select(d => $"{Path.GetFileName(d.File)}({d.Line}): {d.Message}")));

        // And each one registers for the type it was copied for.
        var assembly = Assembly.Load(result.Image!);
        var registered = ExtensionScanner.Scan(assembly, _editor).Inspectors.Select(i => i.Component).ToHashSet();
        foreach (var type in types) Assert.Contains(type, registered);
    }

    [Fact]
    public void ATypeWithoutABuiltin_GetsAStartingPoint_ThatCompiles()
    {
        var path = _editor.Inspectors.Sources!.CopyBuiltin(typeof(AudioListener), out _)!;
        Assert.Equal("AudioListenerInspector.cs", Path.GetFileName(path));
        Assert.Contains("members.DrawAll", File.ReadAllText(path));
        var result = ScriptCompilerTests.Compiler().Compile("New", [path]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
    }

    [Fact]
    public void WhenTheBuiltinChanges_ACopyIsNoticedAsOutdated_AndUpdatingKeepsTheOldOne()
    {
        var sources = _editor.Inspectors.Sources!;
        var path = sources.CopyBuiltin(typeof(Light), out _)!;
        var edited = File.ReadAllText(path).Replace("// geewiz-inspector: LightInspector ", "// geewiz-inspector: LightInspector 0000");   // as if made from an older version
        File.WriteAllText(path, edited + "\n// my own change\n");
        Assert.True(sources.IsOutdated(typeof(Light)));

        var updated = sources.UpdateCopy(typeof(Light), out var problem);
        Assert.Null(problem);
        Assert.Equal(path, updated);
        Assert.False(sources.IsOutdated(typeof(Light)));
        Assert.DoesNotContain("my own change", File.ReadAllText(path));
        Assert.Contains("my own change", File.ReadAllText(path + ".old"));
    }

    [Fact]
    public void WithoutAProject_ThereIsNowhereToCopyTo()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var sources = new InspectorSources(editor);
        Assert.Null(sources.CopyBuiltin(typeof(Light), out var problem));
        Assert.Contains("Open a project", problem);
        Assert.Null(sources.FileFor(typeof(Light)));
    }

    // ---------------------------------------------------------------- the menu on a component's title

    FakeGui Menu(params string[] click)
    {
        var gui = new FakeGui();
        gui.OpenContextMenus.Add("##componentMenu");
        foreach (var item in click) gui.Click.Add(item);
        return gui;
    }

    [Fact]
    public void TheMenu_OffersTheEditsAComponentNeeds()
    {
        var (entity, _) = Lit();
        var gui = Menu();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        foreach (var item in new[] { "Reset", "Remove Component", "Move Up", "Move Down", "Copy Component", "Paste Component Values", "Edit Inspector..." })
            Assert.Contains(item, gui.Drawn);
        Assert.DoesNotContain("Edit Script", gui.Drawn);
    }

    [Fact]
    public void Reset_PutsTheComponentBackToANewOnesValues_AndUndoes()
    {
        var (entity, light) = Lit();
        light.Color = new System.Numerics.Vector4(1, 0, 0, 1);
        EntityInspector.Draw(Menu("Reset"), _editor, entity, new MemberEditor());

        var reset = entity.Get<Light>()!;
        Assert.Equal(new Light().Intensity, reset.Intensity);
        Assert.Equal(new Light().Color, reset.Color);
        Assert.Same(reset.Entity, entity);
        _editor.Undo.Undo();
        Assert.Equal(7, entity.Get<Light>()!.Intensity);
    }

    [Fact]
    public void Reset_KeepsAComponentTurnedOffTurnedOff_AndItsPlaceInTheList()
    {
        var entity = _editor.Scenes.CreateEntity("Thing", null, e => { e.Add(new Light { Enabled = false }); e.Add(new Rigidbody()); });
        EntityInspector.Draw(Menu("Reset"), _editor, entity, new MemberEditor());
        Assert.False(entity.Components[0] is Light { Enabled: true });
        Assert.IsType<Light>(entity.Components[0]);
    }

    [Fact]
    public void Remove_TakesTheComponentAway_AndUndoes()
    {
        var (entity, _) = Lit();
        EntityInspector.Draw(Menu("Remove Component"), _editor, entity, new MemberEditor());
        Assert.Null(entity.Get<Light>());
        _editor.Undo.Undo();
        Assert.NotNull(entity.Get<Light>());
    }

    [Fact]
    public void MoveUpAndDown_ReorderTheComponents_AndUndo()
    {
        var entity = _editor.Scenes.CreateEntity("Thing", null, e => { e.Add(new Light()); e.Add(new Rigidbody()); e.Add(new Collider()); });
        EntityInspector.Draw(Menu("Move Down"), _editor, entity, new MemberEditor());
        Assert.Equal([typeof(Rigidbody), typeof(Light), typeof(Collider)], entity.Components.Select(c => c.GetType()).ToArray());
        _editor.Undo.Undo();
        Assert.Equal([typeof(Light), typeof(Rigidbody), typeof(Collider)], entity.Components.Select(c => c.GetType()).ToArray());
    }

    [Fact]
    public void TheFirstComponentCannotMoveUp_AndTheLastCannotMoveDown()
    {
        var entity = _editor.Scenes.CreateEntity("Thing", null, e => { e.Add(new Light()); e.Add(new Rigidbody()); });
        var gui = Menu("Move Up");
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        Assert.Equal([typeof(Rigidbody), typeof(Light)], entity.Components.Select(c => c.GetType()).ToArray());   // the second's Move Up worked; the first's was greyed out
    }

    [Fact]
    public void CopyAndPaste_CarryValuesToAnotherComponentOfTheSameKind_AsOneUndoStep()
    {
        var (from, source) = Lit();
        source.Range = 33;
        var (to, target) = Lit();
        EntityInspector.Draw(Menu("Copy Component"), _editor, from, new MemberEditor());

        EntityInspector.Draw(Menu("Paste Component Values"), _editor, to, new MemberEditor());
        Assert.Equal((7f, 33f), (target.Intensity, target.Range));
        _editor.Undo.Undo();
        Assert.Equal(new Light().Range, target.Range);
    }

    [Fact]
    public void Paste_IsOnlyOfferedForTheKindThatWasCopied()
    {
        var (lit, _) = Lit();
        EntityInspector.Draw(Menu("Copy Component"), _editor, lit, new MemberEditor());
        var other = _editor.Scenes.CreateEntity("Body", null, e => e.Add(new Rigidbody { Mass = 5 }));
        EntityInspector.Draw(Menu("Paste Component Values"), _editor, other, new MemberEditor());
        Assert.Equal(5, other.Get<Rigidbody>()!.Mass);   // nothing happened: a light's values don't go on a body
    }

    [Fact]
    public void EditInspector_MakesTheProjectCopy_AndOpensIt()
    {
        var opened = new List<string>();
        _editor.Project.OpenBuiltIn = (file, _, _) => opened.Add(file);
        var (entity, _) = Lit();
        EntityInspector.Draw(Menu("Edit Inspector..."), _editor, entity, new MemberEditor());
        var file = Path.Combine(Root, "Assets/Editor/Inspectors/LightInspector.cs");
        Assert.True(File.Exists(file));
        Assert.Equal([file], opened);

        EntityInspector.Draw(Menu("Edit Inspector..."), _editor, entity, new MemberEditor());   // it already exists: opened as it is
        Assert.Equal([file, file], opened);
    }

    [Fact]
    public void WhenAProjectInspectorExists_TheMenuOffersToSwitchBackAndForth()
    {
        var (entity, _) = Lit();
        Override("Inspectors", typeof(TestLightInspector));
        Assert.Contains("Use the Built-in Inspector", DrawnMenu(entity));
        EntityInspector.Draw(Menu("Use the Built-in Inspector"), _editor, entity, new MemberEditor());
        Assert.True(_editor.Inspectors.UsesBuiltin(typeof(Light)));
        Assert.Contains("Use the Project's Inspector", DrawnMenu(entity));
    }

    List<string> DrawnMenu(Entity entity)
    {
        var gui = Menu();
        EntityInspector.Draw(gui, _editor, entity, new MemberEditor());
        return gui.Drawn;
    }

    [Fact]
    public void ScriptsOfferEditScript_NotAnInspectorToCopy()
    {
        WriteInProject("Assets/Scripts/Spin.cs", "float speed = 1;\nvoid Update() { }\n");
        var entity = _editor.Scenes.CreateEntity("Thing", null, e => e.Add(new Spin()));
        var drawn = DrawnMenu(entity);
        Assert.Contains("Edit Script", drawn);
        Assert.DoesNotContain("Edit Inspector...", drawn);
        Assert.DoesNotContain("Create Inspector...", drawn);
    }
}
