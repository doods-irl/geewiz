using Geewiz;
using Geewiz.Editor.Builtins;
using Xunit;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

public class ProjectCheckTests(ITestOutputHelper output)
{
    [Fact]
    public void ProjectRepairsPreserveUnknownFieldsRejectStaleFilesAndRestoreOriginalBytes()
    {
        var root = NewProject();
        try
        {
            var scene = new Scene();
            scene.Create("Box").Add(new Rigidbody { Mass = -1 });
            string a = Path.Combine(root,"Assets/Scenes/A.scene"), b = Path.Combine(root,"Assets/Scenes/B.scene");
            var text = SceneFile.Serialize(scene).Insert(1,"\"future\":42,");
            File.WriteAllText(a,text);
            File.WriteAllText(b,text);
            var skipped = new List<string>();
            var batch = ProjectRepairs.Preview(root,skipped);
            Assert.Empty(skipped);
            Assert.Equal(2,batch.Files.Length);
            File.AppendAllText(b," ");
            Assert.Throws<IOException>(()=>ProjectRepairs.Commit(batch));
            Assert.Equal(text,File.ReadAllText(a));
            File.WriteAllText(b,text);
            var (backup,reverse) = ProjectRepairs.Commit(batch);
            Assert.Equal(text,File.ReadAllText(Path.Combine(backup,batch.Files[0].File)));
            Assert.Contains("future",File.ReadAllText(a));
            Assert.Empty(RepairPreview.Plan(SceneFile.Load(b)));
            ProjectRepairs.Commit(reverse);
            Assert.Equal(text,File.ReadAllText(a));
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void RelinkOnlyExactValuesAndRequireExistingReplacement()
    {
        var root=NewProject();
        try
        {
            const string gone="Assets/lost.png", found="Assets/Scenes/lost.png";
            File.WriteAllText(Path.Combine(root,found),"image");
            var file=Path.Combine(root,"Assets/item.preset");
            File.WriteAllText(file,"""{"textures":["Assets/lost.png","Assets/lost.png.old"],"Assets/lost.png":true}""");
            Assert.Equal(found,ProjectRepairs.Candidates(root,gone)[0]);
            Assert.Throws<IOException>(()=>ProjectRepairs.Preview(root,[],gone,"Assets/../lost.png"));
            var batch=ProjectRepairs.Preview(root,[],gone,found);
            Assert.Single(Assert.Single(batch.Files).Details);
            File.Delete(Path.Combine(root,found));
            Assert.Throws<IOException>(()=>ProjectRepairs.Commit(batch));
            File.WriteAllText(Path.Combine(root,found),"image");
            ProjectRepairs.Commit(batch);
            var result=File.ReadAllText(file);
            Assert.Contains(found,result);
            Assert.Contains("Assets/lost.png.old",result);
        }
        finally { Directory.Delete(root,true); }
    }

    static string NewProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "geewiz-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Assets/Scenes"));
        Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
        return root;
    }

    [Fact]
    public void FindsMissingFiles_BrokenLinks_PhysicsThatCantWork_AndAMissingStartScene()
    {
        var root = NewProject();
        var old = (Textures.ProjectRoot, Models.ProjectRoot);
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = root;
            var scene = new Scene { Name = "Level" };
            var crate = new Entity { Name = "Crate" };
            crate.Add(new Rigidbody());                                          // no collider
            crate.Add(new MeshRenderer { Model = "Assets/Models/Gone.glb" });    // a file that isn't there
            scene.Attach(crate, null);
            var door = new Entity { Name = "Door" };
            door.Add(new SceneLink { Target = "Nowhere" });                      // no such scene
            scene.Attach(door, null);
            var hinge = new Entity { Name = "Hinge" };
            hinge.Add(new Rigidbody());
            hinge.Add(new Collider());
            var joint = new Joint();
            hinge.Add(joint);
            scene.Attach(hinge, null);
            joint.ConnectedBody = hinge;                                        // to itself
            SceneFile.Save(scene, Path.Combine(root, "Assets/Scenes/Level.scene"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings/Build.json"), """{ "startScene": "Assets/Scenes/Title.scene" }""");

            var issues = ProjectCheck.Run(root);
            foreach (var i in issues) output.WriteLine($"{i.Severity} {i.File} {i.Where} {i.Component}: {i.Message}");
            Assert.Contains(issues, i => i.Severity == ProjectCheck.Severity.Error && i.Message.Contains("Assets/Models/Gone.glb"));
            Assert.Contains(issues, i => i.Where == "Door" && i.Message.Contains("Nowhere"));
            Assert.Contains(issues, i => i.Where == "Crate" && i.Component == nameof(Rigidbody) && i.Message.Contains("no Collider"));
            Assert.Contains(issues, i => i.Where == "Hinge" && i.Message.Contains("its own object"));
            Assert.Contains(issues, i => i.File == "ProjectSettings/Build.json" && i.Message.Contains("Title.scene"));
            Assert.Equal(crate.Id, issues.First(i => i.Where == "Crate").Entity);           // so the panel can select it
            Assert.Equal(ProjectCheck.Severity.Error, issues[0].Severity);                    // worst first
        }
        finally
        {
            (Textures.ProjectRoot, Models.ProjectRoot) = old;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void RepairsAreSelectiveUndoableAndRejectStalePreviews()
    {
        var editor = new Host.EditorContext();
        var scene = editor.Scenes.Active;
        var door = scene.Create("Door");
        door.Add<Joint>();
        var menu = scene.Create("Main").Add<UIMenu>();
        menu.Id = menu.BackMenu = "Main";
        var plan = RepairPreview.Plan(scene).ToList();
        Assert.Null(door.Get<Rigidbody>());
        Assert.True(RepairPreview.Apply(editor, plan.Where(i => i.Owner == door)));
        Assert.NotNull(door.Get<Rigidbody>());
        Assert.NotNull(door.Get<Collider>());
        Assert.Equal("Main", menu.BackMenu);
        Assert.False(RepairPreview.Apply(editor, plan));
        editor.Undo.Undo();
        Assert.Single(door.Components);
        editor.Undo.Redo();
        Assert.Equal(3, door.Components.Count);
        Assert.True(RepairPreview.Apply(editor, RepairPreview.Plan(scene)));
        Assert.Equal("", menu.BackMenu);
        editor.Undo.Undo();
        Assert.Equal("Main", menu.BackMenu);
    }

    [Fact]
    public void ReportsUnusedPrefabsAndMalformedScenesInOneRun()
    {
        var root = NewProject();
        try
        {
            File.WriteAllText(Path.Combine(root, "Assets/Unused.prefab"),
                """{"root":{"name":"Loose","components":[{"type":"Rigidbody"}]}}""");
            File.WriteAllText(Path.Combine(root, "Assets/Scenes/Bad.scene"), "null");
            var issues = ProjectCheck.Run(root);
            Assert.Contains(issues, i => i.File == "Assets/Unused.prefab" && i.Where == "Loose" && i.Message.Contains("no Collider"));
            Assert.Contains(issues, i => i.File.EndsWith("Bad.scene") && i.Severity == ProjectCheck.Severity.Error);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ChecksMenuTargetsEvenIfDestinationStartsInactive()
    {
        var scene = new Scene();
        var main = scene.Create("Main").Add<UIMenu>();
        main.Id = "Main";
        var destination = scene.Create("Audio");
        destination.Active = false;
        destination.Add(new UIMenu { Id = "Audio" });
        var button = scene.Create("Options").Add<UIButton>();
        button.MenuTarget = "audio";
        Assert.Empty(ComponentChecks.Problems(button));
        destination.Get<UIMenu>()!.Enabled = false;
        Assert.Contains(ComponentChecks.Problems(button), i => i.Severity == ProjectCheck.Severity.Error);
        main.BackMenu = "Main";
        Assert.Contains(ComponentChecks.Problems(main), i => i.Message.Contains("same menu"));
    }

    [Fact]
    public void MenuBackPickerSupportsUndo()
    {
        var editor = new Host.EditorContext();
        var scene = editor.Scenes.Active;
        scene.Create("Audio").Add(new UIMenu { Id = "Audio" });
        var menu = scene.Create("Main").Add<UIMenu>();
        var gui = new FakeGui { DropdownChoice = { ["Escape / Back"] = 1 }, EndGestures = true };
        UIInspector.DrawMenu(gui, editor, menu, new MemberEditor());
        Assert.Equal("Audio", menu.BackMenu);
        editor.Undo.Undo();
        Assert.Equal("", menu.BackMenu);
    }

    [Fact]
    public void ACleanProject_HasNothingToFix()
    {
        var root = NewProject();
        try
        {
            var scene = new Scene { Name = "Main" };
            var box = new Entity { Name = "Box" };
            box.Add(new Rigidbody());
            box.Add(new Collider());
            scene.Attach(box, null);
            SceneFile.Save(scene, Path.Combine(root, "Assets/Scenes/Main.scene"));
            Assert.DoesNotContain(ProjectCheck.Run(root), i => i.Severity != ProjectCheck.Severity.Info);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void TheSampleProject_ChecksWithoutFailing()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        var old = (Textures.ProjectRoot, Models.ProjectRoot);
        try
        {
            Textures.ProjectRoot = Models.ProjectRoot = root;
            var issues = ProjectCheck.Run(root);
            foreach (var i in issues) output.WriteLine($"{i.Severity} {i.File} {i.Where} {i.Component}: {i.Message}");
        }
        finally { (Textures.ProjectRoot, Models.ProjectRoot) = old; }
    }
}
