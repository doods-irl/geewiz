using System.Numerics;
using System.Text.Json;

namespace Geewiz.Editor.Tests;

// ---------------------------------------------------------------- a modular gun, as a project might write it

public abstract class GunAction
{
    public string label = "";
    public virtual void Run() { }
}

[InspectorName("Kick Back")]
public sealed class Recoil : GunAction
{
    public float amount = 1;
    public float duration = 0.1f;
    public override string ToString() => $"{amount:0.#} over {duration:0.##}s";
}

public sealed class SpawnObject : GunAction
{
    public string prefab = "";
    public Vector3 offset;
    public Entity? parent;
}

public sealed class Burst : GunAction
{
    public int shots = 3;
    public List<GunAction> each = [];          // actions nested inside an action
}

public sealed class Tuning
{
    public float spread = 2;
    public List<GunAction> onEmpty = [];
}

public sealed class NeedsArguments : GunAction
{
    public int value;
    public NeedsArguments(int value) => this.value = value;
}

public sealed class Looping : GunAction
{
    public Looping? again;
}

public sealed class Gun : Script
{
    public List<GunAction> actions = [];
    public GunAction[] spare = [];
    public Tuning? tuning;
    public List<float> numbers = [1, 2, 3];
    public List<Entity> targets = [];
    public GunAction? lead;
}

// Pieces that share nothing: a list names the ones it accepts.
public sealed class Kick
{
    public Vector2 pitch;
    public Vector2 yaw;
    public Vector2 spin;
}

public sealed class MuzzleFlash
{
    public string prefab = "Flash";
    public float size = 1;
}

public sealed class EjectCase
{
    public int count = 1;
}

public sealed class Rifle : Script
{
    [Accepts(typeof(Kick), typeof(MuzzleFlash), typeof(EjectCase))] public List<object> custom = [];
    [Accepts(typeof(Kick), typeof(MuzzleFlash))] public object? first;
    [Accepts(typeof(EjectCase))] public List<object> cases = [];
    [Accepts(typeof(string))] public List<GunAction> wrong = [];            // doesn't fit: ignored
}

public sealed class Loadout : DataAsset
{
    public List<GunAction> actions = [];
}

/// <summary>Fields and lists that hold the project's own classes, including ones that stand for a base class: saved with their types and loaded as the same things.</summary>
[Collection("Prefabs")] // ScriptTypes is global
public class PolymorphicListTests : IDisposable
{
    public PolymorphicListTests()
    {
        ScriptTypes.Set([typeof(Gun), typeof(Loadout), typeof(GunAction), typeof(Recoil), typeof(SpawnObject), typeof(Burst), typeof(Tuning), typeof(NeedsArguments), typeof(Looping), typeof(Rifle), typeof(Kick), typeof(MuzzleFlash), typeof(EjectCase)]);
    }

    public void Dispose() => ScriptTypes.Set([]);

    static (Scene Scene, Gun Gun) Make(Action<Gun>? setup = null)
    {
        var scene = new Scene { Name = "Armoury" };
        var entity = new Entity { Name = "Rifle" };
        var gun = new Gun();
        setup?.Invoke(gun);
        entity.Add(gun);
        scene.Attach(entity, null);
        return (scene, gun);
    }

    static Gun RoundTrip(Gun gun, out string json)
    {
        json = SceneFile.Serialize(gun.Entity!.Scene!);
        var loaded = SceneFile.Deserialize(json);
        return loaded.All().Select(e => e.Get<Gun>()).OfType<Gun>().First();
    }

    // ---------------------------------------------------------------- what counts as the project's own

    [Fact]
    public void TheProjectsClasses_AreRecognised_AndOthersAreNot()
    {
        Assert.True(ScriptTypes.IsUserType(typeof(GunAction)));
        Assert.True(ScriptTypes.IsUserType(typeof(Recoil)));
        Assert.True(ScriptTypes.IsUserType(typeof(Tuning)));
        Assert.False(ScriptTypes.IsUserType(typeof(string)));
        Assert.False(ScriptTypes.IsUserType(typeof(Gun)));            // a script
        Assert.False(ScriptTypes.IsUserType(typeof(Loadout)));        // a data asset
        Assert.False(ScriptTypes.IsUserType(typeof(Entity)));
        Assert.False(ScriptTypes.IsUserType(typeof(Curve)));          // the engine's own
        Assert.False(ScriptTypes.IsUserType(typeof(List<GunAction>)));
    }

