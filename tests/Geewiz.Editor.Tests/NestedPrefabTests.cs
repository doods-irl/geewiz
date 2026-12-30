using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Prefabs inside prefabs: each copy keeps its place and its own changes when either prefab changes.</summary>
[Collection("Prefabs")]
public class NestedPrefabTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _previous = Prefabs.ProjectRoot;
    const string Crate = "Assets/Prefabs/Crate.prefab", House = "Assets/Prefabs/House.prefab";

    public NestedPrefabTests() => Prefabs.ProjectRoot = _dir.Path;

    public void Dispose()
    {
        Prefabs.ProjectRoot = _previous;
        _dir.Dispose();
    }

    static Entity Add(Scene scene, Entity entity, Entity? parent = null)
    {
        scene.Attach(entity, parent);
        return entity;
    }

    static Entity MakeCrate(Scene scene)
    {
        var crate = Add(scene, new Entity { Name = "Crate" });
        crate.Add(new Rigidbody { Mass = 2 });
        Add(scene, new Entity { Name = "Lid" }, crate);
        Prefabs.Create(crate, Crate);
        return crate;
    }

    /// <summary>A House prefab holding two crates (at x 3 and 6, the second heavier), and the scene it was made in.</summary>
    static (Scene Scene, Entity House, Entity Crate) MakeHouse()
    {
        var scene = new Scene { Name = "S" };
        var crate = MakeCrate(scene);
        var house = Add(scene, new Entity { Name = "House" });
        foreach (var x in new[] { 3, 6 })
        {
            var inside = Add(scene, Prefabs.Instantiate(Crate)!, house);
            inside.Transform.Position = new Vector3(x, 0, 0);
            if (x == 6) inside.Get<Rigidbody>()!.Mass = 50;
        }
        Prefabs.Create(house, House);
        return (scene, house, crate);
    }

    static void ChangeCrate(Entity crate, Action<Entity> change)
    {
        change(crate);
        Prefabs.Apply(crate);
    }

    [Fact]
    public void TwoCopiesOfOnePrefab_CanBeAddedToAnother_AndApplied()
    {
        var scene = new Scene { Name = "S" };
        MakeCrate(scene);
        var house = Add(scene, new Entity { Name = "House" });
        Prefabs.Create(house, House);
        foreach (var x in new[] { 3, 6 }) Add(scene, Prefabs.Instantiate(Crate)!, house).Transform.Position = new Vector3(x, 0, 0);

        Prefabs.Apply(house);

        var copy = Prefabs.Instantiate(House)!;
        Assert.Equal([3f, 6f], copy.Children.Select(c => c.Transform.Position.X));
        Assert.Equal(5, copy.SelfAndDescendants().Select(e => e.PrefabId).Distinct().Count());
        Assert.Empty(Prefabs.CurrentOverrides(house));
    }

    [Fact]
    public void ACopyPutUnderAnother_StaysWhenTheOuterPrefabChanges()
    {
        var scene = new Scene { Name = "S" };
        MakeCrate(scene);
        var house = Add(scene, new Entity { Name = "House" });
        Prefabs.Create(house, House);
        var old = Prefabs.Load(House)!.Value.Root;
        var other = Add(scene, Prefabs.Instantiate(House)!);
        Add(scene, Prefabs.Instantiate(Crate)!, other);
        Add(scene, Prefabs.Instantiate(Crate)!, other);
        house.Layer = 3;
        Prefabs.Apply(house);

        var updated = Prefabs.Refresh(scene, other, old, Prefabs.Load(House)!.Value.Root);

        Assert.Equal(3, updated.Layer);
        Assert.Equal(["Crate", "Crate"], updated.Children.Select(c => c.Name));
    }

    [Fact]
    public void ChangingTheInnerPrefab_ReachesCopiesInsideTheOuter_KeepingTheirPlaces()
    {
        var (_, _, crate) = MakeHouse();
        ChangeCrate(crate, c =>
        {
            c.Get<Rigidbody>()!.Mass = 9;
            Add(c.Scene!, new Entity { Name = "Handle" }, c);
        });

        var copy = Prefabs.Instantiate(House)!;

        Assert.Equal([3f, 6f], copy.Children.Select(c => c.Transform.Position.X));
        Assert.Equal([9f, 50f], copy.Children.Select(c => c.Get<Rigidbody>()!.Mass));
        Assert.All(copy.Children, c => Assert.Equal(["Lid", "Handle"], c.Children.Select(x => x.Name)));
        // The new part is the same object each time the outer prefab is read, so changes to it can be kept.
        Assert.Equal(copy.SelfAndDescendants().Select(e => e.PrefabId), Prefabs.Instantiate(House)!.SelfAndDescendants().Select(e => e.PrefabId));
    }

    [Fact]
    public void AnObjectInsideAnInnerCopy_BelongsToTheOutermostPrefab()
    {
        var (scene, house, _) = MakeHouse();
        Assert.Same(house, Prefabs.InstanceRootOf(house.Children[1].Children[0]));
        var added = Add(scene, Prefabs.Instantiate(Crate)!, house);
        Assert.Same(added, Prefabs.InstanceRootOf(added.Children[0]));       // put there since: still its own copy
    }

    [Fact]
    public void SavedScenes_KeepInnerCopiesInPlace()
    {
        var (scene, _, crate) = MakeHouse();
        var copy = Add(scene, Prefabs.Instantiate(House)!);
        copy.Children[0].Get<Rigidbody>()!.Mass = 7;
        var path = Path.Combine(_dir.Path, "Assets/S.scene");
        SceneFile.Save(scene, path);
        ChangeCrate(crate, c => c.Get<Rigidbody>()!.IsKinematic = true);

        var loaded = SceneFile.Load(path).Find(copy.Id)!;

        Assert.Equal([3f, 6f], loaded.Children.Select(c => c.Transform.Position.X));
        Assert.Equal([7f, 50f], loaded.Children.Select(c => c.Get<Rigidbody>()!.Mass));
        Assert.All(loaded.Children, c => Assert.True(c.Get<Rigidbody>()!.IsKinematic));
    }
}
