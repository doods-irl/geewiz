using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's Shop Demo: a shop, a workbench and a bag. Set GEEWIZ_BUILD_SHOPDEMO to a project folder to (re)write it there.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class ShopDemoSceneBuilder
{
    static readonly GameItem[] Kinds =
    [
        new() { Title = "Old Sword", About = "Notched, but it holds an edge.", Kind = "Weapon", Worth = 40 },
        new() { Title = "Shield", About = "Goes in the hand, like a weapon.", Kind = "Weapon", Worth = 55 },
        new() { Title = "Green Herb", About = "Bitter. Three of them clear a well.", Kind = "Plant", Stack = 10, Worth = 2 },
        new() { Title = "Red Potion", About = "Right-click to drink it.", Kind = "Potion", Stack = 5, Worth = 15, UsedUp = true },
        new() { Title = "Apple", About = "Right-click to eat it.", Kind = "Food", Stack = 20, Worth = 1, UsedUp = true },
        new() { Title = "Cellar Key", About = "It must open something.", Kind = "Key" },
    ];
    static readonly string[] Files = ["Sword", "Shield", "Herb", "Potion", "Apple", "Key"];

    [Fact]
    public void Build()
    {
        using var dir = new TempDir();
        var project = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_SHOPDEMO") is { Length: > 0 } wanted ? wanted : null;
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = project ?? dir.Path;
        ScriptTypes.Set([]);
        try
        {
            foreach (var (item, file) in Kinds.Zip(Files))
            {
                item.Picture = $"Assets/Textures/Icons/{file}.png";
                Assert.True(DataAssets.Save(item, $"Assets/Items/Demo {file}.asset", out _));
            }
            Assert.True(DataAssets.Save(new GameItem { Title = "Coin", About = "The shop takes these.", Kind = "Money", Stack = 999, Picture = "Assets/Textures/Icons/Coin.png" }, "Assets/Items/Demo Coin.asset", out _));
            GameItem It(string file) => Items.Find($"Demo {file}")!;
            ItemCount Some(string file, int count = 1) => new() { Item = It(file), Count = count };
            Recipe[] recipes =
            [
                new() { Title = "Brew a Potion", Station = "Workbench", Seconds = 3, Needs = [Some("Herb", 3), Some("Apple")], Makes = [Some("Potion")] },
                new() { Title = "Melt a Sword", About = "A waste of a sword.", Station = "Workbench", Seconds = 5, Needs = [Some("Sword")], Makes = [Some("Coin", 25)] },
                new() { Title = "Plant an Apple", About = "Slow, but it pays.", Station = "Workbench", Seconds = 8, Needs = [Some("Apple")], Makes = [Some("Apple", 4)] },
            ];
            foreach (var recipe in recipes) Assert.True(DataAssets.Save(recipe, $"Assets/Items/{recipe.Title}.asset", out _));
            var scene = Make(It);
            var text = SceneFile.Serialize(scene);
            Assert.Equal("Coin", SceneFile.Deserialize(text).Active<Shop>().Single().Money!.Title);
            if (project is not null) File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Shop Demo.scene"), text);
        }
        finally { DataAssets.ProjectRoot = before; }
    }

    static Scene Make(Func<string, GameItem> item)
    {
        var scene = Scene.CreateNatural("Inventory Demo");
        ItemCount Some(string file, int count = 1) => new() { Item = item(file), Count = count };
        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Add(new Inventory { Slots = 15, StartsWith = [Some("Coin", 60), Some("Herb", 7), Some("Apple", 5)] });
        var shop = scene.Create("Shop");
        shop.Add(new Shop { Money = item("Coin"), Pays = .6f, RestocksEvery = 60, Sells = [new() { Item = item("Potion"), Stock = 3 }, new() { Item = item("Herb") }, new() { Item = item("Apple"), Stock = 20 }, new() { Item = item("Sword"), Stock = 1 }, new() { Item = item("Shield"), Price = 70, Stock = 1 }] });
        var bench = scene.Create("Workbench");
        bench.Add(new CraftStation());

        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        Entity On(string name, UIElement element, Entity? under = null)
        {
            var entity = scene.Create(name, under ?? screen);
            entity.Add(element);
            return entity;
        }
        void Titled(string name, Vector2 at, Vector2 grid, UIElement slots)
        {
            var panel = On($"{name} Panel", new UIPanel { Anchor = UIAnchor.Center, Offset = at, Size = grid + new Vector2(48, 92), Color = new(.06f, .07f, .1f, .88f), CornerRadius = 14 });
            On($"{name} Title", new UIText { Text = name, Anchor = UIAnchor.TopLeft, Offset = new(24, 16), Size = new(grid.X, 40), FontSize = 28, Align = TextAlign.Left }, panel);
            (slots.Anchor, slots.Offset, slots.Size) = (UIAnchor.TopLeft, new(24, 64), grid);
            On($"{name} List", slots, panel);
        }
        Titled("Buy", new(-590, -40), new(480, 344), new UITrade { Of = shop });
        Titled("Sell", new(-30, -40), new(480, 344), new UITrade { Of = shop, Side = TradeSide.Sell });
        Titled("Workbench", new(560, -168), new(520, 204), new UITrade { Of = bench, Side = TradeSide.Make });
        Titled("Bag", new(560, 178), new(520, 212), new UIInventory { Of = player, Columns = 6 });
        On("Help", new UIText { Text = "Click a line to buy, sell or make it. With Shift: five times.", Anchor = UIAnchor.Bottom, Offset = new(0, -60), Size = new(1400, 40), FontSize = 22 });
        // Without a menu of its own a gamepad finds the slots as well.
        screen.Add(new UIMenu { Navigable = true });
        return scene;
    }
}
