using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")] // ScriptTypes and DataAssets.ProjectRoot are shared
public sealed class CardBattleTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _before = DataAssets.ProjectRoot;
    readonly Scene _scene = Scene.CreateDefault();

    public CardBattleTests()
    {
        DataAssets.ProjectRoot = _dir.Path;
        Input.Reset();
        Screen.SetGameView(Vector2.Zero, new(1920, 1080), new(1920, 1080));
        var eyes = _scene.Active<Camera>().Single().Entity!;
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 0, 8), default);
    }

    public void Dispose()
    {
        DataAssets.ProjectRoot = _before;
        Input.Reset();
        _dir.Dispose();
    }

    static readonly Func<EffectDoes, int, CardEffect> E = (does, amount) => new() { Does = does, Amount = amount };
    static CardStatus Venom => new() { Title = "Venom", HurtsEachTurn = 1 };
    static CardStatus Might => new() { Title = "Might", Good = true, Wears = StatusWears.Never, DamageDealt = 1 };
    static CardStatus Shaken => new() { Title = "Shaken", DealtTimes = .75f };
    static CardStatus Cracked => new() { Title = "Cracked", TakenTimes = 1.5f };

    T Save<T>(T asset, string name) where T : DataAsset { Assert.True(DataAssets.Save(asset, $"Assets/{name}.asset", out var error), error); return DataAssets.Load<T>($"Assets/{name}.asset")!; }

    static void Run(GameSession game, float seconds) { for (var t = 0f; t < seconds; t += 1 / 60f) game.Tick(1 / 60f); }

    Entity Foe(int health, params CardMove[] moves)
    {
        var e = _scene.Create("Foe");
        e.Transform.Position = new(1, 0, 0);
        e.Add(new Health { Most = health, Current = health, WhenGone = WhenGone.TurnOff, GoneDelay = 0 });
        e.Add(new Fighter { Moves = [.. moves], Order = MoveOrder.OneAfterAnother });
        e.Add(new CardTarget());
        return e;
    }

    (GameSession Game, CardBattle Battle, CardPlayer Player, Fighter Hero, Fighter Foe) Battle(CardInfo card, Entity? foe = null, Action<CardBattle>? set = null)
    {
        foe ??= Foe(30, new CardMove { Effects = [E(EffectDoes.Damage, 7)] });
        Entity Cards(string name, Component c) { var e = _scene.Create(name); e.Add(new MeshRenderer { Shader = "Card" }); e.Add(c); return e; }
        var draw = Cards("Draw", new CardPile { StartsWith = [new() { Card = card, Count = 20 }] });
        var used = Cards("Used", new CardPile { Shuffled = false });
        var hand = Cards("Hand", new CardHand());
        var table = _scene.Create("Table");
        table.Add(new CardPlayer { DrawPile = draw, DiscardPile = used, Hand = hand, DealGap = 0, ShowSeconds = 0 });
        table.Add(new Health { Most = 50, Current = 50 });
        table.Add(new Fighter { Side = FighterSide.Player });
        var battle = new CardBattle { FoeSeconds = .1f, Seed = 3 };
        set?.Invoke(battle);
        table.Add(battle);
        var game = new GameSession(SceneFile.Copy(_scene));
        var there = game.Scene.All().Single(e => e.Name == "Table");
        Run(game, .3f);
        return (game, there.Get<CardBattle>()!, there.Get<CardPlayer>()!, there.Get<Fighter>()!, game.Scene.Active<Fighter>().First(f => f.Side == FighterSide.Foe));
    }

    [Fact]
    public void TurnsGoRound_GuardTakesTheBlow_AndTheFoeDoesWhatItShowed()
    {
        var card = Save(new CardInfo { Title = "Both", Cost = 1, Effects = [E(EffectDoes.Damage, 6), E(EffectDoes.Guard, 5)] }, "Both");
        var (game, battle, player, hero, foe) = Battle(card);
        using var _ = game;
        Assert.Equal((BattleState.PlayersTurn, 5), (battle.State, player.Cards!.Count));
        Assert.Equal(7, foe.Next!.Effects[0].Amount);
        Assert.True(card.WantsTarget);
        Assert.False(player.Play(player.Cards.Cards[0]));                                     // it has to be aimed
        Assert.True(player.Play(player.Cards.Cards[0], foe.Entity!.Get<CardTarget>()));
        Assert.Equal((24f, 5, 2), (foe.Health!.Current, hero.Guard, player.Energy));
        player.EndTurn();
        Run(game, .5f);
        Assert.Equal((48f, 2, BattleState.PlayersTurn), (hero.Health!.Current, player.Turn, battle.State));
        Assert.Equal(0, hero.Guard);                                                          // and it's gone by the next turn
    }

    [Fact]
    public void Statuses_CountInBlows_HurtEachTurn_AndWearOff()
    {
        var (venom, might, shaken, cracked) = (Save(Venom, "Venom"), Save(Might, "Might"), Save(Shaken, "Shaken"), Save(Cracked, "Cracked"));
        var (game, _, player, hero, foe) = Battle(Save(new CardInfo { Title = "Hit", Effects = [E(EffectDoes.Damage, 6)] }, "Hit"));
        using var __ = game;
        hero.Give(might, 2);
        Assert.Equal(8, hero.DamageTo(foe, 6));
        foe.Give(cracked, 2);
        Assert.Equal(12, hero.DamageTo(foe, 6));
        hero.Give(shaken);
        Assert.Equal(9, hero.DamageTo(foe, 6));
        Run(game, .05f);
        Assert.Contains("9", player.Cards!.Cards[0].Copy!.Text);                              // the card says so
        foe.Give(venom, 3);
        Assert.Equal((3, 3), (foe.Has(venom), foe.Has("venom")));
        player.EndTurn();
        Run(game, .5f);
        Assert.Equal(27, foe.Health!.Current);
        Assert.Equal((2, 1, 0, 2), (foe.Has(venom), foe.Has(cracked), hero.Has(shaken), hero.Has(might)));
        Assert.Contains("Loses 2 health", venom.Say(2));
        Assert.Contains("25% less", shaken.Say(1));
    }

    [Fact]
    public void AFoesOwnGift_IsStillThereOnItsNextTurn_AndThornsHurtBack()
    {
        var rage = Save(new CardStatus { Title = "Rage", Good = true, DamageDealt = 5 }, "Rage");
        var thorns = Save(new CardStatus { Title = "Thorns", Good = true, Wears = StatusWears.Never, HurtsBack = 3 }, "Thorns");
        var foe = Foe(30, new CardMove { Title = "Growl", Effects = [new() { Does = EffectDoes.GiveStatus, Status = rage, Amount = 1 }] }, new CardMove { Title = "Bite", Effects = [new() { Does = EffectDoes.Damage, Amount = 4, Times = 2 }] });
        var (game, _, player, hero, it) = Battle(Save(new CardInfo { Title = "Wait" }, "Wait"), foe);
        using var __ = game;
        hero.Give(thorns);
        player.EndTurn();
        Run(game, .5f);
        Assert.Equal((1, "Bite"), (it.Has(rage), it.Next!.Title));
        Assert.Equal("9×2", UIFighters.Signs(it, it.Next, game.Scene)[0].Text);
        player.EndTurn();
        Run(game, .5f);
        Assert.Equal((50 - 18, 30 - 6, 0), ((int)hero.Health!.Current, (int)it.Health!.Current, it.Has(rage)));
        Assert.Equal("Growl", it.Next!.Title);
    }

    [Fact]
    public void WinningKeepsHealthForTheNextBattle_AndLosingEndsIt()
    {
        var (game, battle, player, hero, foe) = Battle(Save(new CardInfo { Title = "Hit", Effects = [E(EffectDoes.Damage, 30)] }, "Hit"), set: b => b.KeepHealthAs = "run");
        using (game)
        {
            hero.LoseHealth(12);
            player.Play(player.Cards!.Cards[0], foe.Entity!.Get<CardTarget>());
            Run(game, .2f);
            Assert.Equal((BattleState.Won, false), (battle.State, player.IsTurn));
            Assert.Equal(38, CardBattle.KeptHealth("run"));
            hero.LoseHealth(1000);
            Run(game, .1f);
            Assert.Equal(BattleState.Won, battle.State);                                      // over is over
        }
    }

    [Fact]
    public void AFoeAtRandom_DoesNotRepeatItselfTooOften_OpensAsTold_AndKeepsSomeForLater()
    {
        var foe = _scene.Create("Foe");
        var health = new Health { Most = 100, Current = 100 };
        foe.Add(health);
        var it = new Fighter { Moves = [new() { Title = "Open", Opens = true }, new() { Title = "A", MostRunning = 2, Chance = 5 }, new() { Title = "B", MostRunning = 1 }, new() { Title = "Late", BelowHealth = .5f, Chance = 50, MostRunning = 0 }] };
        foe.Add(it);
        var luck = new RandomStream(5);
        var said = Enumerable.Range(0, 200).Select(_ => { it.ChooseNext(luck); return it.Next!.Title; }).ToList();
        Assert.Equal("Open", said[0]);
        Assert.Single(said, "Open");
        Assert.DoesNotContain("Late", said);
        Assert.DoesNotContain("AAA", string.Concat(said.Skip(1)));
        Assert.DoesNotContain("BB", string.Concat(said.Skip(1)));
        health.Current = 40;
        it.ChooseNext(luck); it.ChooseNext(luck); it.ChooseNext(luck);
        Assert.Contains(it.Next!.Title, new[] { "Late", "A", "B" });
        Assert.Contains("Late", Enumerable.Range(0, 20).Select(_ => { it.ChooseNext(luck); return it.Next!.Title; }));
    }

    [Fact]
    public void CardsWriteTheirOwnText_AndUpgradeForNow_OrForGood()
    {
        var weak = Save(Shaken, "Shaken");
        var card = Save(new CardInfo { Title = "Slam", Exhausts = true, Effects = [new() { Does = EffectDoes.Damage, Amount = 9, On = EffectOn.AllFoes }, new() { Does = EffectDoes.GiveStatus, Status = weak, Amount = 1 }] }, "Slam");
        Assert.Equal("Deal <b>9</b> damage to every foe.\nGive <b>1</b> Shaken.\n<i>Exhaust.</i>", CardFaces.Fill(card));
        var better = CardInspectors.Better(card, "Assets/Slam.asset")!;
        Assert.Equal(("Slam+", 12, 2, 9), (better.Title, better.Effects[0].Amount, better.Effects[1].Amount, card.Effects[0].Amount));
        Assert.Same(better, card.Upgraded);
        Assert.Equal("Deal {Damage}, {Shaken}".Replace("{Damage}", "9").Replace("{Shaken}", "1"), CardFaces.Fill(new CardInfo { Text = "Deal {Damage}, {Shaken}", Effects = card.Effects }));

        using var game = new GameSession(Scene.CreateDefault());
        KeptDecks.Set("run", [new() { Card = card, Count = 2 }]);
        Assert.True(KeptDecks.Upgrade("run", card));
        Assert.False(KeptDecks.Upgrade("run", better));
        Assert.Equal([("Slam", 1), ("Slam+", 1)], KeptDecks.Get("run").Select(c => (c.Card!.Title, c.Count)));
        var pile = new CardPile { KeptAs = "run" };
        game.Scene.Create("Pile").Add(pile);
        Assert.Equal(2, pile.Count);
        KeptDecks.Lose("run", card);
        KeptDecks.Lose("run", better);
        Assert.True(KeptDecks.Has("run"));                                                    // an empty deck isn't no deck
        Assert.Empty(KeptDecks.Get("run"));
    }

    static readonly RunMap Plan = new() { Floors = 14, Width = 6, Roads = 5, Stops = CardInspectors.UsualStops() };

    [Fact]
    public void EveryMap_HasAWayToAndFromEveryStop_NoRoadsCross_AndTheRulesHold()
    {
        for (var seed = 1; seed <= 300; seed++)
        {
            var map = Plan.Draw(seed);
            Assert.True(map.Count(s => s.Floor == 1) > 1);
            Assert.Equal("Last Foe", Assert.Single(map, s => s.Floor == 14).Kind.Title);
            Assert.All(map, s => { Assert.True(s.Floor == 14 || s.Next.Count > 0); Assert.True(s.Floor == 1 || s.Before.Count > 0); Assert.All(s.Next, n => Assert.Equal(s.Floor + 1, n.Floor)); });
            Assert.All(map.Where(s => s.Floor == 1), s => Assert.Equal("Fight", s.Kind.Title));
            Assert.DoesNotContain(map, s => s.Floor < 5 && s.Kind.Title is "Hard Fight" or "Rest" && s.Floor < 5);
            Assert.DoesNotContain(map, s => s.Kind.NotTwiceRunning && s.Next.Any(n => n.Kind == s.Kind));
            foreach (var a in map) foreach (var b in map)
                if (a.Floor == b.Floor && a.Column < b.Column && a.Floor < 13) Assert.True(a.Next.Max(n => n.Column) <= b.Next.Min(n => n.Column), $"seed {seed}: roads cross at floor {a.Floor}");
        }
        Assert.Equal(Plan.Draw(9).Select(s => (s.Id, s.Kind.Title, s.Seed)), Plan.Draw(9).Select(s => (s.Id, s.Kind.Title, s.Seed)));
    }

    [Fact]
    public void ARun_GoesOnlyWhereRoadsLead_AndIsRemembered()
    {
        var plan = Save(new RunMap { Floors = 4, Stops = CardInspectors.UsualStops() }, "Road");
        using var game = new GameSession(Scene.CreateDefault());
        Assert.False(plan.HasBegun);
        plan.Begin(11);
        Assert.Null(plan.Here);
        Assert.False(plan.Go(plan.Map[^1]));
        while (!plan.IsAtTheEnd) Assert.True(plan.Go(plan.Choices[0]));
        Assert.Equal((4, 4), (plan.Here!.Floor, plan.Been.Count));
        plan.Begin(12);
        Assert.Empty(plan.Been);
    }

    // ---------------------------------------------------------------- the screens

    T Screen_<T>(GameSession game) where T : UIBoard { UISystem.Draw(game.Scene, new(1920, 1080), new NoPaint()); return game.Scene.Active<T>().Single(); }

    sealed class NoPaint : IUIPainter
    {
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) { }
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) { }
        public void Text(Vector2 position, string text, float size, Vector4 color) { }
        public Vector2 Measure(string text, float size) => new(text.Length * size * .5f, size);
    }

    GameSession Show(UIBoard board)
    {
        var canvas = _scene.Create("Canvas");
        canvas.Add(new Canvas());
        _scene.Create("Board", canvas).Add(board);
        return new GameSession(SceneFile.Copy(_scene));
    }

    [Fact]
    public void TheDeckBuilder_KeepsToTheRules_AndWhatItMakesIsPlayedWith()
    {
        var (a, b) = (Save(new CardInfo { Title = "Ant", Kind = "Bug", Cost = 1 }, "Ant"), Save(new CardInfo { Title = "Bear", Kind = "Beast", Cost = 3 }, "Bear"));
        a.Upgraded = Save(new CardInfo { Title = "Ant+", Kind = "Bug" }, "Ant+");
        Assert.True(DataAssets.Save(a, "Assets/Ant.asset", out _));
        var deck = Save(new CardDeck { Fewest = 3, Most = 4, MostOfEach = 2, Cards = [new() { Card = a, Count = 1 }] }, "Deck");
        using var game = Show(new UIDeckBuilder { Deck = deck, KeptAs = "mine", DoneGoesTo = "" });
        var builder = Screen_<UIDeckBuilder>(game);
        Assert.True(builder.Click("card Bear"));
        Assert.False(builder.Click("card Ant+"));                                             // better ones are earned
        Assert.Single(builder.Problems());
        builder.Click("card Ant"); builder.Click("card Ant");
        Assert.Equal([("Ant", 2), ("Bear", 1)], builder.Cards.Select(c => (c.Card!.Title, c.Count)));
        Assert.Empty(builder.Problems());
        builder.Click("kind Beast");
        builder = Screen_<UIDeckBuilder>(game);
        Assert.False(builder.Click("card Ant"));
        builder.Click("deck Ant");
        Assert.Equal(1, builder.Cards.Single(c => c.Card!.Title == "Ant").Count);
        Assert.Equal(2, KeptDecks.Get("mine").Sum(c => c.Count));
        Assert.Equal(1, deck.Count);                                                          // the file is as it was
    }

    [Fact]
    public void ChoosingACard_ChangesTheKeptDeck()
    {
        var a = Save(new CardInfo { Title = "Ant" }, "Ant");
        a.Upgraded = Save(new CardInfo { Title = "Ant+" }, "Ant+");
        Assert.True(DataAssets.Save(a, "Assets/Ant.asset", out _));
        var deck = Save(new CardDeck { Cards = [new() { Card = a, Count = 2 }] }, "Deck");
        using var game = Show(new UICardChoice { StartsAs = deck, KeptAs = "run", For = CardChoiceFor.Upgrade });
        var choice = Screen_<UICardChoice>(game);
        Assert.Equal(2, choice.Cards.Count);
        choice.Click("card 0");
        Assert.True(choice.Entity!.Active);                                                   // it shows what it becomes first
        choice = Screen_<UICardChoice>(game);
        choice.Click("yes");
        Assert.False(choice.Entity!.Active);
        Assert.Equal(["Ant", "Ant+"], KeptDecks.Get("run").Select(c => c.Card!.Title));
        choice.Open(CardChoiceFor.Reward);
        Assert.Equal(["Ant"], Screen_<UICardChoice>(game).Cards.Select(c => c.Title));
        choice.Click("card 0");
        choice.Open(CardChoiceFor.Remove);
        Screen_<UICardChoice>(game).Click("card 0");
        Assert.Equal(2, KeptDecks.Get("run").Sum(c => c.Count));
    }

    [Fact]
    public void TheMapScreen_TakesClicks_OnlyWhereTheRoadsLead()
    {
        var plan = Save(new RunMap { Floors = 6, Stops = CardInspectors.UsualStops() }, "Road");
        using var game = Show(new UIRunMap { Map = plan });
        plan.Begin(4);
        var map = Screen_<UIRunMap>(game);
        map.Click("stop " + plan.Map[^1].Id);
        Assert.Null(plan.Here);
        var first = plan.Choices[1];
        // With the mouse, as a player would.
        var spot = map.Spots.Single(s => s.Id == "stop " + first.Id);
        foreach (var down in new[] { false, true, false }) UISystem.HandlePointer(game.Scene, new(1920, 1080), (spot.Min + spot.Max) / 2, down);
        Assert.Equal(first.Id, plan.Here?.Id);
        Assert.True(map.Hovered);
    }

    [Fact]
    public void TheEditor_MakesABattleThatRuns_AndFindsWhatIsMissing()
    {
        Save(new CardInfo { Title = "Hit", Effects = [E(EffectDoes.Damage, 6)] }, "Hit");
        var editor = new Host.EditorContext();
        CardInspectors.CreateBattle(editor);
        CardInspectors.CreateBuilder(editor); CardInspectors.CreateChoice(editor); CardInspectors.CreateMap(editor);
        var scene = editor.Scenes.Active;
        using var game = new GameSession(SceneFile.Copy(scene));
        Run(game, 2);
        Assert.Equal(BattleState.PlayersTurn, game.Scene.Active<CardBattle>().Single().State);
        Assert.Equal(2, game.Scene.Active<CardPlayer>().Single().Cards!.Count);        // two of every card in the project
        Screen_<UIFighters>(game);
        Assert.Equal(typeof(CardStatus), ScriptTypes.DataTypes.First(t => t.Name == "CardStatus"));
    }
}
