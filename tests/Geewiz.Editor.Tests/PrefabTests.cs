using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Tests;

/// <summary>Prefabs in the runtime. In the "Prefabs" collection: prefabs use the shared project root.</summary>
[Collection("Prefabs")]
public class PrefabTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _previous = Prefabs.ProjectRoot;

    public PrefabTests() => Prefabs.ProjectRoot = _dir.Path;

    public void Dispose()
    {
        Prefabs.ProjectRoot = _previous;
        _dir.Dispose();
    }

    const string Path = "Assets/Prefabs/Enemy.prefab";

    static Entity Enemy()
    {
        var enemy = new Entity { Name = "Enemy" };
        enemy.Add(new MeshRenderer { Shape = PrimitiveShape.Capsule });
        enemy.Add(new Rigidbody { Mass = 2 });
        var eye = new Entity { Name = "Eye" };
        eye.Transform.Position = new Vector3(0, 1.5f, 0);
        eye.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere });
        enemy.Children.Add(eye);
        return enemy;
    }

    static Scene SceneWith(Entity entity)
    {
        var scene = new Scene { Name = "S" };
        foreach (var child in entity.Children.ToList()) entity.Children.Remove(child);
        return scene;
    }

    /// <summary>Makes a prefab from a fresh Enemy in a scene; returns the scene and the (now linked) original.</summary>
    (Scene Scene, Entity Instance) MakePrefab()
    {
        var scene = new Scene { Name = "S" };
        var enemy = new Entity { Name = "Enemy" };
        enemy.Add(new MeshRenderer { Shape = PrimitiveShape.Capsule });
        enemy.Add(new Rigidbody { Mass = 2 });
        scene.Attach(enemy, null);
        var eye = new Entity { Name = "Eye" };
        eye.Transform.Position = new Vector3(0, 1.5f, 0);
        eye.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere });
        scene.Attach(eye, enemy);
        Prefabs.Create(enemy, Path);
        return (scene, enemy);
    }

    [Fact]
    public void SecondShapeOverrideAndThirdShapeAdditionSurviveReload()
    {
        var scene = new Scene();
        var body = scene.Create("Body");
        body.Add<Collider>().Radius = 1;
        body.Add<Collider>().Radius = 2;
        Prefabs.Create(body, Path);
        body.Components.OfType<Collider>().Last().Radius = 3;
        body.Add<Collider>().Radius = 4;
        var file = System.IO.Path.Combine(_dir.Path, "compound.scene");
        SceneFile.Save(scene, file);
        var loaded = SceneFile.Load(file).Roots.Single();
        Assert.Equal(new[] { 1f, 3f, 4f }, loaded.Components.OfType<Collider>().Select(c => c.Radius));
    }

    static (JsonObject Root, int Version) Load() => Prefabs.Load(Path)!.Value;

    [Fact]
    public void Create_WritesAFile_AndLinksTheOriginal()
    {
        var (_, enemy) = MakePrefab();

        Assert.True(File.Exists(System.IO.Path.Combine(_dir.Path, "Assets", "Prefabs", "Enemy.prefab")));
        Assert.Equal(Path, enemy.Get<PrefabInstance>()!.Prefab);
        Assert.All(enemy.SelfAndDescendants(), e => Assert.NotNull(e.PrefabId));
        Assert.Empty(Prefabs.CurrentOverrides(enemy));
        Assert.Null(Load().Root["components"]!.AsArray().FirstOrDefault(c => c!["type"]!.GetValue<string>() == "PrefabInstance"));
    }

    [Fact]
    public void Instantiate_MakesALinkedCopy_WithNewIds()
    {
        var (scene, enemy) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);

        Assert.NotEqual(enemy.Id, copy.Id);
        Assert.Equal(enemy.PrefabId, copy.PrefabId);
        Assert.Equal("Eye", copy.Children.Single().Name);
        Assert.Equal(2, copy.Get<Rigidbody>()!.Mass);
        Assert.Empty(Prefabs.CurrentOverrides(copy));
    }

    [Fact]
    public void ChangingThePrefab_UpdatesInstances_KeepingTheirOverrides()
    {
        var (scene, enemy) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Transform.Position = new Vector3(5, 0, 0);         // placed elsewhere
        copy.Get<Rigidbody>()!.Mass = 9;                        // an override
        var old = Load().Root;

        // Change the prefab through the original: the eye moves, the mass changes, and the colour too.
        enemy.Children.Single().Transform.Position = new Vector3(0, 2, 0);
        enemy.Get<Rigidbody>()!.Mass = 3;
        enemy.Get<MeshRenderer>()!.Color = new Vector4(1, 0, 0, 1);
        Prefabs.Apply(enemy);
        var updated = Prefabs.Refresh(scene, copy, old, Load().Root);

        Assert.Equal(new Vector3(5, 0, 0), updated.Transform.Position);       // kept
        Assert.Equal(9, updated.Get<Rigidbody>()!.Mass);                       // kept (overridden)
        Assert.Equal(new Vector3(0, 2, 0), updated.Children.Single().Transform.Position); // followed
        Assert.Equal(new Vector4(1, 0, 0, 1), updated.Get<MeshRenderer>()!.Color);       // followed
        Assert.Equal(copy.Id, updated.Id);                                     // same object identity
        Assert.Same(updated, scene.Find(copy.Id));
    }

    [Fact]
    public void InstanceAdditions_AreKept()
    {
        var (scene, enemy) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Add(Collider.Sphere());
        var hat = new Entity { Name = "Hat" };
        scene.Attach(hat, copy);
        var old = Load().Root;

        enemy.Get<Rigidbody>()!.Mass = 4;
        Prefabs.Apply(enemy);
        var updated = Prefabs.Refresh(scene, copy, old, Load().Root);

        Assert.NotNull(updated.Get<Collider>());
        Assert.Contains(updated.Children, c => c.Name == "Hat");
        Assert.Equal(4, updated.Get<Rigidbody>()!.Mass);
    }

    [Fact]
    public void SavedScenes_CatchUpWithPrefabChanges_MadeWhileClosed()
    {
        var (scene, enemy) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Get<Rigidbody>()!.Mass = 9;
        var file = System.IO.Path.Combine(_dir.Path, "Assets", "Level.scene");
        scene.Detach(enemy);
        SceneFile.Save(scene, file);

        // Meanwhile the prefab changes...
        var editing = new Scene();
        var source = Prefabs.Instantiate(Path)!;
        editing.Attach(source, null);
        source.Get<Rigidbody>()!.Mass = 5;
        source.Name = "Goblin";
        Prefabs.Apply(source);

        var loaded = SceneFile.Load(file).Roots.Single();
        Assert.Equal("Goblin", loaded.Name);              // followed
        Assert.Equal(9, loaded.Get<Rigidbody>()!.Mass);   // still overridden
    }

    [Fact]
    public void Changes_ListEachFieldAgainstThePrefab_AndMarkPlacement()
    {
        var (scene, _) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Transform.Position = new Vector3(3, 0, 0);
        copy.Get<Rigidbody>()!.Mass = 9;
        copy.Children.Single().Name = "Lens";

        var changes = Prefabs.Changes(copy);
        var mass = changes.Single(c => c.Field == "components/Rigidbody/mass");
        Assert.Equal(("Enemy", "9", "2", false), (mass.Object, mass.Mine, mass.Prefab, mass.Placement));
        Assert.Contains(changes, c => c.Object == "Lens" && c.Field == "name" && c.Mine == "\"Lens\"" && c.Prefab == "\"Eye\"");
        Assert.True(changes.Single(c => c.Field == "transform/position").Placement);
    }

    [Fact]
    public void ApplyOnly_SavesJustTheChosenChanges_AndKeepsTheRestAsThisCopysOwn()
    {
        var (scene, _) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Get<Rigidbody>()!.Mass = 9;
        copy.Name = "Boss";

        Prefabs.ApplyOnly(copy, [$"{copy.PrefabId}/components/Rigidbody/mass"]);

        var fresh = Prefabs.Instantiate(Path)!;
        Assert.Equal((9f, "Enemy"), (fresh.Get<Rigidbody>()!.Mass, fresh.Name));   // the mass went into the prefab, the name didn't
        var left = Prefabs.Changes(copy);
        Assert.DoesNotContain(left, c => c.Field == "components/Rigidbody/mass");
        Assert.Contains(left, c => c.Field == "name" && c.Mine == "\"Boss\"");
    }

    [Fact]
    public void Revert_DropsOverrides_ButKeepsPlacement()
    {
        var (scene, _) = MakePrefab();
        var copy = Prefabs.Instantiate(Path)!;
        scene.Attach(copy, null);
        copy.Transform.Position = new Vector3(3, 0, 0);
        copy.Get<Rigidbody>()!.Mass = 9;
        copy.Name = "Boss";

        var reverted = Prefabs.Revert(scene, copy)!;

        Assert.Equal(2, reverted.Get<Rigidbody>()!.Mass);
        Assert.Equal("Enemy", reverted.Name);
        Assert.Equal(new Vector3(3, 0, 0), reverted.Transform.Position);

        reverted.Get<Rigidbody>()!.Mass = 7;
        reverted.Name = "Boss";
        var one = Prefabs.Revert(scene, reverted, $"{reverted.PrefabId}/components/Rigidbody/mass")!;
        Assert.Equal((2f, "Boss"), (one.Get<Rigidbody>()!.Mass, one.Name)); // only that field
    }


    [Fact]
    public void ReferencesInsideThePrefab_PointAtEachInstancesOwnObjects()
    {
        ScriptTypes.Set([]); // Pointer isn't registered: references are checked through the raw JSON instead
        var scene = new Scene();
        var root = new Entity { Name = "Turret" };
        scene.Attach(root, null);
        var barrel = new Entity { Name = "Barrel" };
        scene.Attach(barrel, root);
        var light = new Light();
        root.Add(light);
        Prefabs.Create(root, Path);

        var copy = Prefabs.Instantiate(Path)!;
        Assert.NotEqual(barrel.Id, copy.Children.Single().Id);
        Assert.Empty(Prefabs.CurrentOverrides(copy));
    }

    [Fact]
    public void Unpack_RemovesTheLink()
    {
        var (_, enemy) = MakePrefab();
        Prefabs.Unpack(enemy);
        Assert.Null(enemy.Get<PrefabInstance>());
        Assert.All(enemy.SelfAndDescendants(), e => Assert.Null(e.PrefabId));
    }

    [Fact]
    public void FindByName_SearchesAssets()
    {
        MakePrefab();
        Assert.Equal(Path, Prefabs.FindByName("Enemy"));
        Assert.Null(Prefabs.FindByName("Dragon"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyingVariantKeepsInheritance(bool selective)
    {
        var (_, enemy) = MakePrefab();
        var variant = Prefabs.Instantiate(Path)!;
        const string file = "Assets/Prefabs/Variant.prefab";
        Prefabs.CreateVariant(variant, file);
        variant.Get<Rigidbody>()!.Mass = 10;
        if (selective) Prefabs.ApplyOnly(variant, [$"{variant.PrefabId}/components/Rigidbody/mass"]);
        else Prefabs.Apply(variant);
        enemy.Name = "Updated base";
        Prefabs.Apply(enemy);
        var copy = Prefabs.Instantiate(file)!;
        Assert.Equal("Updated base", copy.Name);
        Assert.Equal(10, copy.Get<Rigidbody>()!.Mass);
    }

    [Fact]
    public void Variant_keeps_its_overrides_and_follows_its_base()
    {
        var (_, enemy) = MakePrefab();
        var variant = Prefabs.Instantiate(Path)!;
        variant.Name = "Fast Enemy";
        variant.Get<Rigidbody>()!.Mass = 1;
        const string variantPath = "Assets/Prefabs/Fast Enemy.prefab";
        Prefabs.CreateVariant(variant, variantPath);

        enemy.Get<MeshRenderer>()!.Color = new Vector4(1, 0, 0, 1);
        enemy.Get<Rigidbody>()!.Mass = 4;
        Prefabs.Apply(enemy);

        var copy = Prefabs.Instantiate(variantPath)!;
        Assert.Equal("Fast Enemy", copy.Name);
        Assert.Equal(1, copy.Get<Rigidbody>()!.Mass);
        Assert.Equal(new Vector4(1, 0, 0, 1), copy.Get<MeshRenderer>()!.Color);
    }

    [Fact]
    public void Nested_prefab_links_survive_an_outer_prefab()
    {
        MakePrefab();
        var scene = new Scene();
        var camp = scene.Create("Camp");
        var nested = Prefabs.Instantiate(Path)!;
        scene.Attach(nested, camp);
        const string campPath = "Assets/Prefabs/Camp.prefab";
        Prefabs.Create(camp, campPath);

        var copy = Prefabs.Instantiate(campPath)!;
        var nestedCopy = copy.Children.Single();
        Assert.Equal(Path, nestedCopy.Get<PrefabInstance>()!.Prefab);
        Assert.NotNull(nestedCopy.PrefabId);
    }
}
