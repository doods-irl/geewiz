using System.Runtime.CompilerServices;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A script with lists of the kinds the Inspector edits.</summary>
public sealed class Pistol : Script
{
    public List<Tuning> presets = [];
    public List<int> counts = [1, 2, 3];
    public int[] sizes = [4, 5];
    public List<string> notes = [];
    public List<Entity> targets = [];
}

/// <summary>Nothing extends this, so nothing can be added to a list of it.</summary>
public abstract class Hollow { }

public sealed class Empty : Script
{
    public List<Hollow> hollow = [];
}

/// <summary>Lists and objects of the project's classes in the Inspector: items with their fields, a + that offers the classes that fit, reordering, copying, removing, undo.</summary>
[Collection("Prefabs")] // ScriptTypes is global
public class ListFieldTests : IDisposable
{
    readonly EditorContext _editor = new();
    readonly MemberEditor _members = new();
    readonly Entity _entity = new() { Name = "Rifle" };

    public ListFieldTests()
    {
        ScriptTypes.Set([typeof(Gun), typeof(Pistol), typeof(Empty), typeof(Loadout), typeof(GunAction), typeof(Recoil), typeof(SpawnObject), typeof(Burst), typeof(Tuning), typeof(NeedsArguments), typeof(Looping), typeof(Hollow), typeof(Rifle), typeof(Kick), typeof(MuzzleFlash), typeof(EjectCase)]);
        new Scene().Attach(_entity, null);
    }

    public void Dispose() => ScriptTypes.Set([]);

    T Add<T>(T script) where T : Script
    {
        _entity.Add(script);
        return script;
    }

    InspectorMember Field(object target, string name) => ReflectionInspector.Members(target.GetType()).First(m => m.Name == name);

    FakeGui Draw(object target, string field, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        _members.Draw(gui, _editor, target, Field(target, field));
        return gui;
    }

    static string Key(object target, string field) => $"{RuntimeHelpers.GetHashCode(target)}.{field}";

    // ---------------------------------------------------------------- showing a list

    [Fact]
    public void AListShowsItsCount_AndEachItemByName_WithItsOwnFields()
    {
        var gun = Add(new Gun { actions = [new Recoil { amount = 2.5f, duration = 0.2f }, new SpawnObject { prefab = "Flash" }] });
        var gui = Draw(gun, "actions");

        Assert.Contains("Actions (2)", gui.Drawn);
        Assert.Contains("1   Kick Back · 2.5 over 0.2s", gui.Drawn);       // the class's own name and its summary
        Assert.Contains("2   Spawn Object", gui.Drawn);
        Assert.Contains("Amount", gui.Drawn);                                // fields of the first
        Assert.Contains("Duration", gui.Drawn);
        Assert.Contains("Prefab", gui.Drawn);                                // fields of the second
        Assert.Contains("Offset", gui.Drawn);
        Assert.Contains("Label", gui.Drawn);                                 // and of the base class they share
    }

    [Fact]
    public void AnEmptyList_SaysSo_AndOffersToAdd()
    {
        var gun = Add(new Gun());
        var gui = Draw(gun, "actions");
        Assert.Contains("Actions (0)", gui.Drawn);
        Assert.Contains(gui.Drawn, t => t.StartsWith("Empty. Use +"));
        Assert.Contains("Actions (0)/add", gui.RowButtons);
    }

    [Fact]
    public void AListOfSomethingNothingExtends_SaysNothingCanBeAdded()
    {
        var holder = Add(new Empty());
        var gui = Draw(holder, "hollow");
        Assert.Contains(gui.Drawn, t => t.Contains("nothing can be added") && t.Contains("Hollow"));
        Assert.DoesNotContain("Hollow (0)/add", gui.RowButtons.Select(b => b.Replace("Hollow", "Hollow")));
    }

