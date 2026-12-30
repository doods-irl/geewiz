using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Recipes, stations that take their time, shops, and the list they are shown in.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class CraftingTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _before = DataAssets.ProjectRoot;
    readonly GameItem _coin = new() { Title = "Coin", Stack = 99 }, _herb = new() { Title = "Herb", Kind = "Plant", Stack = 5, Worth = 4 }, _potion = new() { Title = "Potion", Kind = "Potion", Worth = 11 };
    readonly Recipe _brew = new() { Station = "Stove", Seconds = 1, Needs = [], Makes = [] }, _hand = new() { Title = "Bundle", MustBeLearned = true };

    public CraftingTests()
    {
        DataAssets.ProjectRoot = _dir.Path;
        ScriptTypes.Set([]);
        foreach (var item in new[] { _coin, _herb, _potion }) Assert.True(DataAssets.Save(item, $"Assets/{item.Title}.asset", out _));
        (_brew.Needs, _brew.Makes) = ([new() { Item = _herb, Count = 2 }, new() { Item = _herb }], [new() { Item = _potion }]);
        (_hand.Needs, _hand.Makes) = ([new() { Item = _herb }], [new() { Item = _coin, Count = 2 }]);
        Assert.True(DataAssets.Save(_brew, "Assets/Brew.asset", out _));
        Assert.True(DataAssets.Save(_hand, "Assets/Hand.asset", out _));
    }

    public void Dispose() { DataAssets.ProjectRoot = _before; _dir.Dispose(); }

    [Fact]
    public void ARecipe_IsReadBack_WithItsItems()
    {
        DataAssets.Clear();
        var brew = Assert.IsType<Recipe>(DataAssets.Load("Assets/Brew.asset"));
        Assert.Equal(("Potion", 3), (brew.Called, Recipe.Sum(brew.Needs).Single().Count));
    }

    [Fact]
    public void AStation_TakesAtOnce_MakesInTurn_AndWaitsForRoom()
    {
        var scene = new Scene();
        var bag = (Inventory)scene.Create("Player").Add(new Inventory { Slots = 2, KeptAs = "Bag", StartsWith = [new() { Item = _herb, Count = 8 }] });
        scene.Create("Stove").Add(new CraftStation { Kind = "stove" });
        using var session = new GameSession(scene);
        bag = session.Scene.Active<Inventory>().Single();
        var stove = session.Scene.Active<CraftStation>().Single();
        var brew = Assert.Single(stove.Recipes());          // the other isn't known yet
        Crafting.Learn(Crafting.All.Single(r => r.Name == "Hand"));
        Assert.Equal(2, stove.Recipes().Count());
        Assert.True(stove.Make(brew, bag) && stove.Make(brew, bag));
        Assert.False(stove.Make(brew, bag));                // two herbs are left
        Assert.Equal((2, 2), (bag.Count("Herb"), stove.Orders.Count));
        for (var i = 0; i < 30; i++) session.Tick(1 / 60f);
        Assert.InRange(stove.Progress, .4f, .6f);
        for (var i = 0; i < 40; i++) session.Tick(1 / 60f);
        Assert.Equal((1, 1, false), (bag.Count("Potion"), stove.Orders.Count, stove.IsStuck));
        for (var i = 0; i < 60; i++) session.Tick(1 / 60f);
        Assert.Equal((1, 1, true), (bag.Count("Potion"), stove.Orders.Count, stove.IsStuck));        // herbs and a potion fill it
        bag.Take(Items.Find("Herb")!, 2);
        session.Tick(1 / 60f);
        Assert.Equal((2, 0), (bag.Count("Potion"), stove.Orders.Count));
    }

    [Fact]
    public void AShop_SellsWhatItHas_BuysForLess_AndNothingIsLost()
    {
        var shop = new Shop { Money = _coin, PriceTimes = 1.5f, BuysOnly = "Plant", Sells = [new() { Item = _potion, Stock = 2 }, new() { Item = _herb, Price = 1 }] };
        var bag = new Inventory { Slots = 3 };
        bag.Add(_coin, 40);
        Assert.Equal((17, 2, -1), (shop.Price(_potion), shop.Left(_potion), shop.Left(_herb)));
        Assert.True(shop.Buy(bag, _potion));
        Assert.Equal((23, 1, 1), (bag.Count(_coin), bag.Count(_potion), shop.Left(_potion)));
        Assert.False(shop.Buy(bag, _potion, 2));            // one is left
        Assert.True(shop.Buy(bag, _herb, 5));               // two each, for a price of 1.5
        Assert.False(shop.Buy(bag, _potion));               // no money, and no room
        Assert.Equal((13, 5), (bag.Count(_coin), bag.Count(_herb)));
        Assert.Equal((2, 0, 0), (shop.PaysFor(_herb), shop.PaysFor(_potion), shop.PaysFor(_coin)));
        Assert.True(shop.Sell(bag, _herb, 5));
        Assert.Equal((23, 0), (bag.Count(_coin), bag.Count(_herb)));
        shop.Restock();
        Assert.Equal(2, shop.Left(_potion));
    }

    [Fact]
    public void UsingAShop_ShowsItsMenu_AndAClickBuys()
    {
        var scene = new Scene();
        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Add(new Inventory { Slots = 4, StartsWith = [new() { Item = _coin, Count = 30 }] });
        var stall = scene.Create("Stall");
        stall.Add(new Shop { Money = _coin, Menu = "Shop", Sells = [new() { Item = _herb }, new() { Item = _potion }] });
        stall.Add(new Usable());
        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        scene.Create("Hud", screen).Add(new UIMenu { Id = "Hud", StartVisible = true, Navigable = false });
        var menu = scene.Create("Shop", screen);
        menu.Add(new UIMenu { Id = "Shop", BackMenu = "Hud" });
        scene.Create("List", menu).Add(new UITrade { Anchor = UIAnchor.TopLeft, Size = new(600, 400), RowHeight = 50, Gap = 10 });
        using var session = new GameSession(SceneFile.Deserialize(SceneFile.Serialize(scene)));
        session.Tick(1 / 60f);
        var (list, bag) = (session.Scene.All().Select(e => e.Get<UITrade>()).OfType<UITrade>().Single(), session.Scene.Active<Inventory>().Single());
        Assert.False(list.Entity!.IsActiveInHierarchy());
        Assert.True(session.Scene.Active<Usable>().Single().Use());
        Assert.True(list.Entity!.IsActiveInHierarchy());
        var size = new Vector2(1920, 1080);
        UISystem.HandlePointer(session.Scene, size, new(100, 85), false);
        Assert.Equal(1, list.Selected);
        UISystem.HandlePointer(session.Scene, size, new(100, 85), true);
        UISystem.HandlePointer(session.Scene, size, new(100, 85), false);
        Assert.Equal((19, 1), (bag.Count("Coin"), bag.Count("Potion")));
        list.Selected = 0;
        Assert.True(list.Go(5));
        Assert.Equal((3, 4), (bag.Count("Coin"), bag.Count("Herb")));       // as many as there was money for
        Assert.False(list.Go());
        list.Side = TradeSide.Sell;
        Assert.Equal(["Potion", "Herb ×4"], list.Rows().Select(r => r.Title));
        Assert.Equal(5, list.Rows()[0].Gain!.Value.Count);
    }
}