    [Fact]
    public void WhatCanStandInForABaseClass_IsEveryConcreteClassThatExtendsIt()
    {
        Assert.Equal(["Burst", "Looping", "NeedsArguments", "Recoil", "SpawnObject"], ScriptTypes.DerivedTypes(typeof(GunAction)).Select(t => t.Name));
        Assert.Equal([typeof(Recoil)], ScriptTypes.DerivedTypes(typeof(Recoil)));          // a class with nothing under it is just itself
        Assert.True(ScriptTypes.IsPolymorphic(typeof(GunAction)));
        Assert.False(ScriptTypes.IsPolymorphic(typeof(Recoil)));
        Assert.False(ScriptTypes.IsPolymorphic(typeof(Tuning)));
        Assert.Same(typeof(SpawnObject), ScriptTypes.FindDerived("SpawnObject", typeof(GunAction)));
        Assert.Null(ScriptTypes.FindDerived("Nothing", typeof(GunAction)));
        Assert.Null(ScriptTypes.FindDerived("Tuning", typeof(GunAction)));                   // not a gun action
    }

    [Fact]
    public void ClassesHaveFriendlyNames_FromTheirAttributeOrTheirName()
    {
        Assert.Equal("Kick Back", ScriptTypes.DisplayName(typeof(Recoil)));
        Assert.Equal("Spawn Object", ScriptTypes.DisplayName(typeof(SpawnObject)));
        Assert.Equal("Needs Arguments", ScriptTypes.DisplayName(typeof(NeedsArguments)));
    }

    // ---------------------------------------------------------------- saving and loading

    [Fact]
    public void AListOfDifferentClasses_ComesBackAsTheSameClasses_InTheSameOrder()
    {
        var (_, gun) = Make(g => g.actions =
        [
            new Recoil { amount = 2.5f, duration = 0.2f, label = "kick" },
            new SpawnObject { prefab = "Assets/Flash.prefab", offset = new Vector3(0, 0.1f, -1.2f) },
            new Recoil { amount = 0.5f },
        ]);

        var loaded = RoundTrip(gun, out var json);

        Assert.Equal(3, loaded.actions.Count);
        var first = Assert.IsType<Recoil>(loaded.actions[0]);
        Assert.Equal((2.5f, 0.2f, "kick"), (first.amount, first.duration, first.label));
        var spawn = Assert.IsType<SpawnObject>(loaded.actions[1]);
        Assert.Equal("Assets/Flash.prefab", spawn.prefab);
        Assert.Equal(new Vector3(0, 0.1f, -1.2f), spawn.offset);
        Assert.Equal(0.5f, Assert.IsType<Recoil>(loaded.actions[2]).amount);
        Assert.Contains("\"$type\": \"Recoil\"", json);
        Assert.Contains("\"$type\": \"SpawnObject\"", json);
    }

    [Fact]
    public void ItemsKeepTheirOwnValues_NotTheirNeighbours()
    {
        var (_, gun) = Make(g => g.actions = [new Recoil { amount = 1 }, new Recoil { amount = 9 }]);
        var loaded = RoundTrip(gun, out _);
        Assert.Equal([1f, 9f], loaded.actions.Cast<Recoil>().Select(r => r.amount));
        Assert.NotSame(loaded.actions[0], loaded.actions[1]);
    }

    [Fact]
    public void ActionsInsideActions_AreSavedToo()
    {
        var (_, gun) = Make(g => g.actions = [new Burst { shots = 5, each = [new Recoil { amount = 3 }, new SpawnObject { prefab = "x" }] }]);
        var burst = Assert.IsType<Burst>(RoundTrip(gun, out _).actions[0]);
        Assert.Equal(5, burst.shots);
        Assert.Equal(["Recoil", "SpawnObject"], burst.each.Select(a => a.GetType().Name));
        Assert.Equal(3, ((Recoil)burst.each[0]).amount);
    }

    [Fact]
    public void AnObjectHoldingAList_IsSaved_WithoutATypeWhenOnlyOneClassFits()
    {
        var (_, gun) = Make(g => g.tuning = new Tuning { spread = 7, onEmpty = [new Recoil { amount = 4 }] });
        var loaded = RoundTrip(gun, out var json);
        Assert.Equal(7, loaded.tuning!.spread);
        Assert.Equal(4, ((Recoil)loaded.tuning.onEmpty[0]).amount);
        Assert.DoesNotContain("\"$type\": \"Tuning\"", json);   // nothing else could be there
    }

