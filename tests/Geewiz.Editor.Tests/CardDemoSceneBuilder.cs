using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Card Demo</b>: its cards, design, deck and scene. Set GEEWIZ_BUILD_CARDDEMO to a project folder to (re)write it there.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot and ScriptTypes are shared
public sealed class CardDemoSceneBuilder
{
    internal static readonly Type[] Scripts = [typeof(FightCard), typeof(CardFight), typeof(CardFoe)];

    static readonly Vector4 Red = new(.70f, .20f, .18f, 1), Blue = new(.17f, .36f, .66f, 1), Green = new(.18f, .48f, .30f, 1), Purple = new(.44f, .22f, .62f, 1);

    static FightCard[] Kinds() =>
    [
        new() { Title = "Quick Cut", Cost = 1, Kind = "Attack", Text = "Deal <b>{Damage}</b> damage.", Color = Red, Damage = 6, NeedsTarget = true },
        new() { Title = "Raised Shield", Cost = 1, Kind = "Skill", Text = "Gain <b>{Guard}</b> guard.", Color = Blue, Guard = 5 },
        new() { Title = "Heavy Swing", Cost = 2, Kind = "Attack", Text = "Deal <b>{Damage}</b> damage.\nGain <b>{Guard}</b> guard.", Color = Red, Damage = 11, Guard = 3, NeedsTarget = true, Rarity = CardRarity.Uncommon },
        new() { Title = "Second Thought", Cost = 0, Kind = "Skill", Text = "Draw <b>{Draws}</b> cards.\n<i>Exhaust.</i>", Color = Green, Draws = 2, Exhausts = true, Rarity = CardRarity.Uncommon },
        new() { Title = "Ember Rain", Cost = 2, Kind = "Attack", Text = "Deal <b>{Damage}</b> damage to <color=#a03010>every</color> foe.", Color = Purple, Damage = 8, All = true, Rarity = CardRarity.Rare },
        new() { Title = "Falling Star", Cost = 3, Kind = "Attack", Text = "Deal <b>{Damage}</b> damage.\nDraw <b>{Draws}</b> card.", Color = new(.78f, .50f, .12f, 1), Damage = 20, Draws = 1, NeedsTarget = true, Rarity = CardRarity.Legendary },
    ];