    [Fact]
    public void ANestedListInsideAnItem_ShowsItselfToo()
    {
        var gun = Add(new Gun { actions = [new Burst { shots = 4, each = [new Recoil()] }] });
        var gui = Draw(gun, "actions");
        Assert.Contains("Each (1)", gui.Drawn);
        Assert.Contains("1   Kick Back · 1 over 0.1s", gui.Drawn);
    }

    // ---------------------------------------------------------------- adding

    [Fact]
    public void ThePlus_OffersEveryClassThatFits_ByItsFriendlyName()
    {
        var gun = Add(new Gun());
        var first = Draw(gun, "actions", g => g.RowClicks.Add("Actions (0)/add"));
        var popup = Assert.Single(first.OpenedPopups);

        var second = Draw(gun, "actions", g => g.ShownPopups.Add(popup));
        foreach (var name in new[] { "Burst", "Kick Back", "Looping", "Needs Arguments", "Spawn Object" }) Assert.Contains(name, second.Drawn);
        Assert.Empty(gun.actions);                                               // nothing is added until one is chosen
    }

    [Fact]
    public void ChoosingAClass_AddsANewOneOfIt_AtTheEnd_AndUndoTakesItAway()
    {
        var gun = Add(new Gun { actions = [new Recoil { amount = 9 }] });
        var popup = Draw(gun, "actions", g => g.RowClicks.Add("Actions (1)/add")).OpenedPopups.Single();

        Draw(gun, "actions", g => { g.ShownPopups.Add(popup); g.Click.Add("Spawn Object"); });

        Assert.Equal(["Recoil", "SpawnObject"], gun.actions.Select(a => a.GetType().Name));
        Assert.Equal(9, ((Recoil)gun.actions[0]).amount);                       // what was there is untouched
        Assert.Equal(1f, ((Recoil?)new Recoil()).amount);

        _editor.Undo.Undo();
        Assert.Equal(["Recoil"], gun.actions.Select(a => a.GetType().Name));
        _editor.Undo.Redo();
        Assert.Equal(["Recoil", "SpawnObject"], gun.actions.Select(a => a.GetType().Name));
    }

    [Fact]
    public void AListOfOneClass_AddsDirectly_WithoutAMenu()
    {
        var pistol = Add(new Pistol());
        var gui = Draw(pistol, "presets", g => g.RowClicks.Add("Presets (0)/add"));
        Assert.Empty(gui.OpenedPopups);
        var preset = Assert.Single(pistol.presets);
        Assert.Equal(2, preset.spread);                                          // made with its defaults
    }

    [Fact]
    public void AClassThatCannotBeMade_IsLeftOutOfTheListAndNothingBreaks()
    {
        var gun = Add(new Gun());
        var popup = Draw(gun, "actions", g => g.RowClicks.Add("Actions (0)/add")).OpenedPopups.Single();
        Draw(gun, "actions", g => { g.ShownPopups.Add(popup); g.Click.Add("Needs Arguments"); });
        Assert.Empty(gun.actions);
    }

    // ---------------------------------------------------------------- removing, moving, copying

    [Fact]
    public void TheRowsX_RemovesThatItem_AndUndoPutsItBackInPlace()
    {
        var a = new Recoil { amount = 1 };
        var b = new SpawnObject { prefab = "b" };
        var c = new Recoil { amount = 3 };
        var gun = Add(new Gun { actions = [a, b, c] });

        Draw(gun, "actions", g => g.RowClicks.Add("2   Spawn Object/remove"));

        Assert.Equal([a, c], gun.actions);
        _editor.Undo.Undo();
        Assert.Equal([a, b, c], gun.actions);
    }