    [Fact]
    public void AnArray_AndASingleField_HoldingABaseClass_WorkLikeAList()
    {
        var (_, gun) = Make(g => { g.spare = [new SpawnObject { prefab = "a" }, new Recoil()]; g.lead = new Recoil { amount = 8 }; });
        var loaded = RoundTrip(gun, out _);
        Assert.Equal(["SpawnObject", "Recoil"], loaded.spare.Select(a => a.GetType().Name));
        Assert.Equal(8, Assert.IsType<Recoil>(loaded.lead).amount);
    }

    [Fact]
    public void EmptyNullAndPlainLists_StillWork()
    {
        var (_, gun) = Make(g => { g.actions = []; g.tuning = null; g.lead = null; g.numbers = [4, 5]; });
        var loaded = RoundTrip(gun, out _);
        Assert.Empty(loaded.actions);
        Assert.Null(loaded.tuning);
        Assert.Null(loaded.lead);
        Assert.Equal([4f, 5f], loaded.numbers);
    }

    [Fact]
    public void ObjectsInTheScene_CanBePointedAtFromInsideAnItem_AndFromAListOfThem()
    {
        var scene = new Scene();
        var muzzle = new Entity { Name = "Muzzle" };
        var other = new Entity { Name = "Other" };
        var holder = new Entity { Name = "Rifle" };
        var gun = new Gun { actions = [new SpawnObject { parent = muzzle }], targets = [other, null!, muzzle] };
        holder.Add(gun);
        scene.Attach(muzzle, null);
        scene.Attach(other, null);
        scene.Attach(holder, null);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var result = loaded.All().First(e => e.Name == "Rifle").Get<Gun>()!;

        Assert.Equal("Muzzle", ((SpawnObject)result.actions[0]).parent?.Name);
        Assert.Equal(["Other", null, "Muzzle"], result.targets.Select(t => t?.Name));
        Assert.Same(loaded.All().First(e => e.Name == "Muzzle"), ((SpawnObject)result.actions[0]).parent);
    }

    [Fact]
    public void AClassThatNoLongerExists_LosesOnlyItsItem_WithAWarning()
    {
        var (scene, gun) = Make(g => g.actions = [new Recoil { amount = 1 }, new SpawnObject { prefab = "gone" }, new Recoil { amount = 3 }]);
        var json = SceneFile.Serialize(scene).Replace("\"$type\": \"SpawnObject\"", "\"$type\": \"DeletedClass\"");

        var result = SceneFile.Deserialize(json).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();

        Assert.Equal([1f, 3f], result.actions.Cast<Recoil>().Select(r => r.amount));
    }

    [Fact]
    public void AnItemThatDoesNotSayWhatItIs_IsLeftOut_WhenSeveralClassesFit()
    {
        var json = SceneFile.Serialize(Make(g => g.actions = [new Recoil(), new Recoil { amount = 2 }]).Scene).Replace("\"$type\": \"Recoil\",", "");
        var result = SceneFile.Deserialize(json).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();
        Assert.Empty(result.actions);
    }

    [Fact]
    public void AClassNeedingConstructorArguments_IsLeftOutWithoutBreakingTheRest()
    {
        var (scene, _) = Make(g => g.actions = [new Recoil { amount = 6 }]);
        var json = SceneFile.Serialize(scene).Replace("\"actions\": [", "\"actions\": [ { \"$type\": \"NeedsArguments\", \"value\": 4 },");
        var result = SceneFile.Deserialize(json).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();
        Assert.Equal([6f], result.actions.Cast<Recoil>().Select(r => r.amount));
    }

    [Fact]
    public void ItemsThatHoldEachOtherInALoop_AreNotSaved_ButTheSceneStillSaves()
    {
        var loop = new Looping();
        loop.again = loop;
        var (scene, gun) = Make(g => { g.actions = [loop]; g.numbers = [9]; });

        var json = SceneFile.Serialize(scene);
        var result = SceneFile.Deserialize(json).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();

        Assert.Equal([9f], result.numbers);            // the rest of the script is intact
        Assert.Empty(result.actions);
    }

    [Fact]
    public void FilesFromBeforeAFieldExisted_KeepItsDefault()
    {
        var (scene, _) = Make();
        var json = SceneFile.Serialize(scene);
        using var doc = JsonDocument.Parse(json);
        var stripped = json.Replace("\"actions\": [],", "");
        var result = SceneFile.Deserialize(stripped).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();
        Assert.NotNull(result.actions);
        Assert.Empty(result.actions);
    }

