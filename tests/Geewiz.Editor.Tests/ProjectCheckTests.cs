using Geewiz;
using Geewiz.Editor.Builtins;
using Xunit;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

public class ProjectCheckTests(ITestOutputHelper output)
{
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