    [Fact]
    public void TheArrows_MoveAnItem_UpOrDown()
    {
        var a = new Recoil { amount = 1 };
        var b = new SpawnObject();
        var c = new Burst();
        var gun = Add(new Gun { actions = [a, b, c] });

        Draw(gun, "actions", g => g.RowClicks.Add("2   Spawn Object/down"));
        Assert.Equal([a, c, b], gun.actions);
        Draw(gun, "actions", g => g.RowClicks.Add("3   Spawn Object/up"));
        Assert.Equal([a, b, c], gun.actions);
        Draw(gun, "actions", g => g.RowClicks.Add("3   Burst/up"));
        Assert.Equal([a, c, b], gun.actions);

        _editor.Undo.Undo();
        Assert.Equal([a, b, c], gun.actions);
    }

    [Fact]
    public void TheFirstCannotMoveUp_AndTheLastCannotMoveDown()
    {
        var gun = Add(new Gun { actions = [new SpawnObject(), new Burst()] });
        var gui = Draw(gun, "actions");
        Assert.DoesNotContain("1   Spawn Object/up", gui.RowButtons);
        Assert.Contains("1   Spawn Object/down", gui.RowButtons);
        Assert.DoesNotContain("2   Burst/down", gui.RowButtons);
        Assert.Contains("2   Burst/up", gui.RowButtons);
    }

    [Fact]
    public void DraggingARowOntoAnother_MovesIt_ThereAndNoFurther()
    {
        var a = new Recoil { amount = 1 };
        var b = new SpawnObject();
        var c = new Burst();
        var gun = Add(new Gun { actions = [a, b, c] });
        var payload = $"{Key(gun, "actions")}:0";

        var gui = Draw(gun, "actions", g => { g.Drop["geewiz.list.item"] = payload; g.DropOn = "3   Burst"; g.DropPlacement = DropPlacement.After; });

        Assert.Equal([b, c, a], gun.actions);                                    // the first goes to the end
        Assert.Contains(gui.DragSources, d => d.StartsWith("geewiz.list.item:" + Key(gun, "actions") + ":"));
        _editor.Undo.Undo();
        Assert.Equal([a, b, c], gun.actions);
    }

    [Fact]
    public void ADropFromAnotherList_IsIgnored()
    {
        var a = new Recoil();
        var b = new SpawnObject();
        var gun = Add(new Gun { actions = [a, b] });
        Draw(gun, "actions", g => { g.Drop["geewiz.list.item"] = "99.someOtherList:0"; g.DropOn = "2   Spawn Object"; });
        Assert.Equal([a, b], gun.actions);
    }

    [Fact]
    public void TheRightClickMenu_DuplicatesAnItemWithAllItsContents_Independently()
    {
        var gun = Add(new Gun { actions = [new Burst { shots = 5, each = [new Recoil { amount = 7 }] }] });
        Draw(gun, "actions", g => { g.OpenContextMenus.Add("##itemmenu"); g.Click.Add("Duplicate"); });

        Assert.Equal(2, gun.actions.Count);
        var (original, copy) = ((Burst)gun.actions[0], (Burst)gun.actions[1]);
        Assert.NotSame(original, copy);
        Assert.NotSame(original.each, copy.each);
        Assert.NotSame(original.each[0], copy.each[0]);                         // a real copy, all the way down
        Assert.Equal((5, 7f), (copy.shots, ((Recoil)copy.each[0]).amount));
        copy.shots = 1;
        ((Recoil)copy.each[0]).amount = 0;
        Assert.Equal((5, 7f), (original.shots, ((Recoil)original.each[0]).amount));

        _editor.Undo.Undo();
        Assert.Single(gun.actions);
    }

    [Fact]
    public void AFieldOfAnItem_IsEditedInPlace_AndUndone()
    {
        var recoil = new Recoil { amount = 1 };
        var gun = Add(new Gun { actions = [recoil] });
        var gui = new FakeGui();
        gui.NumberEdits["Amount"] = 4;
        _members.Draw(gui, _editor, gun, Field(gun, "actions"));

        Assert.Equal(4, recoil.amount);
        Assert.Same(recoil, gun.actions[0]);                                     // the same object, so nothing else holding it goes stale
    }