    [Fact]
    public void ADataAsset_HoldsTheSameKindOfList()
    {
        var root = Path.Combine(Path.GetTempPath(), "geewiz-poly-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Assets"));
        var previous = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = root;
        try
        {
            var asset = new Loadout { actions = [new Recoil { amount = 2 }, new SpawnObject { prefab = "p" }] };
            Assert.True(DataAssets.Save(asset, "Assets/Loadout.asset", out var error), error);
            Assert.Contains("\"$type\": \"SpawnObject\"", File.ReadAllText(Path.Combine(root, "Assets", "Loadout.asset")));

            DataAssets.Clear();
            var loaded = DataAssets.Load<Loadout>("Assets/Loadout.asset")!;
            Assert.Equal(["Recoil", "SpawnObject"], loaded.actions.Select(a => a.GetType().Name));
            Assert.Equal(2, ((Recoil)loaded.actions[0]).amount);
        }
        finally
        {
            DataAssets.ProjectRoot = previous;
            DataAssets.Clear();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PlayingACopy_KeepsEveryItem()
    {
        var (scene, gun) = Make(g => g.actions = [new Recoil { amount = 5 }, new Burst { each = [new Recoil { amount = 1 }] }]);
        var copy = SceneFile.Copy(scene).All().Select(e => e.Get<Gun>()).OfType<Gun>().First();
        Assert.Equal(["Recoil", "Burst"], copy.actions.Select(a => a.GetType().Name));
        Assert.NotSame(gun.actions[0], copy.actions[0]);                          // a copy, not the same objects
    }

    // ---------------------------------------------------------------- lists that say what they accept

    static Rifle RoundTripRifle(Rifle rifle, out string json)
    {
        var scene = new Scene();
        var entity = new Entity { Name = "R" };
        entity.Add(rifle);
        scene.Attach(entity, null);
        json = SceneFile.Serialize(scene);
        return SceneFile.Deserialize(json).All().Select(e => e.Get<Rifle>()).OfType<Rifle>().First();
    }

    [Fact]
    public void AListOfObject_HoldsClassesThatShareNothing_AndKeepsOrderAndValues()
    {
        var rifle = new Rifle
        {
            custom =
            [
                new Kick { pitch = new Vector2(1, 2), yaw = new Vector2(3, 4), spin = new Vector2(5, 6) },
                new MuzzleFlash { prefab = "Big", size = 2.5f },
                new EjectCase { count = 3 },
                new Kick { pitch = new Vector2(-1, 0) },
            ],
        };

        var loaded = RoundTripRifle(rifle, out var json);

        Assert.Equal(["Kick", "MuzzleFlash", "EjectCase", "Kick"], loaded.custom.Select(o => o.GetType().Name));
        var kick = (Kick)loaded.custom[0];
        Assert.Equal((new Vector2(1, 2), new Vector2(3, 4), new Vector2(5, 6)), (kick.pitch, kick.yaw, kick.spin));
        Assert.Equal(("Big", 2.5f), (((MuzzleFlash)loaded.custom[1]).prefab, ((MuzzleFlash)loaded.custom[1]).size));
        Assert.Equal(3, ((EjectCase)loaded.custom[2]).count);
        Assert.Equal(new Vector2(-1, 0), ((Kick)loaded.custom[3]).pitch);
        Assert.Contains("\"$type\": \"MuzzleFlash\"", json);
    }

    [Fact]
    public void ASingleObjectField_HoldsOneOfTheAcceptedClasses()
    {
        var loaded = RoundTripRifle(new Rifle { first = new MuzzleFlash { size = 4 } }, out _);
        Assert.Equal(4, Assert.IsType<MuzzleFlash>(loaded.first).size);
        Assert.Null(RoundTripRifle(new Rifle(), out _).first);
    }

    [Fact]
    public void AClassMissingFromAnObjectList_LosesOnlyItself()
    {
        var rifle = new Rifle { custom = [new Kick { pitch = new Vector2(7, 7) }, new EjectCase { count = 2 }, new Kick { yaw = new Vector2(8, 8) }] };
        var scene = new Scene();
        var entity = new Entity { Name = "R" };
        entity.Add(rifle);
        scene.Attach(entity, null);
        var json = SceneFile.Serialize(scene).Replace("\"$type\": \"EjectCase\"", "\"$type\": \"Vanished\"");
        var loaded = SceneFile.Deserialize(json).All().Select(e => e.Get<Rifle>()).OfType<Rifle>().First();
        Assert.Equal(["Kick", "Kick"], loaded.custom.Select(o => o.GetType().Name));
    }
}
