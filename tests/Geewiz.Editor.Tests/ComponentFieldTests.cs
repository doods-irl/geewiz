using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Script fields that hold a component (<c>public Light scope;</c>): the Inspector's slot, saving, copying, prefabs, undo and [FromSelf].</summary>
[Collection("Prefabs")] // ScriptTypes and Prefabs.ProjectRoot are shared
public class ComponentFieldTests : IDisposable
{
    public interface IAlarm { int Rings { get; } }
    public interface IPart { }
    public sealed class PlainPart : IPart { }
    public sealed class ScriptPart : Script, IPart { }

    public sealed class Siren : Script, IAlarm { public int Rings => 3; }

    public sealed class Mount { public string name = ""; public Collider? plate; }

    public sealed class Turret : Script
    {
        public Light? scope;
        [Required] public Rigidbody? barrel;
        public Collider? plate;
        public ILightSource? lamp;
        public IAlarm? alarm;
        public Script? partner;
        public List<Collider> plates = [];
        public Light[] lights = [];
        public Mount mount = new();
    }

    public sealed class SelfFilled : Script
    {
        [FromSelf, Required] public Rigidbody? body;
        [FromSelf] public Light? light;
        [FromChildren] public Light? anyLight;
        [FromChildren] public List<Collider> colliders = [];
        [FromSelf] public Script? other;
        [NonSerialized] public bool readyInStart;
        void Start() => readyInStart = body is not null;
    }

    public sealed class Doomer : Script
    {
        public Entity? target;
        void Update() { if (target is not null) Destroy(target); }
    }

    readonly TempDir _dir = new();
    readonly string? _previous = Prefabs.ProjectRoot;
    readonly EditorContext _editor = new();

    public ComponentFieldTests()
    {
        Prefabs.ProjectRoot = _dir.Path;
        ScriptTypes.Set([typeof(Turret), typeof(SelfFilled), typeof(Siren), typeof(Doomer), typeof(Mount), typeof(PlainPart), typeof(ScriptPart)]);
    }

    public void Dispose()
    {
        Prefabs.ProjectRoot = _previous;
        ScriptTypes.Set([]);
        _dir.Dispose();
    }

    Entity Lamp(string name = "Lamp") => _editor.Scenes.CreateEntity(name, setup: e => e.Add(new Light()));
    Turret Gun(string name = "Gun") => (Turret)_editor.Scenes.CreateEntity(name, setup: e => e.Add(new Turret())).Components.Single();
    FakeGui Draw(object target, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui { EndGestures = setup is not null };
        setup?.Invoke(gui);
        new MemberEditor().DrawAll(gui, _editor, target, m => m.Member.DeclaringType != typeof(Component));
        return gui;
    }

    // ---------------------------------------------------------------- the Inspector

    [Fact]
    public void Slot_SaysTheFieldAndItsType_AndNamesWhatItHolds()
    {
        var turret = Gun();
        Assert.Contains("Light", Draw(turret).Slots["Scope"].Options.Empty);
        Assert.Null(Draw(turret).Slots["Scope"].Name);
        turret.scope = Lamp().Get<Light>();
        Assert.Equal("Lamp (Light)", Draw(turret).Slots["Scope"].Name);
        Draw(turret, g => g.SlotResults["Scope"] = new SlotResult(Reveal: true));
        Assert.Same(turret.scope!.Entity, _editor.Selection.Active);
    }

    [Fact]
    public void Dropping_AnObjectWithTheComponent_SetsIt_ClearingEmptiesIt_AndBothUndo()
    {
        var turret = Gun();
        var lamp = Lamp();
        Draw(turret, g => g.Drop[PrefabCommands.EntityDragKind] = lamp.Id.ToString());
        Assert.Same(lamp.Get<Light>(), turret.scope);
        Draw(turret, g => g.SlotResults["Scope"] = new SlotResult(Cleared: true));
        Assert.Null(turret.scope);
        _editor.Undo.Undo();
        Assert.Same(lamp.Get<Light>(), turret.scope);
        _editor.Undo.Undo();
        Assert.Null(turret.scope);
        _editor.Undo.Redo();
        Assert.Same(lamp.Get<Light>(), turret.scope);
    }

