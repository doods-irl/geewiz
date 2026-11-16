using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>"What uses this?" and "what is never used?", answered from the project's own files.</summary>
[Collection("Prefabs")]
public class AssetUsageTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    readonly string _root;

    public AssetUsageTests()
    {
        _root = ProjectSession.Create("Usage", _dir.Path, asArchive: false);
        _editor.Project.Session = ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");

        Write("Assets/Textures/Used.png", "png");
        Write("Assets/Textures/Unused.png", "png");
        Write("Assets/Sounds/Hum.wav", "wav");
        Write("Assets/Sounds/Boom.wav", "wav");
        Write("Assets/Models/Rock.fbx", "fbx");
        Write("Assets/Editor/Tool.png", "png");
        Write("Assets/Scenes/Main.scene", """
            { "entities": [ { "components": [
              { "type": "MeshRenderer", "texture": "Assets/Textures/Used.png" },
              { "type": "Script", "script": "Spinner" },
              { "type": "SceneLink", "target": "Level", "via": "Loading" } ] },
              { "components": [ { "type": "MeshRenderer", "texture": "Assets/Textures/Used.png" } ] } ] }
            """);
        Write("Assets/Scenes/Level.scene", "{ }");
        Write("Assets/Scenes/Loading.scene", "{ }");
        Write("Assets/Scenes/Orphan.scene", "{ }");
        Write("Assets/Scripts/Spinner.cs", "float speed = 1;");
        Write("Assets/Scripts/Idle.cs", "float time;");
        Write("Assets/Scripts/Sounds.cs", "void Start() { Audio.PlayOneShot(\"Assets/Sounds/Hum.wav\"); Game.LoadScene(\"Orphan\"); var b = \"Boom.wav\"; }");
        AssetUsage.Refresh();
    }

    public void Dispose() { AssetUsage.Refresh(); _dir.Dispose(); }

    void Write(string relative, string text)
    {
        var file = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    [Fact]
    public void AnImage_IsUsedByTheFilesThatNameItsPath_WithCounts()
    {
        var uses = AssetUsage.UsedBy(_root, "Assets/Textures/Used.png");
        Assert.Equal([new AssetUsage.Use("Assets/Scenes/Main.scene", 2)], uses);
        Assert.Empty(AssetUsage.UsedBy(_root, "Assets/Textures/Unused.png"));
    }

    [Fact]
    public void ACodeFile_CountsWhetherItWritesThePathOrJustTheFileName()
    {
        Assert.Equal(["Assets/Scripts/Sounds.cs"], AssetUsage.UsedBy(_root, "Assets/Sounds/Hum.wav").Select(u => u.File));
        Assert.Equal(["Assets/Scripts/Sounds.cs"], AssetUsage.UsedBy(_root, "Assets/Sounds/Boom.wav").Select(u => u.File));
    }

    [Fact]
    public void AScene_IsUsedByNameFromSceneLinksAndLoadSceneCalls()
    {
        Assert.Equal(["Assets/Scenes/Main.scene"], AssetUsage.UsedBy(_root, "Assets/Scenes/Level.scene").Select(u => u.File));   // target
        Assert.Equal(["Assets/Scenes/Main.scene"], AssetUsage.UsedBy(_root, "Assets/Scenes/Loading.scene").Select(u => u.File));   // via
        Assert.Equal(["Assets/Scripts/Sounds.cs"], AssetUsage.UsedBy(_root, "Assets/Scenes/Orphan.scene").Select(u => u.File));   // Game.LoadScene("Orphan")
    }

    [Fact]
    public void AScript_IsUsedByTheScenesThatAddIt()
    {
        Assert.Equal(["Assets/Scenes/Main.scene"], AssetUsage.UsedBy(_root, "Assets/Scripts/Spinner.cs").Select(u => u.File));
        Assert.Empty(AssetUsage.UsedBy(_root, "Assets/Scripts/Idle.cs"));
    }

    [Fact]
    public void AFilesOwnTextDoesNotCountAsAUse()
    {
        Write("Assets/Scripts/Self.cs", "// Assets/Scripts/Self.cs");
        AssetUsage.Refresh();
        Assert.Empty(AssetUsage.UsedBy(_root, "Assets/Scripts/Self.cs"));
    }

    [Fact]
    public void Unused_ListsAssetsNothingRefersTo_LeavingOutScenesScriptsAndEditorFiles()
    {
        Assert.Equal(["Assets/Models/Rock.fbx", "Assets/Textures/Unused.png"], AssetUsage.Unused(_root));
    }

    [Fact]
    public void TheInspectorsUsedBySection_IsClosedByDefault_AndReadsNothingWhileClosed()
    {
        var item = new ProjectItem(Path.Combine(_root, "Assets/Textures/Used.png"));
        var gui = new FakeGui { SectionsOpen = false };
        item.OnInspectorGui(gui, _editor);
        Assert.Contains("Used By", gui.ClosedByDefault);
        Assert.DoesNotContain(gui.Drawn, d => d.Contains("Main.scene"));
    }

    [Fact]
    public void WhenOpen_ItListsTheUsers_AndClickingOneSelectsIt()
    {
        var item = new ProjectItem(Path.Combine(_root, "Assets/Textures/Used.png"));
        var gui = new FakeGui { SectionsOpen = false };
        gui.Click.Add("Assets/Scenes/Main.scene  (2)");
        gui.OpenSections.Add("Used By");
        item.OnInspectorGui(gui, _editor);
        Assert.Contains("Assets/Scenes/Main.scene  (2)", gui.Drawn);
        Assert.Equal(Path.Combine(_root, "Assets/Scenes/Main.scene"), ((ProjectItem)_editor.Selection.Active!).Path);

        var unused = new FakeGui { SectionsOpen = false };
        unused.OpenSections.Add("Used By");
        new ProjectItem(Path.Combine(_root, "Assets/Textures/Unused.png")).OnInspectorGui(unused, _editor);
        Assert.Contains("Nothing in the project refers to it.", unused.Drawn);
    }

    [Fact]
    public void AssetInspector_ShowsStableIdentityImporterDependenciesAndReimport()
    {
        var item = new ProjectItem(Path.Combine(_root, "Assets/Scenes/Main.scene"));
        var gui = new FakeGui { SectionsOpen = false };
        gui.OpenSections.Add("Dependencies");
        gui.Click.Add("Copy Asset ID");

        item.OnInspectorGui(gui, _editor);

        Assert.Contains(gui.Drawn, text => text.StartsWith("Asset ID: "));
        Assert.Contains("Importer: scene", gui.Drawn);
        Assert.Contains(gui.Drawn, text => text.Contains("Assets/Textures/Used.png"));
        Assert.NotNull(gui.Clipboard);
        Assert.Equal(32, gui.Clipboard!.Length);

        var reimport = new FakeGui();
        reimport.Click.Add("Reimport");
        item.OnInspectorGui(reimport, _editor);
        var after = new FakeGui();
        item.OnInspectorGui(after, _editor);
        Assert.Contains(after.Drawn, text => text.StartsWith("Artifact: Library/Artifacts/"));
    }

    [Fact]
    public void FindUnusedAssets_IsInTheAssetsMenu()
    {
        var command = _editor.Commands.All.Single(c => c.MenuPath == "Assets/Find Unused Assets");
        command.Execute();   // logs the list; nothing to throw
    }
}
