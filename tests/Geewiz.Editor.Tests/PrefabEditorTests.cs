using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Game;

namespace Geewiz.Editor.Tests;

/// <summary>Prefabs in the editor: making, placing, the Inspector's prefab bar, syncing and Spawn.</summary>
[Collection("Prefabs")]
public class PrefabEditorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();

    public PrefabEditorTests()
    {
        _dir.Write("Assets/Prefabs/.keep", "");
        _editor.Project.Session = ProjectSession.Open(_dir.Path, Path.Combine(_dir.Path, "..", "wc-" + Guid.NewGuid()));
        Prefabs.ProjectRoot = _dir.Path;
        new ExtensionHost(_editor).LoadBuiltin(typeof(ProjectPanel).Assembly, "Standard");
    }

    public void Dispose()
    {
        Prefabs.ProjectRoot = null;
        _dir.Dispose();
    }

    string Folder => Path.Combine(_dir.Path, "Assets", "Prefabs");

    Entity MakeCrate()
    {
        var crate = _editor.Scenes.CreateEntity("Crate", setup: e => { e.Add(new MeshRenderer()); e.Add(new Rigidbody { Mass = 2 }); });
        PrefabCommands.Create(_editor, crate, Folder);
        return crate;
    }

    FakeGui Draw(string panelId, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == panelId) ?? _editor.Panels.Open(panelId)).OnGui(gui);
        return gui;
    }

    [Fact]
    public void DraggingAnObject_OntoAFolder_MakesAPrefab()
    {
        var crate = _editor.Scenes.CreateEntity("Crate", setup: e => e.Add(new MeshRenderer()));
        Assert.Contains($"geewiz.entity:{crate.Id}", Draw("geewiz.hierarchy").DragSources);

        // Dropped on a folder in the Project panel (the fake drop goes to the first folder that asks).
        Draw("geewiz.project", g => g.Drop[PrefabCommands.EntityDragKind] = crate.Id.ToString());

        var prefab = crate.Get<PrefabInstance>()!.Prefab;
        Assert.EndsWith("Crate.prefab", prefab);
        Assert.True(File.Exists(Path.Combine(_dir.Path, prefab)));
    }

    [Fact]
    public void DroppingAPrefab_OnTheHierarchy_PlacesALinkedCopy_Undoably()
    {
        MakeCrate();
        var before = _editor.Scenes.Active.All().Count();

        Draw("geewiz.hierarchy", g => g.Drop[ProjectPanel.FileDragKind] = "Assets/Prefabs/Crate.prefab");

        var copies = _editor.Scenes.Active.All().Where(e => e.Get<PrefabInstance>() is not null).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Equal(before + 1, _editor.Scenes.Active.All().Count());
        _editor.Undo.Undo();
        Assert.Equal(before, _editor.Scenes.Active.All().Count());
    }

    [Fact]
    public void Inspector_ShowsThePrefab_CountsChanges_AndApplies()
    {
        var crate = MakeCrate();
        var copy = PrefabCommands.Place(_editor, "Assets/Prefabs/Crate.prefab")!;
        copy.Get<Rigidbody>()!.Mass = 7;

        var gui = Draw("geewiz.inspector");
        Assert.Contains("Prefab: Crate", gui.Drawn);
        Assert.Contains("1 change from the prefab (in bold below).", gui.Drawn);

        Draw("geewiz.inspector", g => g.Click.Add("Apply"));
        Assert.Contains("\"mass\": 7", File.ReadAllText(Path.Combine(Folder, "Crate.prefab")));
    }

    [Fact]
    public void Revert_GoesBackToThePrefab()
    {
        MakeCrate();
        var copy = PrefabCommands.Place(_editor, "Assets/Prefabs/Crate.prefab")!;
        copy.Get<Rigidbody>()!.Mass = 7;

        Draw("geewiz.inspector", g => g.Click.Add("Revert"));

        var fresh = _editor.Scenes.Active.Find(copy.Id)!;
        Assert.Equal(2, fresh.Get<Rigidbody>()!.Mass);
        Assert.Same(fresh, _editor.Selection.Active);
    }

    [Fact]
    public void ChangingThePrefab_UpdatesEveryCopyInTheScene()
    {
        var crate = MakeCrate();
        var copy = PrefabCommands.Place(_editor, "Assets/Prefabs/Crate.prefab")!;
        var sync = new PrefabSync(_editor);
        sync.Tick(); // sees the prefab as it is

        crate.Get<Rigidbody>()!.Mass = 5;
        Prefabs.Apply(crate);
        Thread.Sleep(350);
        sync.Tick();

        Assert.Equal(5, _editor.Scenes.Active.Find(copy.Id)!.Get<Rigidbody>()!.Mass);
    }

    [Fact]
    public void Spawn_PlacesAPrefabByName()
    {
        MakeCrate();
        var scene = new Scene();
        var spawner = new Entity { Name = "Spawner" };
        spawner.Add(new CrateSpawner());
        scene.Attach(spawner, null);
        using var runner = new ScriptRunner(scene);

        runner.Tick(1 / 60f);

        var spawned = scene.All().Single(e => e.Name == "Crate");
        Assert.NotNull(spawned.Get<PrefabInstance>());
        Assert.True(Vector3.Distance(new Vector3(1, 2, 3), spawned.Transform.Position) < 0.01f); // (it has a Rigidbody: it's started falling)
    }

    public sealed class CrateSpawner : Script
    {
        void Start() => Spawn("Crate", new Vector3(1, 2, 3));
    }
}