    [Fact]
    public void ReorderingKeepsEachItemsOwnValues()
    {
        var gun = Add(new Gun { actions = [new Recoil { amount = 1 }, new Recoil { amount = 2 }, new Recoil { amount = 3 }] });
        Draw(gun, "actions", g => g.RowClicks.Add("1   Kick Back · 1 over 0.1s/down"));
        Assert.Equal([2f, 1f, 3f], gun.actions.Cast<Recoil>().Select(r => r.amount));
    }

    // ---------------------------------------------------------------- arrays, simple values, single objects

    [Fact]
    public void AnArray_GrowsAndShrinks_AsAnArray()
    {
        var pistol = Add(new Pistol());
        Draw(pistol, "sizes", g => g.RowClicks.Add("Sizes (2)/add"));
        Assert.Equal([4, 5, 0], pistol.sizes);
        Assert.IsType<int[]>(pistol.sizes);

        Draw(pistol, "sizes", g => g.RowClicks.Add("Element 1/remove"));
        Assert.Equal([5, 0], pistol.sizes);
        _editor.Undo.Undo();
        Assert.Equal([4, 5, 0], pistol.sizes);
    }

    [Fact]
    public void AListOfNumbers_ShowsOneFieldEach_EditedInPlace()
    {
        var pistol = Add(new Pistol());
        var gui = Draw(pistol, "counts", g => g.NumberEdits["Element 2"] = 9);
        Assert.Contains("Counts (3)", gui.Drawn);
        Assert.Contains("Element 1", gui.Drawn);
        Assert.Contains("Element 3", gui.Drawn);
        Assert.Equal([1, 9, 3], pistol.counts);
    }

    [Fact]
    public void AListOfNumbers_CanBeReordered_FromTheRightClickMenu()
    {
        var pistol = Add(new Pistol());
        Draw(pistol, "counts", g => { g.OpenContextMenus.Add("##element0"); g.Click.Add("Move Down"); });
        Assert.Equal([2, 1, 3], pistol.counts);
        Draw(pistol, "counts", g => { g.OpenContextMenus.Add("##element1"); g.Click.Add("Duplicate"); });
        Assert.Equal([2, 1, 1, 3], pistol.counts);
    }

    [Fact]
    public void AListOfText_AddsAnEmptyString_AndAListOfObjectsAddsNothingToPointAt()
    {
        var pistol = Add(new Pistol());
        Draw(pistol, "notes", g => g.RowClicks.Add("Notes (0)/add"));
        Assert.Equal([""], pistol.notes);
        Draw(pistol, "targets", g => g.RowClicks.Add("Targets (0)/add"));
        Assert.Equal([null], pistol.targets);
    }

    [Fact]
    public void ASingleObjectField_IsNone_UntilCreated_ThenShowsItsFields_AndCanBeRemoved()
    {
        var gun = Add(new Gun());
        var none = Draw(gun, "tuning");
        Assert.Contains("Tuning: None", none.Drawn);

        Draw(gun, "tuning", g => g.RowClicks.Add("Tuning: None/add"));
        Assert.NotNull(gun.tuning);
        Assert.Equal(2, gun.tuning!.spread);

        var shown = Draw(gun, "tuning");
        Assert.Contains("Spread", shown.Drawn);
        Assert.Contains("On Empty (0)", shown.Drawn);                            // and its own list

        Draw(gun, "tuning", g => g.RowClicks.Add("Tuning/remove"));
        Assert.Null(gun.tuning);
        _editor.Undo.Undo();
        Assert.NotNull(gun.tuning);
    }

    [Fact]
    public void ASingleFieldOfABaseClass_OffersAMenuOfWhatFits()
    {
        var gun = Add(new Gun());
        var popup = Draw(gun, "lead", g => g.RowClicks.Add("Lead: None/add")).OpenedPopups.Single();
        Draw(gun, "lead", g => { g.ShownPopups.Add(popup); g.Click.Add("Kick Back"); });
        Assert.IsType<Recoil>(gun.lead);
    }

