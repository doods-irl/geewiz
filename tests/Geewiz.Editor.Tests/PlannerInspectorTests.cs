using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Projects;

namespace Geewiz.Editor.Tests;

/// <summary>The Planner's Inspector, the .htn file type in the project panel, and the Planner in the Add Component menu.</summary>
[Collection("Prefabs")] // HtnDomains.ProjectRoot is shared
public sealed class PlannerInspectorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    readonly string _root;
    readonly List<string> _opened = [];

    public PlannerInspectorTests()
    {
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        _root = ProjectSession.Create("AI", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
        _editor.Project.OpenBuiltIn = (file, _, _) => _opened.Add(file);
        HtnDomains.ProjectRoot = _root;
        HtnDomains.Clear();
    }

    public void Dispose()
    {
        HtnDomains.ProjectRoot = null;
        HtnDomains.Clear();
        _dir.Dispose();
    }

    Planner Select(string? domain, string? goal = null)
    {
        var entity = _editor.Scenes.CreateEntity("Guard", null, e => e.Add(new Planner { Domain = domain, Goal = goal }));
        _editor.Selection.Select(entity);
        return entity.Get<Planner>()!;
    }

    void WriteDomain(string relative, string text)
    {
        var file = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        HtnDomains.Clear();
    }

    FakeGui Draw(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void ThePlannerIsOfferedAndHasItsOwnInspector()
    {
        Assert.Contains(typeof(Planner), EntityInspector.ComponentTypes);
        Assert.True(_editor.Inspectors.FindBuiltin(typeof(Planner))?.IsBuiltin);
        Assert.Equal("AI", Icons.For("Assets/AI/Guard.htn").Badge);
        Assert.True(new ProjectItem("Assets/AI/Guard.htn").IsText);
    }

    [Fact]
    public void AValidDomain_ShowsWhatItHolds_AndOffersItsTasksAsGoals()
    {
        WriteDomain("Assets/AI/Guard.htn", HtnDomainTests.Guard);
        var planner = Select("Assets/AI/Guard.htn");
        var gui = Draw();

        var slot = gui.Slots["Domain"];
        Assert.Equal("Guard.htn", slot.Name);
        Assert.Contains("2 tasks", slot.Options.Detail);
        Assert.Contains("facts", slot.Options.Detail);
        Assert.Equal(["The domain's goal (BeGuard)", "BeGuard", "Engage"], gui.DropdownOptions["Goal"]);
        Assert.Contains(gui.Drawn, d => d == "Edit Domain");

        gui = Draw(g => g.DropdownChoice["Goal"] = 2);
        Assert.Equal("Engage", planner.Goal);
        _editor.Undo.Undo();
        Assert.Null(planner.Goal);
    }

    [Fact]
    public void MistakesInTheFile_AreListedWithTheirLines_AndTheSlotSaysSo()
    {
        WriteDomain("Assets/AI/Bad.htn", "fact a = 1\ntask T\n  method M when nope\n    Do\n");
        Select("Assets/AI/Bad.htn");
        var gui = Draw();

        Assert.Contains("mistake", gui.Slots["Domain"].Options.Detail);
        Assert.Contains(gui.Drawn, d => d.StartsWith("Bad.htn, line 3: ") && d.Contains("Unknown name \"nope\""));
        Assert.DoesNotContain("Goal", gui.DropdownOptions.Keys); // nothing to choose from until the file is right
    }

    [Fact]
    public void ChoosingADomain_IsUndoable_AndAMissingFileIsFlagged()
    {
        WriteDomain("Assets/AI/Guard.htn", HtnDomainTests.Guard);
        var planner = Select(null);
        Draw(g => g.SlotResults["Domain"] = new SlotResult(Chosen: "Assets/AI/Guard.htn"));
        Assert.Equal("Assets/AI/Guard.htn", planner.Domain);
        _editor.Undo.Undo();
        Assert.Null(planner.Domain);

        planner.Domain = "Assets/AI/Gone.htn";
        var gui = Draw();
        Assert.Equal("There's no file there.", gui.Slots["Domain"].Options.Detail);
        Assert.Equal(TextTone.Error, gui.Slots["Domain"].Options.DetailTone);
    }

    [Fact]
    public void NewDomain_MakesAValidFile_AssignsIt_AndOpensIt()
    {
        var planner = Select(null);
        Draw(g => g.Click.Add("New Domain"));

        Assert.Equal("Assets/AI/New Domain.htn", planner.Domain);
        var file = Path.Combine(_root, planner.Domain!);
        Assert.True(File.Exists(file));
        Assert.Equal([file], _opened);
        var domain = HtnDomains.Find(planner.Domain)!;
        Assert.True(domain.IsValid, string.Join("\n", domain.Diagnostics));
        Assert.Equal("New_Domain", domain.Name);
    }

    [Fact]
    public void TheFileIsAProjectItem_WithAnAIIcon_AndTheCreateMenu()
    {
        Assert.True(HtnDomains.IsDomain("Assets/AI/Guard.HTN"));
        WriteDomain("Assets/AI/A.htn", HtnDomain.Template);
        WriteDomain("Assets/Other/B.htn", HtnDomain.Template);
        File.WriteAllText(Path.Combine(_root, "Assets/Other/C.txt"), "x");
        Assert.Equal(["Assets/AI/A.htn", "Assets/Other/B.htn"], HtnDomains.Available());
        Assert.Equal(["Assets/AI/A.htn", "Assets/Other/B.htn"], AssetSlots.Files(_editor, HtnDomains.IsDomain).Select(i => i.Value));
    }
}