    [Fact]
    public void Dropping_AnObjectWithoutTheComponent_IsRefused_AndSaysWhy()
    {
        var turret = Gun();
        var crate = _editor.Scenes.CreateEntity("Crate");
        var gui = Draw(turret, g => g.Drop[PrefabCommands.EntityDragKind] = crate.Id.ToString());
        Assert.Null(turret.scope);
        var drop = Assert.Single(gui.Slots["Scope"].Options.Drops);
        Assert.False(drop.Accepts(crate.Id.ToString()));
        Assert.Equal("Crate has no Light.", drop.WhyNot!(crate.Id.ToString()));
        Assert.NotNull(drop.WhyNot("nonsense"));
        Assert.DoesNotContain(gui.Slots["Scope"].Options.Items!(), i => i.Label.Contains("Crate"));
    }

    [Fact]
    public void Picking_OffersEachOneOfAnObjectWithSeveral()
    {
        var turret = Gun();
        var box = _editor.Scenes.CreateEntity("Box", setup: e => { e.Add(new Collider()); e.Add(new Collider()); });
        var items = Draw(turret).Slots["Plate"].Options.Items!();
        Assert.Equal(["Box (Collider)", "Box (Collider 2)"], items.Select(i => i.Label));
        Draw(turret, g => g.SlotResults["Plate"] = new SlotResult(Chosen: items[1].Value));
        Assert.Same(box.Components[1], turret.plate);
    }

    [Fact]
    public void Required_WarnsWhileEmptyOrRemoved_AndNotOnceSet()
    {
        var turret = Gun();
        bool Warns() => ComponentChecks.Problems(turret).Any(p => p.Message == "Barrel is required.");
        Assert.True(Warns());
        var barrel = _editor.Scenes.CreateEntity("Barrel", setup: e => e.Add(new Rigidbody()));
        turret.barrel = barrel.Get<Rigidbody>();
        Assert.False(Warns());
        _editor.Scenes.RemoveComponent(barrel, turret.barrel!);
        Assert.True(Warns());
        Assert.Null(Draw(turret).Slots["Barrel"].Name);
        _editor.Undo.Undo();
        Assert.False(Warns());
    }

    // ---------------------------------------------------------------- which types

    [Fact]
    public void Interfaces_HoldComponents_OnlyWhenNothingElseImplementsThem()
    {
        Assert.True(ComponentReferences.IsReference(typeof(ILightSource)));
        Assert.True(ComponentReferences.IsReference(typeof(IAlarm)));
        Assert.False(ComponentReferences.IsReference(typeof(IPart)));   // a plain class implements it: the project's own data, as before
        Assert.False(ComponentReferences.IsReference(typeof(IDisposable)));
        Assert.False(ScriptTypes.IsUserType(typeof(IAlarm)));
        Assert.True(ScriptTypes.IsUserType(typeof(IPart)));
    }

    // ---------------------------------------------------------------- saving and copying

    /// <summary>A turret with every kind of field pointing at something on "Rig" (which has two colliders).</summary>
    (Turret Turret, Entity Rig) Full()
    {
        var turret = Gun();
        var rig = _editor.Scenes.CreateEntity("Rig", setup: e =>
        {
            e.Add(new Light()); e.Add(new Rigidbody()); e.Add(new Collider()); e.Add(new Collider()); e.Add(new Siren());
        });
        Point(turret, rig);
        return (turret, rig);
    }

    static void Point(Turret turret, Entity rig)
    {
        var colliders = rig.Components.OfType<Collider>().ToArray();
        turret.scope = rig.Get<Light>();
        turret.barrel = rig.Get<Rigidbody>();
        turret.plate = colliders[1];
        turret.lamp = rig.Get<Light>();
        turret.alarm = rig.Get<Siren>();
        turret.partner = rig.Get<Siren>();
        turret.plates = [colliders[1], colliders[0]];
        turret.lights = [rig.Get<Light>()!];
        turret.mount = new Mount { name = "left", plate = colliders[1] };
    }

