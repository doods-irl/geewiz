using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Card Run</b>: its cards, statuses, map and three scenes. Set GEEWIZ_BUILD_RUNDEMO to a project folder to (re)write them there.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot and ScriptTypes are shared
public sealed class CardRunDemoSceneBuilder
{
    static readonly Type[] Scripts = [typeof(RunRoad), typeof(RunBattle)];
    static readonly Vector4 Red = new(.70f, .20f, .18f, 1), Blue = new(.17f, .36f, .66f, 1), Green = new(.20f, .50f, .26f, 1), Gold = new(.78f, .52f, .14f, 1), Purple = new(.44f, .22f, .62f, 1);

    static T Save<T>(T asset, string file) where T : DataAsset
    {
        Assert.True(DataAssets.Save(asset, $"Assets/Cards/Run/{file}.asset", out var error), error);
        return DataAssets.Load<T>($"Assets/Cards/Run/{file}.asset")!;
    }

    [Fact]
    public void Build() => With(project =>
    {
        var scenes = Make();
        foreach (var (name, scene) in scenes)
        {
            var text = SceneFile.Serialize(scene);
            Assert.DoesNotContain("card:", text);
            if (project is null) continue;
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", $"{name}.scene"), text);
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", "Scenes", $"{name}.scene"), s => s);
        }
        if (project is null) return;
        var script = Path.Combine(project, "Assets", "Scripts", "CardRun.cs");
        File.WriteAllText(script, File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
        Geewiz.Core.AssetDatabase.EditSettings(script, s => s);
    });

    [Fact]
    public void ABattle_CanBeWon_AndTheMapGoesOn() => With(project =>
    {
        if (project is not null) return;
        var scenes = Make();
        using var game = new GameSession(SceneFile.Copy(scenes["Card Run"]));
        void Run(float seconds) { for (var t = 0f; t < seconds; t += 1 / 30f) game.Tick(1 / 30f); }
        Run(.2f);
        var map = DataAssets.All<RunMap>().Single();
        Assert.True(map.HasBegun);
        Assert.Equal(10, KeptDecks.Get("run").Sum(c => c.Count));
        map.Go(map.Choices[0], scene: false);
        // (The battle's scene is played beside it here: the same run, which is kept with the game.)
        var battle = SceneFile.Copy(scenes["Card Run Battle"]);
        using var fight = new GameSession(battle);
        map.Begin(5);
        map.Go(map.Choices[0], scene: false);
        void Fight(float seconds) { for (var t = 0f; t < seconds; t += 1 / 30f) fight.Tick(1 / 30f); }
        Fight(1);
        var it = fight.Scene.Active<CardBattle>().Single();
        var player = it.Cards!;
        Assert.True(it.Foes.Count is 1 or 2, $"{it.Foes.Count} foes");
        for (var turn = 0; turn < 15 && !it.IsOver; turn++)
        {
            while (!it.IsOver && player.Cards!.Cards.FirstOrDefault(player.CanPlay) is { } card)
            {
                Assert.True(player.Play(card, card.Info!.WantsTarget ? it.Foes[0].Entity!.Get<CardTarget>() : null));
                Fight(.6f);
            }
            player.EndTurn();
            Fight(3.5f);
        }
        Assert.Equal(BattleState.Won, it.State);
        Assert.True(fight.Scene.All().Single(e => e.Name == "Card Choice").Active);
        Assert.InRange(CardBattle.KeptHealth("run")!.Value, 10, 60);
    });

    static void With(Action<string?> what)
    {
        using var dir = new TempDir();
        var project = Environment.GetEnvironmentVariable("GEEWIZ_BUILD_RUNDEMO") is { Length: > 0 } wanted ? wanted : null;
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = project ?? dir.Path;
        ScriptTypes.Set(Scripts);
        Input.Reset();
        Screen.SetGameView(Vector2.Zero, new(1920, 1080), new(1920, 1080));
        try { what(project); }
        finally { DataAssets.ProjectRoot = before; ScriptTypes.Set([]); Input.Reset(); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "CardRun.cs");

    static CardEffect Do(EffectDoes does, int amount, CardStatus? status = null, EffectOn on = EffectOn.TheUsual, int times = 1) => new() { Does = does, Amount = amount, Status = status, On = on, Times = times };
    static CardEffect Hit(int amount, int times = 1, EffectOn on = EffectOn.TheUsual) => Do(EffectDoes.Damage, amount, on: on, times: times);
    static CardEffect Guard(int amount) => Do(EffectDoes.Guard, amount);
    static CardEffect Give(CardStatus status, int amount, EffectOn on = EffectOn.TheUsual) => Do(EffectDoes.GiveStatus, amount, status, on);

    static Dictionary<string, Scene> Make()
    {
        var venom = Save(new CardStatus { Title = "Venom", Icon = BoardIcon.Drop, Color = new(.55f, .9f, .35f, 1), HurtsEachTurn = 1 }, "Venom");
        var shaken = Save(new CardStatus { Title = "Shaken", Icon = BoardIcon.Down, Color = new(.7f, .6f, 1, 1), DealtTimes = .75f }, "Shaken");
        var cracked = Save(new CardStatus { Title = "Cracked", Icon = BoardIcon.Bolt, Color = new(1, .7f, .35f, 1), TakenTimes = 1.5f }, "Cracked");
        var might = Save(new CardStatus { Title = "Might", Icon = BoardIcon.Up, Color = new(1, .45f, .35f, 1), Good = true, Wears = StatusWears.Never, DamageDealt = 1 }, "Might");
        var thorns = Save(new CardStatus { Title = "Thorns", Icon = BoardIcon.Star, Color = new(.95f, .85f, .5f, 1), Good = true, Wears = StatusWears.Never, HurtsBack = 1 }, "Thorns");

        var cards = new Dictionary<string, CardInfo>();
        void Card(string title, int cost, string kind, Vector4 color, CardRarity rarity, CardEffect[] effects, CardEffect[] better, bool exhausts = false, int cheaper = 0)
        {
            var up = Save(new CardInfo { Title = title + "+", Cost = cost - cheaper, Kind = kind, Color = color, Rarity = rarity, Effects = [.. better], Exhausts = exhausts }, title + "+");
            cards[title] = Save(new CardInfo { Title = title, Cost = cost, Kind = kind, Color = color, Rarity = rarity, Effects = [.. effects], Exhausts = exhausts, Upgraded = up }, title);
        }
        Card("Cut", 1, "Attack", Red, CardRarity.Common, [Hit(6)], [Hit(9)]);
        Card("Block", 1, "Skill", Blue, CardRarity.Common, [Guard(5)], [Guard(8)]);
        Card("Venom Dart", 1, "Attack", Green, CardRarity.Common, [Hit(3), Give(venom, 3)], [Hit(4), Give(venom, 5)]);
        Card("Shield Bash", 2, "Attack", Red, CardRarity.Common, [Hit(8), Guard(6)], [Hit(11), Guard(8)]);
        Card("Flurry", 1, "Attack", Red, CardRarity.Uncommon, [Hit(3, 3)], [Hit(4, 3)]);
        Card("Crack", 2, "Attack", Gold, CardRarity.Uncommon, [Hit(9), Give(cracked, 2)], [Hit(12), Give(cracked, 3)]);
        Card("War Cry", 0, "Skill", Blue, CardRarity.Uncommon, [Give(shaken, 2, EffectOn.AllFoes)], [Give(shaken, 3, EffectOn.AllFoes), Do(EffectDoes.Draw, 1)], exhausts: true);
        Card("Sweep", 1, "Attack", Red, CardRarity.Common, [Hit(5, on: EffectOn.AllFoes)], [Hit(8, on: EffectOn.AllFoes)]);
        Card("Focus", 1, "Skill", Blue, CardRarity.Common, [Do(EffectDoes.Draw, 2)], [Do(EffectDoes.Draw, 3)]);
        Card("Rally", 1, "Power", Purple, CardRarity.Uncommon, [Give(might, 2)], [Give(might, 3)], exhausts: true);
        Card("Bramble Coat", 1, "Power", Purple, CardRarity.Rare, [Give(thorns, 3)], [Give(thorns, 5)], exhausts: true);
        Card("Second Wind", 1, "Skill", Green, CardRarity.Rare, [Do(EffectDoes.Heal, 6), Do(EffectDoes.Energy, 1)], [Do(EffectDoes.Heal, 9), Do(EffectDoes.Energy, 2)], exhausts: true);
        Card("Whetstone", 1, "Skill", Gold, CardRarity.Rare, [Do(EffectDoes.UpgradeHand, 1)], [Do(EffectDoes.UpgradeHand, 1)], exhausts: true, cheaper: 1);
        Card("Comet", 3, "Attack", Gold, CardRarity.Legendary, [Hit(26)], [Hit(34)]);

        var design = Save(new CardDesign { UncommonFoil = .15f, BackColor = new(.24f, .12f, .16f, 1), Pattern = CardBackPattern.Rays }, "Run Design");
        var deck = Save(new CardDeck { Title = "My Deck", Fewest = 10, Most = 30, MostOfEach = 4, Cards = [.. new[] { ("Cut", 4), ("Block", 4), ("Venom Dart", 1), ("Shield Bash", 1) }.Select(c => new CardCount { Card = cards[c.Item1], Count = c.Item2 })] }, "First Deck");
        var all = Save(new CardDeck { Title = "Every Card", Cards = [.. cards.Values.Select(c => new CardCount { Card = c, Count = c.Rarity switch { CardRarity.Common => 4, CardRarity.Uncommon => 2, _ => 1 } })] }, "Every Card");
        var stops = CardInspectors.UsualStops();
        foreach (var stop in stops) if (stop.Title is "Fight" or "Hard Fight" or "Last Foe") stop.Scenes = "Card Run Battle";
        var map = Save(new RunMap { Title = "The Long Road", Floors = 10, Width = 5, Roads = 4, Stops = stops }, "Long Road");
        return new() { ["Card Run"] = Road(map, deck, all, design), ["Card Run Battle"] = Battle(map, deck, all, design), ["Card Run Deck"] = Builder(deck, all, design) };

        Scene Battle(RunMap map, CardDeck deck, CardDeck all, CardDesign design)
        {
            var scene = Scene.CreateNatural("Card Run Battle");
            var eyes = scene.Active<Camera>().Single().Entity!;
            (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 2.6f, 6.6f), new(-13, 0, 0));
            Stage(scene);
            var screen = Screen_(scene);
            Entity Pile(string name, float x, CardPile pile)
            {
                var e = scene.Create(name, eyes);
                (e.Transform.Position, e.Transform.Rotation, e.Transform.Scale) = (new(x, -1.42f, -3.6f), new(-62, 0, 0), new(.62f));
                e.Add(new MeshRenderer { Shader = "Card" });
                pile.Design = design;
                e.Add(pile);
                return e;
            }
            var draw = Pile("Draw Pile", -2.35f, new() { Deck = deck, KeptAs = "run" });
            var used = Pile("Used Pile", 2.35f, new() { FaceUp = true, Mess = 6, Shuffled = false });
            var hand = scene.Create("Hand", eyes);
            hand.Transform.Position = new(0, -1.42f, -3.4f);
            hand.Add(new CardHand { CardSize = .95f });

            var hero = scene.Create("Hero");
            hero.Transform.Position = new(-2.7f, 0, -.6f);
            Body(scene, hero, new(.24f, .42f, .66f), 1, horns: false, shield: true);
            hero.Add(new Health { Most = 60, Current = 60 });
            hero.Add(new Fighter { Side = FighterSide.Player, Title = "You" });

            Entity Foe(Entity parent, string name, float x, int health, Vector3 color, float size, bool horns, MoveOrder order, params CardMove[] moves)
            {
                var e = scene.Create(name, parent);
                e.Transform.Position = new(x, 0, -.8f);
                Body(scene, e, color, size, horns, shield: false);
                e.Add(new Health { Most = health, Current = health, WhenGone = WhenGone.TurnOff, GoneDelay = .45f });
                e.Add(new Fighter { Moves = [.. moves], Order = order, LabelHeight = 1.05f * size + .25f });
                e.Add(new CardTarget { Size = new(1.5f * size, 2.4f * size, 1.4f), Center = new(0, 0, 0) });
                return e;
            }
            CardMove Move(string title, params CardEffect[] effects) => new() { Title = title, Effects = [.. effects] };
            Entity Group(string name, Entity? parent = null, bool on = true) { var e = scene.Create(name, parent); e.Active = on; return e; }
            var easy = Group("Easy Fights");
            var one = Group("Moss Pair", easy);
            Foe(one, "Moss Imp", 1.1f, 16, new(.32f, .5f, .22f), .8f, false, MoveOrder.AtRandom, Move("Scratch", Hit(5)), Move("Spores", Give(shaken, 1)));
            Foe(one, "Moss Brute", 3, 24, new(.24f, .4f, .2f), 1.05f, true, MoveOrder.AtRandom, Move("Swing", Hit(7)), Move("Bark Up", Guard(6), Hit(3)));
            var two = Group("Ember Hound", easy, false);
            Foe(two, "Ember Hound", 2.1f, 36, new(.62f, .26f, .12f), 1.1f, true, MoveOrder.OneAfterAnother, Move("Growl", Give(might, 2)), Move("Bite", Hit(6)), Move("Double Bite", Hit(4, 2)));
            var three = Group("Venom Twins", easy, false);
            Foe(three, "Left Twin", 1.1f, 18, new(.42f, .28f, .55f), .8f, false, MoveOrder.AtRandom, Move("Spit", Hit(2), Give(venom, 2)), Move("Nip", Hit(5)));
            Foe(three, "Right Twin", 3, 18, new(.5f, .26f, .48f), .8f, false, MoveOrder.AtRandom, Move("Nip", Hit(5)), Move("Coil", Guard(7)));
            var hard = Group("Hard Fight", on: false);
            Foe(hard, "Stone Warden", 2.1f, 64, new(.42f, .44f, .5f), 1.35f, true, MoveOrder.OneAfterAnother, Move("Set Its Feet", Guard(10), Give(thorns, 1)), Move("Slam", Hit(12)), Move("Crush", Hit(8), Give(cracked, 2)));
            var last = Group("Last Foe", on: false);
            Foe(last, "The Hollow King", 2.1f, 130, new(.3f, .2f, .42f), 1.6f, true, MoveOrder.AtRandom, new CardMove { Title = "Rise", Opens = true, Effects = [Give(might, 2), Guard(12)] }, Move("Cleave", Hit(14)), Move("Many Hands", Hit(4, 4)),
                Move("Dread", Give(shaken, 2), Give(cracked, 2)), new CardMove { Title = "Last Breath", BelowHealth = .35f, Chance = 2, Effects = [Hit(22)] });

            Put(scene, screen, "Fighters", new UIFighters { BarsBelow = .85f });
            var end = Put(scene, screen, "End Turn", new UIButton { Text = "End Turn  <size=70%>E</size>", Anchor = UIAnchor.BottomRight, Offset = new(-48, -250), Size = new(230, 68) });
            var says = Put(scene, screen, "Says", new UIText { Text = "", Anchor = UIAnchor.Top, Offset = new(0, 130), Size = new(1400, 90), FontSize = 54, OutlineWidth = 3 });
            var choice = Put(scene, screen, "Card Choice", new UICardChoice { StartsAs = deck, From = all, KeptAs = "run", Design = design, ThenGoesTo = "Card Run", Heading = "You won! Choose a card for your deck" });
            choice.Active = false;
            var table = scene.Create("Battle");
            table.Add(new CardPlayer { DrawPile = draw, DiscardPile = used, Hand = hand });
            table.Add(new CardBattle { EndTurnButton = end, KeepHealthAs = "run" });
            table.Add(new RunBattle { map = map, easy = easy, hard = hard, last = last, choice = choice, says = says });
            return scene;
        }
    }

    static Entity Put(Scene scene, Entity screen, string name, UIElement element) { var e = scene.Create(name, screen); e.Add(element); return e; }
    static Entity Screen_(Scene scene) { var e = scene.Create("Screen"); e.Add(new Canvas()); return e; }

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 c, float smooth = .3f)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        (r.Properties["Color"], r.Properties["Smoothness"]) = ([c.X, c.Y, c.Z, 1], [smooth]);
        return r;
    }

    static void Stage(Scene scene)
    {
        void Block(string name, PrimitiveShape shape, Vector3 at, Vector3 size, Vector3 color, float smooth = .15f) { var e = scene.Create(name); (e.Transform.Position, e.Transform.Scale) = (at, size); e.Add(Paint(shape, color, smooth)); }
        Block("Ground", PrimitiveShape.Cube, new(0, -1.15f, -60), new(260, .3f, 150), new(.16f, .19f, .13f));
        Block("Path", PrimitiveShape.Cube, new(0, -1.02f, -.8f), new(11, .1f, 3.4f), new(.27f, .24f, .20f));
        var luck = new RandomStream(4);
        for (var i = 0; i < 26; i++)
        {
            var (x, z, tall) = (luck.Range(-13, 13), luck.Range(-18, -5), luck.Range(3, 7));
            Block($"Pillar {i + 1}", PrimitiveShape.Cylinder, new(x, -1 + tall / 2, z), new(luck.Range(.5f, 1.1f), tall / 2, luck.Range(.5f, 1.1f)), new Vector3(.25f, .27f, .28f) * luck.Range(.7f, 1.2f));
        }
    }

    /// <summary>A little figure out of plain shapes, standing on the path.</summary>
    static void Body(Scene scene, Entity on, Vector3 color, float size, bool horns, bool shield)
    {
        void Part(string name, PrimitiveShape shape, Vector3 at, Vector3 scale, Vector3 c, Vector3 turn = default, float smooth = .35f)
        {
            var e = scene.Create(name, on);
            (e.Transform.Position, e.Transform.Scale, e.Transform.Rotation) = (at * size + new Vector3(0, size - 1, 0), scale * size, turn);
            e.Add(Paint(shape, c, smooth));
        }
        Part("Body", PrimitiveShape.Capsule, new(0, -.2f, 0), new(.95f, .78f, .8f), color);
        Part("Head", PrimitiveShape.Sphere, new(0, .72f, .08f), new(.72f), color * 1.15f);
        foreach (var side in new[] { -1, 1 })
        {
            Part("Eye", PrimitiveShape.Sphere, new(side * .16f, .78f, .40f), new(.15f), new(.95f, .93f, .85f), smooth: .8f);
            Part("Pupil", PrimitiveShape.Sphere, new(side * .16f, .77f, .465f), new(.07f), new(.03f, .03f, .04f), smooth: .8f);
            Part("Arm", PrimitiveShape.Capsule, new(side * .56f, -.12f, .08f), new(.26f, .4f, .26f), color * .85f, new(0, 0, side * 14));
            if (horns) Part("Horn", PrimitiveShape.Capsule, new(side * .24f, 1.12f, .04f), new(.13f, .26f, .13f), new(.85f, .78f, .62f), new(0, 0, side * -18));
        }
        if (!shield) return;
        Part("Shield", PrimitiveShape.Cylinder, new(.62f, -.15f, .34f), new(.72f, .05f, .72f), new(.72f, .55f, .24f), new(90, 0, 0), .7f);
        Part("Helmet", PrimitiveShape.Sphere, new(0, .9f, .02f), new(.78f, .55f, .78f), new(.5f, .53f, .6f), smooth: .75f);
    }

    static Scene Plain(string name)
    {
        var scene = Scene.CreateNatural(name);
        var eyes = scene.Active<Camera>().Single().Entity!;
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 1.6f, 7), new(2, 0, 0));
        Stage(scene);
        return scene;
    }

    static Scene Road(RunMap map, CardDeck deck, CardDeck all, CardDesign design)
    {
        var scene = Plain("Card Run");
        var screen = Screen_(scene);
        var says = Put(scene, screen, "Says", new UIText { Anchor = UIAnchor.Top, Offset = new(0, 22), Size = new(1500, 60), FontSize = 36, OutlineWidth = 3, Text = "" });
        var health = Put(scene, screen, "Health", new UIText { Anchor = UIAnchor.TopLeft, Offset = new(36, 26), Size = new(560, 50), FontSize = 28, Align = TextAlign.Left, OutlineWidth = 2, Text = "" });
        var road = Put(scene, screen, "Map", new UIRunMap { Map = map, Size = new(1120, 900), Offset = new(0, 40) });
        foreach (var (name, at, method, to) in new[] { ("New Run", -196, "NewRun", ""), ("My Deck", -118, "ShowDeck", ""), ("Deck Builder", -40, "", "Card Run Deck") })
            Put(scene, screen, name, new UIButton { Text = name, Anchor = UIAnchor.BottomLeft, Offset = new(40, at), Size = new(270, 62), Method = method, SceneTarget = to, Target = method.Length > 0 ? road : null });
        // (Over the buttons, so it is the last on the screen.)
        var choice = Put(scene, screen, "Card Choice", new UICardChoice { StartsAs = deck, From = all, KeptAs = "run", Design = design });
        choice.Active = false;
        road.Add(new RunRoad { map = map, choice = choice, says = says, health = health });
        return scene;
    }

    static Scene Builder(CardDeck deck, CardDeck all, CardDesign design)
    {
        var scene = Plain("Card Run Deck");
        var screen = Screen_(scene);
        Put(scene, screen, "Deck Builder", new UIDeckBuilder { Deck = deck, Collection = all, KeptAs = "my deck", Design = design, DoneGoesTo = "Card Run", Size = new(1660, 940) });
        Put(scene, screen, "Help", new UIText { Anchor = UIAnchor.Bottom, Offset = new(0, -18), Size = new(1600, 40), FontSize = 22, OutlineWidth = 2, Text = "Click a card to add it, and in the deck to take it out. The next new run starts with this deck." });
        return scene;
    }
}
