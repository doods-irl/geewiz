using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's Inventory Demo. Set GEEWIZ_BUILD_INVENTORYDEMO to a project folder to (re)write it there.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class InventoryDemoSceneBuilder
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
        var project = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_INVENTORYDEMO") is { Length: > 0 } wanted ? wanted : null;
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
            var scene = Make(file => Items.Find($"Demo {file}")!);
            var text = SceneFile.Serialize(scene);
            var bag = SceneFile.Deserialize(text).All().Single(e => e.Name == "Player").Get<Inventory>()!;
            Assert.Equal("Old Sword", bag.StartsWith[0].Item!.Title);
            if (project is not null) File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Inventory Demo.scene"), text);
        }
        finally { DataAssets.ProjectRoot = before; }
    }

    static Scene Make(Func<string, GameItem> item)
    {
        var scene = Scene.CreateNatural("Inventory Demo");
        ItemCount Some(string file, int count = 1) => new() { Item = item(file), Count = count };
        var player = scene.Create("Player");
        player.Tags.Add("Player");
        player.Add(new Inventory { Slots = 20, StartsWith = [Some("Sword"), Some("Herb", 7), Some("Apple", 12), Some("Potion", 3)] });
        var chest = scene.Create("Chest");
        chest.Add(new Inventory { Slots = 12, StartsWith = [Some("Shield"), Some("Potion", 4), Some("Key"), Some("Herb", 6)] });
        var hand = scene.Create("Hand");
        hand.Add(new Inventory { Slots = 1, Only = "Weapon" });

        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        Entity On(string name, UIElement element, Entity? under = null)
        {
            var entity = scene.Create(name, under ?? screen);
            entity.Add(element);
            return entity;
        }
        void Titled(string name, Vector2 at, Vector2 grid, UIInventory slots)
        {
            var panel = On($"{name} Panel", new UIPanel { Anchor = UIAnchor.Center, Offset = at, Size = grid + new Vector2(48, 92), Color = new(.06f, .07f, .1f, .88f), CornerRadius = 14 });
            On($"{name} Title", new UIText { Text = name, Anchor = UIAnchor.TopLeft, Offset = new(24, 16), Size = new(grid.X, 40), FontSize = 28, Align = TextAlign.Left }, panel);
            (slots.Anchor, slots.Offset, slots.Size) = (UIAnchor.TopLeft, new(24, 64), grid);
            On($"{name} Slots", slots, panel);
        }
        Titled("Bag", new(-300, -60), new(552, 440), new UIInventory { Of = player });
        Titled("Chest", new(340, -118), new(440, 324), new UIInventory { Of = chest, Columns = 4 });
        Titled("Hand", new(174, 198), new(108, 108), new UIInventory { Of = hand, Columns = 1 });
        // The bag's first five, to choose from with the number keys or the wheel.
        On("Belt", new UIInventory { Of = player, Most = 5, NumberKeys = true, CanMove = false, Anchor = UIAnchor.Bottom, Offset = new(0, -96), Size = new(432, 80) });
        On("Help", new UIText { Text = "Drag things about, or click to pick up and put down. Ctrl takes half, Shift and a click sends across, the right button uses. 1 to 5: the belt.", Anchor = UIAnchor.Bottom, Offset = new(0, -40), Size = new(1500, 40), FontSize = 22 });
        // Without a menu of its own a gamepad finds the slots as well.
        screen.Add(new UIMenu { Navigable = true });
        return scene;
    }
}