    static void AssertPointsAt(Turret turret, Entity rig)
    {
        var colliders = rig.Components.OfType<Collider>().ToArray();
        Assert.Same(rig.Get<Light>(), turret.scope);
        Assert.Same(rig.Get<Rigidbody>(), turret.barrel);
        Assert.Same(colliders[1], turret.plate);
        Assert.Same(rig.Get<Light>(), turret.lamp);
        Assert.Same(rig.Get<Siren>(), turret.alarm);
        Assert.Same(rig.Get<Siren>(), turret.partner);
        Assert.Equal([colliders[1], colliders[0]], turret.plates);
        Assert.Equal([rig.Get<Light>()!], turret.lights);
        Assert.Same(colliders[1], turret.mount.plate);
    }

    [Fact]
    public void SavedAndLoaded_PointsAtTheLoadedScenesComponents()
    {
        var (_, rig) = Full();
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(_editor.Scenes.Active));
        AssertPointsAt(loaded.Active<Turret>().Single(), loaded.Find(rig.Id)!);
        var play = SceneFile.Copy(_editor.Scenes.Active);
        AssertPointsAt(play.Active<Turret>().Single(), play.Find(rig.Id)!);
    }

    [Fact]
    public void ADeletedTarget_LoadsAsNull_AndUndoingTheDeleteBringsItBack()
    {
        var (turret, rig) = Full();
        _editor.Scenes.Delete([rig]);
        Assert.Null(Draw(turret).Slots["Scope"].Name);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(_editor.Scenes.Active)).Active<Turret>().Single();
        Assert.Null(loaded.scope);
        Assert.Null(loaded.alarm);
        Assert.Equal([null, null], loaded.plates);
        _editor.Undo.Undo();
        AssertPointsAt(turret, rig);
    }

    [Fact]
    public void OldScenes_ThatSavedTheWholeComponent_ReadAsNull()
    {
        var scene = SceneFile.Deserialize("""{"roots":[{"name":"E","components":[{"type":"Script","script":"Turret","fields":{"scope":{"intensity":3},"plates":[{}]}}]}]}""");
        var turret = scene.Active<Turret>().Single();
        Assert.Null(turret.scope);
        Assert.Equal([null], turret.plates);
    }

    [Fact]
    public void Duplicating_FollowsTheCopies_AndKeepsWhatIsOutside()
    {
        var (turret, rig) = Full();
        var copies = _editor.Scenes.Duplicate([turret.Entity!, rig]);
        AssertPointsAt(copies[0].Get<Turret>()!, copies[1]);
        AssertPointsAt(turret, rig);
        var alone = _editor.Scenes.Duplicate([turret.Entity!]).Single();
        AssertPointsAt(alone.Get<Turret>()!, rig);
    }

    [Fact]
    public void Prefabs_PointInsideThemselves_AndSurviveRefreshes()
    {
        var (turret, rig) = Full();
        var scene = _editor.Scenes.Active;
        _editor.Scenes.SetParent([rig], turret.Entity);
        const string path = "Assets/Prefabs/Turret.prefab";
        Prefabs.Create(turret.Entity!, path);
        Assert.Empty(Prefabs.CurrentOverrides(turret.Entity!));

        var placed = Prefabs.Instantiate(path)!;
        scene.Attach(placed, null);
        ComponentConverter.ResolveEntityReferences(scene);
        AssertPointsAt(placed.Get<Turret>()!, placed.Children.Single());

        // Another object points into the copy; the copy is rebuilt when its prefab changes, and the pointer follows.
        var watcher = Gun("Watcher");
        Point(watcher, placed.Children.Single());
        placed.Get<Turret>()!.plate = placed.Children.Single().Components.OfType<Collider>().First();
        Assert.Equal("[components/Script:Turret/fields/plate]", $"[{string.Join(",", Prefabs.CurrentOverrides(placed).Keys.Select(k => k[(k.IndexOf('/') + 1)..]).Where(k => !k.StartsWith("transform")))}]");
        var reverted = Prefabs.Revert(scene, placed)!;
        Assert.Same(placed, reverted); // changed in place, so whatever holds the copy still does
        AssertPointsAt(reverted.Get<Turret>()!, reverted.Children.Single());
        AssertPointsAt(watcher, reverted.Children.Single());

        var file = Path.Combine(_dir.Path, "saved.scene");
        SceneFile.Save(scene, file);
        var loaded = SceneFile.Load(file);
        AssertPointsAt(loaded.Find(watcher.Entity!.Id)!.Get<Turret>()!, loaded.Find(reverted.Children.Single().Id)!);
    }

    [Fact]
    public void ResettingTheTarget_KeepsTheReference()
    {
        var turret = Gun();
        var lamp = Lamp();
        var before = turret.scope = lamp.Get<Light>();
        ComponentMenu.Reset(_editor, lamp, before!);
        Assert.NotSame(before, turret.scope);
        Assert.Same(lamp.Get<Light>(), turret.scope);
        _editor.Undo.Undo();
        Assert.Same(before, turret.scope);
    }

    // ---------------------------------------------------------------- in the game

    [Fact]
    public void InTheGame_ADestroyedObjectOrRemovedComponent_ReadsAsNull()
    {
        var (turret, rig) = Full();
        var scene = _editor.Scenes.Active;
        using var runner = new ScriptRunner(scene);
        rig.Remove(turret.barrel!);
        Assert.Null(turret.barrel);
        Assert.NotNull(turret.scope);
        scene.Create("Doom").Add(new Doomer { target = rig });
        runner.Tick(0.02f);
        Assert.Null(turret.scope);
        Assert.Null(turret.alarm);
        Assert.Null(turret.mount.plate);
        Assert.Equal([null, null], turret.plates);
    }

    [Fact]
    public void FromSelf_FillsBeforeStart_AndLeavesWhatWasChosen()
    {
        var scene = _editor.Scenes.Active;
        var chosen = Lamp("Chosen").Get<Light>();
        var ship = _editor.Scenes.CreateEntity("Ship", setup: e => { e.Add(new Rigidbody()); e.Add(new Collider()); e.Add(new SelfFilled { anyLight = chosen }); e.Add(new Siren()); });
        var nose = _editor.Scenes.CreateEntity("Nose", ship, e => { e.Add(new Light()); e.Add(new Collider()); });
        var script = ship.Get<SelfFilled>()!;
        Assert.DoesNotContain(ComponentChecks.Problems(script), p => p.Message.Contains("required"));
        var slot = Draw(script).Slots["Body"];
        Assert.Equal("Ship (Rigidbody)", slot.Name);
        Assert.False(slot.Options.CanClear);
        Assert.Null(script.body);   // the editor only shows it: nothing is written into the scene

        using var runner = new ScriptRunner(scene);
        runner.Tick(0.02f);
        Assert.True(script.readyInStart);
        Assert.Same(ship.Get<Rigidbody>(), script.body);
        Assert.Null(script.light);   // only a child has one
        Assert.Same(chosen, script.anyLight);
        Assert.Equal([ship.Get<Collider>()!, nose.Get<Collider>()!], script.colliders);
        Assert.Same(ship.Get<Siren>(), script.other);   // not itself

        // Added while playing: filled before its Start too.
        var late = scene.Create("Late");
        late.Add(new Rigidbody());
        var second = (SelfFilled)late.Add(new SelfFilled());
        scene.Create("Bulb", late).Add(new Light());
        runner.Tick(0.02f);
        Assert.True(second.readyInStart);
        Assert.Same(late.Children.Single().Get<Light>(), second.anyLight);
    }

    [Fact]
    public void FromSelf_WithNothingToFind_IsStillRequired()
    {
        var script = (SelfFilled)_editor.Scenes.CreateEntity("Bare", setup: e => e.Add(new SelfFilled())).Components.Single();
        Assert.Contains(ComponentChecks.Problems(script), p => p.Message == "Body is required.");
    }
}