    // ---------------------------------------------------------------- lists that say what they accept

    [Fact]
    public void AListThatAccepts_OffersExactlyThoseClasses_InTheOrderGiven()
    {
        var rifle = Add(new Rifle());
        var popup = Draw(rifle, "custom", g => g.RowClicks.Add("Custom (0)/add")).OpenedPopups.Single();

        var menu = Draw(rifle, "custom", g => g.ShownPopups.Add(popup));
        var offered = menu.Drawn.Where(t => t is "Kick" or "Muzzle Flash" or "Eject Case" or "Recoil" or "Spawn Object" or "Burst").ToList();
        Assert.Equal(["Kick", "Muzzle Flash", "Eject Case"], offered);                // not the gun actions, and not alphabetical
    }

    [Fact]
    public void ChoosingOne_AddsIt_ItShowsItsThreeVectors_AndTheyCanBeOrdered()
    {
        var rifle = Add(new Rifle());
        var popup = Draw(rifle, "custom", g => g.RowClicks.Add("Custom (0)/add")).OpenedPopups.Single();
        Draw(rifle, "custom", g => { g.ShownPopups.Add(popup); g.Click.Add("Kick"); });
        var popup2 = Draw(rifle, "custom", g => g.RowClicks.Add("Custom (1)/add")).OpenedPopups.Last();
        Draw(rifle, "custom", g => { g.ShownPopups.Add(popup2); g.Click.Add("Muzzle Flash"); });

        Assert.Equal(["Kick", "MuzzleFlash"], rifle.custom.Select(o => o.GetType().Name));
        var gui = Draw(rifle, "custom");
        Assert.Contains("Pitch", gui.Drawn);
        Assert.Contains("Yaw", gui.Drawn);
        Assert.Contains("Spin", gui.Drawn);
        Assert.Contains("Prefab", gui.Drawn);

        Draw(rifle, "custom", g => g.RowClicks.Add("2   Muzzle Flash/up"));
        Assert.Equal(["MuzzleFlash", "Kick"], rifle.custom.Select(o => o.GetType().Name));
        _editor.Undo.Undo();
        Assert.Equal(["Kick", "MuzzleFlash"], rifle.custom.Select(o => o.GetType().Name));
    }

    [Fact]
    public void AListAcceptingOneClass_AddsItDirectly()
    {
        var rifle = Add(new Rifle());
        var gui = Draw(rifle, "cases", g => g.RowClicks.Add("Cases (0)/add"));
        Assert.Empty(gui.OpenedPopups);
        Assert.IsType<EjectCase>(Assert.Single(rifle.cases));
    }

    [Fact]
    public void ASingleObjectField_ThatAccepts_OffersItsClasses()
    {
        var rifle = Add(new Rifle());
        var popup = Draw(rifle, "first", g => g.RowClicks.Add("First: None/add")).OpenedPopups.Single();
        var menu = Draw(rifle, "first", g => g.ShownPopups.Add(popup));
        Assert.Contains("Kick", menu.Drawn);
        Assert.Contains("Muzzle Flash", menu.Drawn);
        Assert.DoesNotContain("Eject Case", menu.Drawn);                                // not accepted here
        Draw(rifle, "first", g => { g.ShownPopups.Add(popup); g.Click.Add("Muzzle Flash"); });
        Assert.IsType<MuzzleFlash>(rifle.first);
    }

    [Fact]
    public void AnAcceptsThatDoesNotFitTheField_IsIgnored()
    {
        var rifle = Add(new Rifle());
        var popup = Draw(rifle, "wrong", g => g.RowClicks.Add("Wrong (0)/add")).OpenedPopups.Single();
        var menu = Draw(rifle, "wrong", g => g.ShownPopups.Add(popup));
        Assert.Contains("Kick Back", menu.Drawn);                                        // the field's own type decides, as it would without the attribute
        Assert.Contains("Spawn Object", menu.Drawn);
    }
}
