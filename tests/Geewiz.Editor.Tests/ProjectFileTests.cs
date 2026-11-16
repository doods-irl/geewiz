using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>Creating, renaming, duplicating and deleting from the Project panel. One class: it uses the shared Trash override and script renames.</summary>
public class ProjectFileTests
{
    sealed class Setup : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly TempDir Trash = new();
        public readonly EditorContext Editor = new();
        public readonly ProjectPanel Panel;

        public Setup(Action<TempDir>? files = null)
        {
            Dir.Write("Assets/.keep", "");
            files?.Invoke(Dir);
            Editor.Project.Session = ProjectSession.Open(Dir.Path, Path.Combine(Dir.Path, "..", "wc-" + Guid.NewGuid()));
            new ExtensionHost(Editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
            Panel = (ProjectPanel)Editor.Panels.Open("geewiz.project");
            ProjectFiles.TrashFolder = Trash.Path;
        }

        public string Assets(params string[] parts) => Path.Combine([Dir.Path, "Assets", .. parts]);

        public FakeGui Draw(Action<FakeGui>? setup = null)
        {
            var gui = new FakeGui();
            setup?.Invoke(gui);
            Panel.OnGui(gui);
            return gui;
        }

        public void Dispose()
        {
            ProjectFiles.TrashFolder = null;
            Dir.Dispose();
            Trash.Dispose();
        }
    }

    [Fact]
    public void NewThings_GetUniqueNames_AndWork()
    {
        using var s = new Setup();
        var folder = s.Assets();

        Assert.Equal("New Folder", Path.GetFileName(ProjectFiles.NewFolder(folder)));
        Assert.Equal("New Folder 2", Path.GetFileName(ProjectFiles.NewFolder(folder)));
        Assert.Equal("NewScript2.cs", Path.GetFileName((ProjectFiles.NewGameScript(folder), ProjectFiles.NewGameScript(folder)).Item2));

        var shader = ProjectFiles.NewShader(folder);
        Assert.Null(Shaders.Parse(File.ReadAllText(shader), "New Shader").Error);
        Assert.Equal("New Scene", SceneFile.Load(ProjectFiles.NewScene(folder)).Name);

        var compiled = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game)
            .Compile("Game", [Path.Combine(folder, "NewScript.cs")]);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
    }

    [Fact]
    public void BackgroundMenu_NewFolder_ThenTypingAName_RenamesIt()
    {
        using var s = new Setup();
        s.Draw(g => { g.OpenContextMenus.Add("##filesBackground"); g.Click.Add("New Folder"); });
        Assert.True(Directory.Exists(s.Assets("New Folder")));

        s.Draw(g => { g.Typed["##rename"] = "Levels"; g.Keys.Add("Enter"); });

        Assert.True(Directory.Exists(s.Assets("Levels")));
        Assert.False(Directory.Exists(s.Assets("New Folder")));
    }

    [Fact]
    public void Names_AreChecked()
    {
        using var s = new Setup(d => { d.Write("Assets/Mover.cs", "float x;"); d.Write("Assets/Taken.txt", ""); d.Write("Assets/Notes.txt", ""); });
        var root = s.Dir.Path;
        Assert.NotNull(ProjectFiles.CheckName(root, s.Assets("Mover.cs"), "2 Fast")); // scripts need C# names
        Assert.NotNull(ProjectFiles.CheckName(root, s.Assets("Notes.txt"), "Taken"));
        Assert.NotNull(ProjectFiles.CheckName(root, s.Assets("Notes.txt"), "a/b"));
        Assert.Null(ProjectFiles.CheckName(root, s.Assets("Notes.txt"), "My Notes"));
    }

    [Fact]
    public void RenamingAShader_UpdatesWhatUsesIt()
    {
        using var s = new Setup(d => d.Write("Assets/Glow.shader", "surface { return vec4(1); }"));
        var renderer = new MeshRenderer { Shader = "Assets/Glow.shader" };
        s.Editor.Scenes.CreateEntity("Cube", setup: e => e.Add(renderer));

        Assert.NotNull(ProjectFiles.Rename(s.Editor, s.Assets("Glow.shader"), "Bright Glow"));

        Assert.True(File.Exists(s.Assets("Bright Glow.shader")));
        Assert.Equal("Assets/Bright Glow.shader", renderer.Shader);
    }

    [Fact]
    public void RenamingAScript_KeepsItsComponents()
    {
        using var s = new Setup(d =>
        {
            d.Write("Assets/Mover.cs", "float speed;");
            d.Write("Assets/Level.scene", "{\"name\":\"L\",\"roots\":[{\"name\":\"E\",\"components\":[{\"type\": \"Script\", \"script\": \"Mover\", \"fields\": {}}]}]}");
        });

        ProjectFiles.Rename(s.Editor, s.Assets("Mover.cs"), "Walker");

        Assert.Contains("\"script\": \"Walker\"", File.ReadAllText(s.Assets("Level.scene")));
    }

    [Fact]
    public void Duplicate_AndDelete_ToTheTrash()
    {
        using var s = new Setup(d => { d.Write("Assets/Mover.cs", "float x;"); d.Write("Assets/Art/a.txt", "a"); });
        var root = s.Dir.Path;

        Assert.Equal("Mover2.cs", Path.GetFileName(ProjectFiles.Duplicate(root, s.Assets("Mover.cs"))));
        Assert.True(File.Exists(Path.Combine(ProjectFiles.Duplicate(root, s.Assets("Art")), "a.txt")));

        // Selected, Delete pressed with the panel focused: into the Trash, recoverable.
        s.Draw(g => g.Click.Add("Mover.cs"));
        s.Panel.IsFocused = true;
        s.Draw(g => g.Keys.Add("Delete"));
        Assert.False(File.Exists(s.Assets("Mover.cs")));
        Assert.True(File.Exists(Path.Combine(s.Trash.Path, "Mover.cs")));
    }

    [Fact]
    public void TopLevelFolders_CantBeDeleted()
    {
        using var s = new Setup();
        s.Draw(g => g.Click.Add("Assets"));
        s.Panel.IsFocused = true;
        s.Draw(g => g.Keys.Add("Delete"));
        Assert.True(Directory.Exists(s.Assets()));
    }

    [Fact]
    public void Search_FindsThingsInSubfolders()
    {
        using var s = new Setup(d => { d.Write("Assets/Shaders/Glow.shader", "surface { return vec4(1); }"); d.Write("Assets/Notes.txt", ""); });

        var tiles = s.Draw(g => g.Searches["##search"] = "glow").Tiles;

        Assert.Contains("Glow.shader:Sphere", tiles);
        Assert.DoesNotContain("Notes.txt:Page", tiles);
    }
}