    [Fact]
    public void Build()
    {
        using var dir = new TempDir();
        var project = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_CARDDEMO") is { Length: > 0 } wanted ? wanted : null;
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = project ?? dir.Path;
        ScriptTypes.Set(Scripts);
        try
        {
            var text = SceneFile.Serialize(Make());
            Assert.DoesNotContain("card:", text);           // painted faces aren't files
            var again = SceneFile.Deserialize(text);
            var player = again.Active<CardPlayer>().Single();
            Assert.Equal(12, player.Draws!.List.Sum(c => c.Count));
            Assert.Empty(player.Draws.Deck!.Problems());
            Assert.NotNull(player.Cards);
            if (project is null) return;
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Card Demo.scene"), text);
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "CardFight.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            foreach (var made in new[] { "Scripts/CardFight.cs", "Scenes/Card Demo.scene" }) Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { DataAssets.ProjectRoot = before; ScriptTypes.Set([]); }
    }

    [Fact]
    public void TheFight_CanBeWon_AndTheRewardJoinsTheDeck()
    {
        using var dir = new TempDir();
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = dir.Path;
        ScriptTypes.Set(Scripts);
        try
        {
            Input.Reset();
            Screen.SetGameView(Vector2.Zero, new(1600, 900), new(1600, 900));
            using var game = new GameSession(SceneFile.Copy(Make()));
            var player = game.Scene.Active<CardPlayer>().Single();
            var fight = player.Entity!.Get<CardFight>()!;
            var rewards = game.Scene.All().Single(e => e.Name == "Rewards");
            void Run(float seconds) { for (var t = 0f; t < seconds; t += 1 / 30f) game.Tick(1 / 30f); }
            void Click(Vector3 at)
            {
                var p = game.Scene.Active<Camera>().Single().WorldToScreenPoint(at);
                foreach (var down in new[] { 0f, 1, 0 })
                {
                    var frame = new InputFrame { MousePosition = new(p.X, p.Y), MouseOverGame = true };
                    frame.Values[InputControls.MouseLeft] = down;
                    Input.Update(frame);
                    game.Tick(1 / 60f);
                }
            }
            for (var turn = 0; turn < 12 && !rewards.Active; turn++)
            {
                Run(1.5f);
                if (turn == 0) Assert.Equal((40, 5), (fight.health, player.Cards!.Count));         // nobody hits before the first turn
                while (player.Cards!.Cards.FirstOrDefault(c => player.CanPlay(c) && ((FightCard)c.Info!).Damage > 0) is { } card && fight.Foes.Length > 0)
                    Assert.True(player.Play(card, card.Info!.NeedsTarget ? fight.Foes[0].Entity!.Get<CardTarget>() : null));
                Run(1);
                if (!rewards.Active) { player.EndTurn(); Run(1.2f); }
            }
            Assert.True(rewards.Active);
            Assert.True(fight.health > 0);
            Run(3);
            Assert.All(rewards.Children, c => Assert.True(c.Get<PlayingCard>()!.FaceUp));
            var wanted = rewards.Children[1].Get<PlayingCard>()!.Info!;
            var had = player.Draws!.List.Where(c => c.Card == wanted).Sum(c => c.Count);
            Click(rewards.Children[1].Transform.WorldPosition());
            Run(2);
            Assert.Equal(had + 1, player.Draws.List.Where(c => c.Card == wanted).Sum(c => c.Count));
            Assert.Empty(rewards.Children);
        }
        finally { DataAssets.ProjectRoot = before; ScriptTypes.Set([]); Input.Reset(); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "CardFight.cs");

    /// <summary>Writes the cards into DataAssets.ProjectRoot, then makes the scene with them.</summary>
    internal static Scene Make()
    {
        foreach (var kind in Kinds()) Assert.True(DataAssets.Save(kind, $"Assets/Cards/{kind.Title}.asset", out _));
        CardInfo Card(string title) => CardLibrary.Find(title)!;
        Assert.True(DataAssets.Save(new CardDesign { UncommonFoil = .15f }, "Assets/Cards/Demo Design.asset", out _));
        var design = DataAssets.Load<CardDesign>("Assets/Cards/Demo Design.asset")!;
        var deck = new CardDeck { Title = "Demo Deck", Fewest = 10, Most = 40, MostOfEach = 5 };
        foreach (var (title, count) in new[] { ("Quick Cut", 4), ("Raised Shield", 3), ("Heavy Swing", 2), ("Second Thought", 1), ("Ember Rain", 1), ("Falling Star", 1) }) deck.Cards.Add(new() { Card = Card(title), Count = count });
        Assert.True(DataAssets.Save(deck, "Assets/Cards/Demo Deck.asset", out _));
        deck = DataAssets.Load<CardDeck>("Assets/Cards/Demo Deck.asset")!;

        var scene = Scene.CreateNatural("Card Demo");
        var eyes = scene.Active<Camera>().Single().Entity!;
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 3.9f, 4.7f), new(-34, 0, 0));
        MeshRenderer Paint(PrimitiveShape shape, Vector3 c, float smooth) { var r = new MeshRenderer { Shape = shape, Shader = "PBR" }; r.Properties["Color"] = [c.X, c.Y, c.Z, 1]; r.Properties["Smoothness"] = [smooth]; return r; }
        var table = scene.Create("Table");
        (table.Transform.Position, table.Transform.Scale) = (new(0, -.1f, -.4f), new(9, .2f, 6.4f));
        table.Add(Paint(PrimitiveShape.Cube, new(.10f, .24f, .19f), .15f));
        var rim = scene.Create("Table Rim");
        (rim.Transform.Position, rim.Transform.Scale) = (new(0, -.16f, -.4f), new(9.4f, .22f, 6.8f));
        rim.Add(Paint(PrimitiveShape.Cube, new(.27f, .15f, .08f), .5f));

        var floor = scene.Create("Floor");
        (floor.Transform.Position, floor.Transform.Scale) = (new(0, -1.6f, -90), new(300, .2f, 220));
        floor.Add(Paint(PrimitiveShape.Cube, new(.09f, .075f, .085f), .3f));

        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        Entity Text(string name, string says, UIAnchor anchor, Vector2 at, Vector2 size, float big = 30)
        {
            var e = scene.Create(name, screen);
            e.Add(new UIText { Text = says, Anchor = anchor, Offset = at, Size = size, FontSize = big });
            return e;
        }
        Entity Pile(string name, float x, CardPile pile)
        {
            var e = scene.Create(name);
            (e.Transform.Position, e.Transform.Rotation) = (new(x, 0, 1.55f), new(-90, 0, 0));
            e.Add(new MeshRenderer { Shader = "Card" });
            pile.Design = design;
            e.Add(pile);
            return e;
        }
        var draw = Pile("Draw Pile", -2.75f, new() { Deck = deck, Seed = 7, KeptAs = "Demo Deck" });
        var discard = Pile("Discard Pile", 2.75f, new() { FaceUp = true, Mess = 6, Shuffled = false });
        var hand = scene.Create("Hand", eyes);
        hand.Transform.Position = new(0, -1.32f, -3.2f);
        hand.Add(new CardHand());

        for (var i = 0; i < 2; i++)
        {
            var foe = scene.Create(i == 0 ? "Left Foe" : "Right Foe");
            foe.Transform.Position = new(i == 0 ? -1.4f : 1.4f, 1, -1.7f);
            foe.Add(Paint(PrimitiveShape.Capsule, new(.42f, .36f, .5f), .35f));
            foe.Add(new CardTarget { Size = new(1.3f, 2.4f, 1.3f) });
            var label = Text($"{foe.Name} Label", "", UIAnchor.Top, new(i == 0 ? -250 : 250, 70), new(420, 50));
            foe.Add(new CardFoe { health = 22 + i * 6, strength = 4 + i * 3, label = label });
        }

        // One card for each way of turning over: click one, or press F for all of them in a wave.
        var row = scene.Create("Flip Styles");
        (row.Transform.Position, row.Transform.Rotation) = (new(0, .01f, .25f), new(-90, 0, 0));
        row.Add(new CardFlip { When = CardFlipWhen.KeyPressed, Button = "F" });
        foreach (var style in Enum.GetValues<CardFlipStyle>())
        {
            var e = scene.Create(style.ToString(), row);
            (e.Transform.Position, e.Transform.Scale) = (new((int)style * 1.05f - 1.575f, 0, 0), new(1.25f));
            e.Add(new MeshRenderer { Shader = "Card" });
            e.Add(new PlayingCard { Info = Card(Kinds()[(int)style + 2].Title), Design = design, FlipStyle = style, FlipSeconds = .55f + .1f * (int)style, FaceUp = (int)style % 2 == 0 });
            e.Add(new CardFlip());
        }

        var rewards = scene.Create("Rewards");
        rewards.Active = false;
        rewards.Transform.Position = new(0, 1.5f, 1);
        rewards.Add(new CardFlip { When = CardFlipWhen.Never, To = CardFlipTo.FaceUp, Delay = .5f, Stagger = .35f });
        for (var i = 0; i < 3; i++)
        {
            var e = scene.Create($"Reward {i + 1}", rewards);
            (e.Transform.Position, e.Transform.Rotation, e.Transform.Scale) = (new((i - 1) * 1.15f, 0, 0), new(-18, 0, 0), new(1.5f));
            e.Add(new MeshRenderer { Shader = "Card" });
            e.Add(new PlayingCard { Info = Card("Quick Cut"), Design = design, FaceUp = false, FlipStyle = CardFlipStyle.Twirl });
        }

        var button = scene.Create("End Turn", screen);
        button.Add(new UIButton { Text = "End Turn", Anchor = UIAnchor.BottomRight, Offset = new(-60, -300), Size = new(230, 70) });
        var game = scene.Create("Card Player");
        game.Add(new CardPlayer { DrawPile = draw, DiscardPile = discard, Hand = hand });
        game.Add(new CardFight
        {
            endTurn = button, rewards = rewards,
            energy = Text("Energy", "3/3", UIAnchor.BottomLeft, new(60, -290), new(200, 90), 64),
            status = Text("Status", "", UIAnchor.Top, new(0, 16), new(900, 50), 34),
            drawCount = Text("Draw Count", "", UIAnchor.BottomLeft, new(40, -40), new(160, 60), 40),
            discardCount = Text("Discard Count", "", UIAnchor.BottomRight, new(-40, -40), new(160, 60), 40),
        });
        Text("Help", "Drag a card out to play it, or along to sort the hand. Click a card on the table to turn it, or press F.", UIAnchor.Top, new(0, 122), new(1300, 34), 22);
        return scene;
    }
}
