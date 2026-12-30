using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Tests;

/// <summary>A prefab open by itself, and undoing what is done to prefabs and their copies.</summary>
[Collection("Prefabs")]
public class PrefabEditingTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly EditorContext _editor = new();
    const string Crate = "Assets/Prefabs/Crate.prefab", House = "Assets/Prefabs/House.prefab";

    public PrefabEditingTests()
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

    SceneService Scenes => _editor.Scenes;

    /// <summary>Two crates (mass 2) of one prefab.</summary>
    (Entity First, Entity Second) Crates()
    {
        var crate = Scenes.CreateEntity("Crate", setup: e => { e.Add(new MeshRenderer()); e.Add(new Rigidbody { Mass = 2 }); });
        Scenes.CreateEntity("Lid", crate);
        PrefabCommands.Create(_editor, crate, Path.Combine(_dir.Path, "Assets", "Prefabs"));
        return (crate, PrefabCommands.Place(_editor, Crate, position: new Vector3(5, 0, 0))!);
    }

    static float Mass(Entity e) => e.Get<Rigidbody>()!.Mass;

    void SetMass(Entity e, float mass)
    {
        var body = e.Get<Rigidbody>()!;
        _editor.Undo.Execute(new MemberEdit(body, typeof(Rigidbody).GetProperty(nameof(Rigidbody.Mass))!, body.Mass, mass));
        _editor.Undo.BreakMerge();
    }

    FakeGui Draw(string panelId, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == panelId) ?? _editor.Panels.Open(panelId)).OnGui(gui);
        return gui;
    }

    // ---------------------------------------------------------------- undo

    [Fact]
    public void Apply_ReachesEveryCopyAtOnce_AndUndoes_FileAndAll()
    {
        var (first, second) = Crates();
        var file = Prefabs.ReadText(Crate);
        SetMass(first, 9);

        PrefabCommands.Apply(_editor, first);
        Assert.Equal((9, 9), (Mass(first), Mass(second)));
        Assert.Empty(Prefabs.CurrentOverrides(first).Keys);

        _editor.Undo.Undo();
        Assert.Equal((9, 2), (Mass(first), Mass(second)));       // the change is the copy's own again
        Assert.Equal(file, Prefabs.ReadText(Crate));
        Assert.Contains(Prefabs.CurrentOverrides(first).Keys, k => k.EndsWith("Rigidbody/mass"));

        _editor.Undo.Undo();                                      // and the step before it still works
        Assert.Equal(2, Mass(first));
        _editor.Undo.Redo();
        _editor.Undo.Redo();
        Assert.Equal((9, 9), (Mass(first), Mass(second)));
        Assert.Contains("\"mass\": 9", Prefabs.ReadText(Crate));
    }

    [Fact]
    public void ApplyingAnAddedObject_Undoes()
    {
        var (first, second) = Crates();
        var handle = Scenes.CreateEntity("Handle", first);
        PrefabCommands.Apply(_editor, first);
        Assert.Equal(["Lid", "Handle"], second.Children.Select(c => c.Name));
        _editor.Undo.Undo();
        Assert.Equal(["Lid"], second.Children.Select(c => c.Name));
        Assert.Same(handle, first.Children[1]);
        Assert.Null(handle.PrefabId);
        _editor.Undo.Undo();
        Assert.Single(first.Children);
    }

    [Fact]
    public void Revert_And_Unpack_Undo_KeepingTheSameObjects()
    {
        var (first, _) = Crates();
        var body = first.Get<Rigidbody>();
        SetMass(first, 9);

        PrefabCommands.Revert(_editor, first);
        Assert.Equal(2, Mass(first));
        Assert.Same(body, first.Get<Rigidbody>());
        _editor.Undo.Undo();
        Assert.Equal(9, Mass(first));

        PrefabCommands.Unpack(_editor, first);
        Assert.Null(first.Get<PrefabInstance>());
        Assert.All(first.SelfAndDescendants(), e => Assert.Null(e.PrefabId));
        _editor.Undo.Undo();
        Assert.Same(first, Prefabs.InstanceRootOf(first.Children[0]));
        _editor.Undo.Undo();
        Assert.Equal(2, Mass(first));
    }

    [Fact]
    public void UndoingApply_LeavesAFileSomeoneElseChanged()
    {
        var (first, _) = Crates();
        SetMass(first, 9);
        PrefabCommands.Apply(_editor, first);
        var changed = Prefabs.ReadText(Crate)!.Replace("\"mass\": 9", "\"mass\": 11");
        Prefabs.WriteText(Crate, changed);
        _editor.Undo.Undo();
        Assert.Equal(changed, Prefabs.ReadText(Crate));
    }

    // ---------------------------------------------------------------- open by itself

    [Fact]
    public void OpeningAPrefab_ShowsJustIt_AndGoingBackUpdatesTheCopies_WithTheSceneAsItWas()
    {
        var (first, second) = Crates();
        SetMass(second, 7);                                       // this copy's own
        var (scene, steps) = (Scenes.Active, _editor.Undo.UndoEntries.Count);
        _editor.Selection.Select(second);

        Assert.True(Scenes.OpenPrefab(Crate));
        var root = Assert.Single(Scenes.Active.Roots);
        Assert.Equal((Crate, null, false), (Scenes.EditingPrefab, Scenes.Path, Scenes.HasUnsavedChanges));
        Assert.Same(root, _editor.Selection.Active);
        Assert.False(_editor.Undo.CanUndo);
        root.Get<Rigidbody>()!.IsKinematic = true;
        SetMass(root, 4);
        Scenes.CreateEntity("Handle");                            // with nothing chosen it goes under the prefab's object
        Assert.True(Scenes.Save());

        Assert.True(Scenes.ClosePrefab());
        Assert.Same(scene, Scenes.Active);
        Assert.Null(Scenes.EditingPrefab);
        Assert.Same(second, _editor.Selection.Active);
        Assert.Equal((4, 7), (Mass(first), Mass(second)));
        Assert.True(second.Get<Rigidbody>()!.IsKinematic);
        Assert.Equal(5, second.Transform.Position.X);
        Assert.All([first, second], e => Assert.Equal(["Lid", "Handle"], e.Children.Select(c => c.Name)));

        Assert.Equal(steps, _editor.Undo.UndoEntries.Count);
        _editor.Undo.Undo();                                      // an edit from before still finds its object
        Assert.Equal(2, Mass(second));
    }

    [Fact]
    public void UnsavedPrefabChanges_AreAskedAbout()
    {
        var (first, _) = Crates();
        Scenes.AskBeforeLeaving = true;
        Scenes.OpenPrefab(Crate);
        SetMass(Scenes.Active.Roots[0], 4);

        Assert.False(Scenes.ClosePrefab());
        Assert.NotNull(Scenes.PendingLeave);
        Scenes.ResolvePending(null);
        Assert.Equal(Crate, Scenes.EditingPrefab);                // Cancel stays

        Scenes.ClosePrefab();
        Scenes.ResolvePending(false);                             // Don't Save
        Assert.Null(Scenes.EditingPrefab);
        Assert.Equal(2, Mass(first));

        Scenes.OpenPrefab(Crate);
        SetMass(Scenes.Active.Roots[0], 4);
        Scenes.ClosePrefab();
        Scenes.ResolvePending(true);
        Assert.Equal(4, Mass(first));
    }

    [Fact]
    public void OpeningAnotherScene_AsksForThePrefab_ThenTheScene()
    {
        Crates();
        Scenes.Save();
        _dir.Write("Assets/Scenes/Other.scene", SceneFile.Serialize(new Scene { Name = "Other" }));
        Scenes.MarkDirty();
        Scenes.AskBeforeLeaving = true;
        Scenes.OpenPrefab(Crate);
        SetMass(Scenes.Active.Roots[0], 4);

        Scenes.Open("Assets/Scenes/Other.scene");
        Assert.Equal(Crate, Scenes.EditingPrefab);
        Scenes.ResolvePending(true);
        Assert.Null(Scenes.EditingPrefab);
        Assert.NotNull(Scenes.PendingLeave);
        Scenes.ResolvePending(true);
        Assert.Equal("Other", Scenes.Active.Name);
    }

    [Fact]
    public void Play_GoesBackToTheScene()
    {
        Crates();
        Scenes.OpenPrefab(Crate);
        _editor.PlayMode.Play();
        Assert.Null(Scenes.EditingPrefab);
        Assert.Equal(PlayState.Playing, _editor.PlayMode.State);
    }

    [Fact]
    public void ThePrefabsOwnObject_StaysTheOnlyOneAtTheTop()
    {
        Crates();
        Scenes.OpenPrefab(Crate);
        var root = Scenes.Active.Roots[0];
        Scenes.Delete([root]);
        Assert.Empty(Scenes.Duplicate([root]));
        Scenes.SetParent([root.Children[0]], null);
        Assert.Same(root, Assert.Single(Scenes.Active.Roots));
        Assert.Single(root.Children);
        Assert.Null(PrefabCommands.Place(_editor, Crate));        // not inside itself
    }

    [Fact]
    public void OuterPrefabs_CanBeEdited_WithInnerCopiesFollowingTheirs()
    {
        var (first, _) = Crates();
        var house = Scenes.CreateEntity("House");
        foreach (var x in new[] { 3, 6 }) PrefabCommands.Place(_editor, Crate, house, new Vector3(x, 0, 0));
        PrefabCommands.Create(_editor, house, Path.Combine(_dir.Path, "Assets", "Prefabs"));

        Scenes.OpenPrefab(House);
        var inside = Scenes.Active.Roots[0].Children[1];
        Assert.Same(inside, Prefabs.InstanceRootOf(inside));
        SetMass(inside, 30);
        Scenes.ClosePrefab();
        Assert.Equal([2f, 30f], house.Children.Select(Mass));

        Scenes.OpenPrefab(Crate);                                 // and the inner one, two levels down
        SetMass(Scenes.Active.Roots[0], 8);
        Scenes.ClosePrefab();
        Assert.Equal([8f, 30f], house.Children.Select(Mass));
        Assert.Equal([3f, 6f], house.Children.Select(c => c.Transform.Position.X));
        Assert.Equal(8, Mass(first));
    }

    [Fact]
    public void AVariant_KeepsFollowingItsBase_WhenEditedByItself()
    {
        Crates();
        const string heavy = "Assets/Prefabs/Heavy.prefab";
        var variant = Prefabs.Instantiate(Crate)!;
        Prefabs.CreateVariant(variant, heavy);

        Scenes.OpenPrefab(heavy);
        SetMass(Scenes.Active.Roots[0], 90);
        Scenes.CreateEntity("Strap");
        Scenes.Duplicate([Scenes.Active.Roots[0].Children[0]]);
        Scenes.ClosePrefab();
        Scenes.OpenPrefab(Crate);
        Scenes.Active.Roots[0].Get<Rigidbody>()!.IsKinematic = true;
        Scenes.MarkDirty();
        Scenes.ClosePrefab();

        var copy = Prefabs.Instantiate(heavy)!;
        Assert.Equal((90, true), (Mass(copy), copy.Get<Rigidbody>()!.IsKinematic));
        Assert.Equal(["Lid", "Lid", "Strap"], copy.Children.Select(c => c.Name).Order());
    }

    [Fact]
    public void PartsOfACopy_BecomeObjectsOfTheirOwn_WhenDuplicatedOrTakenOut()
    {
        var (first, _) = Crates();
        var lid = first.Children[0];
        var twin = Scenes.Duplicate([lid]).Single();
        Assert.Null(twin.PrefabId);
        var id = lid.PrefabId;
        Scenes.SetParent([lid], null);
        Assert.Null(lid.PrefabId);
        _editor.Undo.Undo();
        Assert.Equal(id, lid.PrefabId);
    }

    [Fact]
    public void ACrash_KeepsBothThePrefabAndTheSceneBehindIt()
    {
        var (first, _) = Crates();
        Scenes.Save();
        SetMass(first, 6);
        using (var recovery = new Recovery(_editor, Scenes))
        {
            recovery.Tick();
            Scenes.OpenPrefab(Crate);
            SetMass(Scenes.Active.Roots[0], 4);
            recovery.Write();
            recovery.Flush();
        }

        var left = Recovery.LeftOver(_dir.Path);
        Assert.Equal(2, left.Count);
        Assert.Contains("\"mass\": 6", left.Single(i => i.IsScene).Text);
        var next = new EditorContext();
        next.Project.Session = _editor.Project.Session;
        using var after = new Recovery(next, next.Scenes);
        after.Restore(left.Single(i => i.IsPrefab));
        Assert.Equal((Crate, true), (next.Scenes.EditingPrefab, next.Scenes.HasUnsavedChanges));
        Assert.Equal(4, Mass(next.Scenes.Active.Roots[0]));
        Assert.Single(Recovery.LeftOver(_dir.Path));
    }

    [Fact]
    public void ThePanels_OpenAndLeaveIt()
    {
        var (first, _) = Crates();
        _editor.Selection.Select(first);
        Draw("geewiz.inspector", g => g.Click.Add("Open Prefab"));
        Assert.Equal(Crate, Scenes.EditingPrefab);
        Assert.Contains("Prefab: Crate", Draw("geewiz.hierarchy").Drawn);
        Draw("geewiz.hierarchy", g => g.Click.Add("‹ Back to Scene"));
        Assert.Null(Scenes.EditingPrefab);
    }
}
