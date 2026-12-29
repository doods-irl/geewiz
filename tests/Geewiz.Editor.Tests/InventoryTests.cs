using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Items, inventories, picking up, and dragging between grids.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class InventoryTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _before = DataAssets.ProjectRoot, _saves = SavedGame.Folder;
    readonly GameItem _herb, _sword, _axe;

    public InventoryTests()
    {
        ScriptTypes.Set([]);
        DataAssets.ProjectRoot = _dir.Path;
        SavedGame.Folder = Path.Combine(_dir.Path, "saves");
        GameItem Make(string name, GameItem item) { Assert.True(DataAssets.Save(item, $"Assets/Items/{name}.asset", out _)); return Items.Find(name)!; }
        _herb = Make("Herb", new GameItem { Title = "Green Herb", Kind = "Plant", Stack = 5, UsedUp = true });
        _sword = Make("Sword", new GameItem { Title = "Sword", Kind = "Weapon" });
        _axe = Make("Axe", new GameItem { Title = "Axe", Kind = "Weapon" });
    }

    public void Dispose()
    {
        (DataAssets.ProjectRoot, SavedGame.Folder) = (_before, _saves!);
        DataAssets.Clear();
        Toasts.Clear();
        UIInventory.Release();
        _dir.Dispose();
    }

    static string Text(Inventory bag) => string.Join(" ", bag.Contents.Select(s => s.IsEmpty ? "-" : $"{s.Item!.Name}{s.Count}"));

    [Fact]
    public void Adding_FillsStacksFirst_AndSaysWhatHadNoRoom()
    {
        var bag = new Inventory { Slots = 3 };
        Assert.Equal(0, bag.Add(_herb, 3));
        Assert.Equal(0, bag.Add(_sword));
        Assert.Equal(0, bag.Add(_herb, 4));
        Assert.Equal("Herb5 Sword1 Herb2", Text(bag));
        Assert.Equal(3, bag.Room(_herb));
        Assert.Equal(2, bag.Add(_herb, 5));
        Assert.Equal(1, bag.Add(_axe));
        Assert.False(bag.Take(_herb, 11));
        Assert.True(bag.Take(_herb, 6));
        Assert.Equal("Herb4 Sword1 -", Text(bag));
        Assert.Equal((4, true, false), (bag.Count("green herb"), bag.Has(_sword), bag.Has(_axe)));
    }

    [Fact]
    public void Moving_MergesSwapsSplits_AndMindsWhatAPlaceTakes()
    {
        var bag = new Inventory { Slots = 4 };
        var hand = new Inventory { Slots = 1, Only = "Weapon, Shield" };
        bag.Add(_herb, 4);
        bag.Add(_sword);
        bag.Add(_axe);
        Assert.False(bag.Move(0, hand, 0));             // herbs don't go in a hand
        Assert.True(bag.Move(1, hand, 0));
        Assert.True(bag.Move(2, hand, 0));              // the axe for the sword
        Assert.Equal(("Herb4 - Sword1 -", "Axe1"), (Text(bag), Text(hand)));
        Assert.False(hand.Move(0, bag, 0));             // the herbs couldn't come back the other way
        Assert.True(bag.Move(0, bag, 3, 2));            // half
        Assert.False(bag.Move(0, bag, 2, 1));           // part of a stack can't change places
        bag.Add(_herb, 2);
        Assert.Equal("Herb4 - Sword1 Herb2", Text(bag));
        Assert.True(bag.Move(3, bag, 0));               // as many as fit
        Assert.Equal("Herb5 - Sword1 Herb1", Text(bag));
        Assert.False(bag.Move(0, bag, 0));
        bag.Sort();
        Assert.Equal("Herb5 Herb1 Sword1 -", Text(bag));
    }

    [Fact]
    public void KeptOnes_GoIntoSavedGames_AndNewGamesStartAfresh()
    {
        var scene = new Scene { Name = "S" };
        scene.Create("Player").Add(new Inventory { Slots = 4, KeptAs = "Bag", StartsWith = [new() { Item = _sword }] });
        scene.Create("Chest").Add(new Inventory { Slots = 2, StartsWith = [new() { Item = _herb, Count = 2 }] });
        var file = SceneFile.Serialize(scene);
        Scene Copy() => SceneFile.Deserialize(file);
        static Inventory Bag(GameSession s, string name = "Player") => s.Scene.All().Single(e => e.Name == name).Get<Inventory>()!;
        using (var first = new GameSession(Copy(), again: Copy))
        {
            first.Tick(.1f);
            Assert.True(Bag(first, "Chest").Send(0, Bag(first)));
            Assert.Equal("Sword1 Herb2 - -", Text(Bag(first)));
            Assert.True(SavedGame.Save("A"));
            for (var i = 0; i < 5; i++) first.Tick(.1f);
        }
        using var later = new GameSession(Copy(), again: Copy);
        Assert.Equal("Sword1 - - -", Text(Bag(later)));
        Assert.True(SavedGame.Load("A"));
        for (var i = 0; i < 200 && Text(Bag(later)) != "Sword1 Herb2 - -"; i++) { later.Tick(.05f); Thread.Sleep(2); }
        Assert.Equal("Sword1 Herb2 - -", Text(Bag(later)));
        Assert.Equal("Herb2 -", Text(Bag(later, "Chest")));     // not kept by a name
    }

    [Fact]
    public void WalkingIntoAPickup_PutsItInTheBag_AndLeavesWhatDoesNotFit()
    {
        var scene = new Scene { Name = "S" };
        var player = scene.Create("Player");
        player.Add(new Inventory { Slots = 1 });
        var herbs = scene.Create("Herbs");
        herbs.Add(new ItemPickup { Item = _herb, Count = 7 });
        using var session = new GameSession(scene);
        GameSession.TriggerEntered(herbs, player);
        session.Tick(.1f);
        Assert.Equal("Herb5", Text(player.Get<Inventory>()!));
        Assert.Equal(2, herbs.Get<ItemPickup>()!.Count);
        Assert.True(player.Get<Inventory>()!.Use(0) && player.Get<Inventory>()!.Use(0));
        GameSession.TriggerEntered(herbs, player);
        session.Tick(.1f);
        Assert.Equal("Herb5", Text(player.Get<Inventory>()!));
        Assert.DoesNotContain(scene.All(), e => e.Name == "Herbs");
    }

    [Fact]
    public void ABelt_IsChosenFromWithTheNumberKeys()
    {
        var scene = new Scene { Name = "S" };
        scene.Create("Player").Add(new Inventory { Slots = 9, KeptAs = "Bag", StartsWith = [new() { Item = _sword }, new() { Item = _axe }] });
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        var belt = (UIInventory)scene.Create("Belt", canvas).Add(new UIInventory { Most = 3, NumberKeys = true });
        using var session = new GameSession(scene);
        void Frame(params string[] keys)
        {
            var frame = new InputFrame();
            foreach (var key in keys) frame.Values[key] = 1;
            Input.Update(frame);
            UINavigation.Update(scene, new(1920, 1080), .02f);
        }
        Frame();
        Assert.Same(_sword, belt.Chosen.Item);
        Frame("2");
        Assert.Same(_axe, belt.Chosen.Item);
        Frame();
        Frame("4");             // it shows three
        Assert.Equal(1, belt.Selected);
        Frame();
    }

    [Fact]
    public void DraggingWithTheMouse_MovesBetweenGrids_AndAClickCarries()
    {
        var scene = new Scene { Name = "S" };
        var (player, chest) = (scene.Create("Player"), scene.Create("Chest"));
        player.Tags.Add("Player");
        var bag = (Inventory)player.Add(new Inventory { Slots = 4 });
        var box = (Inventory)chest.Add(new Inventory { Slots = 4 });
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        UIInventory Grid(string name, float x, Entity? of) =>
            (UIInventory)scene.Create(name, canvas).Add(new UIInventory { Anchor = UIAnchor.TopLeft, Offset = new(x, 100), Size = new(200, 200), Columns = 2, Gap = 0, Of = of });
        var (left, right) = (Grid("Left", 100, null), Grid("Right", 500, chest));
        using var session = new GameSession(scene);
        bag.Add(_herb, 4);
        bag.Add(_sword);
        Vector2 screen = new(1920, 1080);
        void Mouse(float x, float y, bool down) => UISystem.HandlePointer(scene, screen, new(x, y), down);
        Assert.Same(bag, left.Inventory);
        Mouse(150, 150, false);
        Assert.Equal((0, 3, -1), (left.SlotAt(new(150, 150)), left.SlotAt(new(250, 250)), left.SlotAt(new(450, 150))));
        // Dragged.
        Mouse(150, 150, true);
        Assert.Equal(4, UIInventory.Carried.Count);
        Mouse(400, 160, true);
        Mouse(650, 250, true);
        Mouse(650, 250, false);
        Assert.Equal(("- Sword1 - -", "- - - Herb4"), (Text(bag), Text(box)));
        // Clicked, then clicked where it goes.
        Mouse(250, 150, true);
        Mouse(250, 150, false);
        Assert.Same(_sword, UIInventory.Carried.Item);
        Mouse(550, 150, false);
        Mouse(550, 150, true);
        Mouse(550, 150, false);
        Assert.Equal(("- - - -", "Sword1 - - Herb4"), (Text(bag), Text(box)));
        Assert.True(UIInventory.Carried.IsEmpty);
        // Let go of beside everything: it stays where it was.
        Mouse(550, 150, true);
        Mouse(900, 700, true);
        Mouse(900, 700, false);
        Assert.Equal("Sword1 - - Herb4", Text(box));
        // With buttons.
        UINavigation.Show(right);
        right.Selected = 3;
        right.Button(half: true, use: false);
        Assert.Equal(2, UIInventory.Carried.Count);
        Assert.True(right.Step(1));
        Assert.False(right.Step(1));                    // off the top: to the next control
        right.Button(false, false);
        Assert.Equal("Sword1 Herb2 - Herb2", Text(box));
        right.Button(false, use: true);
        Assert.Equal("Sword1 Herb1 - Herb2", Text(box));
        UINavigation.Reset();
    }
}
