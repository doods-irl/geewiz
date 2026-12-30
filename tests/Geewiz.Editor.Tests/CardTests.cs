using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A card class as a project would write one.</summary>
public class TestStrike : CardInfo
{
    public int Damage = 6;
    public static int Dealt;
    public override void Played(CardPlay play) => Dealt += Damage;
    public override bool CanPlay(CardPlayer player) => Damage > 0;
}

[Collection("Prefabs")] // ScriptTypes and DataAssets.ProjectRoot are shared
public sealed class CardTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _before = DataAssets.ProjectRoot;
    readonly Scene _scene = Scene.CreateDefault();

    public CardTests()
    {
        DataAssets.ProjectRoot = _dir.Path;
        Input.Reset();
        Screen.SetGameView(Vector2.Zero, new(800, 600), new(800, 600));
        TestStrike.Dealt = 0;
        var eyes = _scene.Active<Camera>().Single().Entity!;
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 0, 5), default);
    }

    public void Dispose()
    {
        (DataAssets.ProjectRoot, Input.Settings) = (_before, new InputSettings());
        Input.Reset();
        ScriptTypes.Set([]);
        _dir.Dispose();
    }

    static CardInfo Card(string title, int cost = 1) => new() { Title = title, Cost = cost };

    Entity Put(string name, Component component, Vector3 at = default, bool drawn = true)
    {
        var e = _scene.Create(name);
        e.Transform.Position = at;
        if (drawn) e.Add(new MeshRenderer { Shader = "Card" });
        e.Add(component);
        return e;
    }

    static void Run(GameSession game, float seconds, float step = 1 / 60f) { for (var t = 0f; t < seconds; t += step) game.Tick(step); }

    void Mouse(GameSession game, Vector3 over, bool left = false)
    {
        var at = game.Scene.Active<Camera>().Single().WorldToScreenPoint(over);
        var frame = new InputFrame { MousePosition = new(at.X, at.Y), MouseOverGame = true };
        if (left) frame.Values[InputControls.MouseLeft] = 1;
        Input.Update(frame);
        game.Tick(1 / 60f);
    }

    static void Press(GameSession game, params string[] keys)
    {
        var frame = new InputFrame();
        foreach (var key in keys) frame.Values[key] = 1;
        Input.Update(frame);
        game.Tick(1 / 60f);
        Input.Update(new InputFrame());
        game.Tick(1 / 60f);
    }

    (GameSession Game, CardPlayer Player) Table(int cards, Action<CardHand>? set = null, CardInfo? kind = null)
    {
        var draw = Put("Draw", new CardPile { StartsWith = [new() { Card = kind ?? Card("A"), Count = cards }] }, new(-3, 0, 0));
        var discard = Put("Discard", new CardPile { FaceUp = true }, new(3, 0, 0));
        var fan = new CardHand();
        set?.Invoke(fan);
        var hand = Put("Hand", fan, new(0, -1.2f, 0), drawn: false);
        var player = Put("Player", new CardPlayer { DrawPile = draw, DiscardPile = discard, Hand = hand, DealGap = 0 }, default, drawn: false);
        return (new GameSession(_scene), player.Get<CardPlayer>()!);
    }

    // ---------------------------------------------------------------- the card

    [Theory]
    [InlineData(CardFlipStyle.Turn)]
    [InlineData(CardFlipStyle.Tumble)]
    [InlineData(CardFlipStyle.Twirl)]
    [InlineData(CardFlipStyle.Toss)]
    public void ACard_TurnsOver_WithoutMovingItsObject_OrGoingThroughTheTable(CardFlipStyle style)
    {
        var card = (PlayingCard)Put("Card", new PlayingCard { Info = Card("A"), FlipStyle = style, FlipSeconds = .5f }).Get<PlayingCard>()!;
        using var game = new GameSession(_scene);
        Run(game, .1f);
        Assert.Null(card.Pose);
        var told = 0;
        card.Flipped = _ => told++;
        card.Flip();
        for (var t = 0f; t < .7f; t += 1 / 60f)
        {
            game.Tick(1 / 60f);
            if (card.Pose is not { } pose || !card.IsFlipping) continue;
            foreach (var x in (float[])[-1, 1]) foreach (var y in (float[])[-1, 1])
                Assert.True(Vector3.Transform(new(x * card.Size.X / 2, y * card.Size.Y / 2, 0), pose).Z > -.045f, $"a corner is {Vector3.Transform(new(x * card.Size.X / 2, y * card.Size.Y / 2, 0), pose).Z} under the table");
        }
        Assert.Equal(1, told);
        Assert.False(card.IsFlipping);
        Assert.True(Vector3.TransformNormal(Vector3.UnitZ, card.Pose!.Value).Z < -.999f);
        Assert.Equal(Vector3.Zero, card.Entity!.Transform.Position);
        card.FaceUp = true;
        Run(game, .7f);
        Assert.Null(card.Pose);
    }

    [Fact]
    public void ACardFaceDown_ShowsItsBackInTheEditor_AndChangeToComesBackAsAnother()
    {
        var card = Put("Card", new PlayingCard { Info = Card("A"), FaceUp = false }).Get<PlayingCard>()!;
        Assert.True(Vector3.TransformNormal(Vector3.UnitZ, card.Pose!.Value).Z < -.999f);
        card.FaceUp = true;
        using var game = new GameSession(_scene);
        Run(game, .1f);
        card.ChangeTo(Card("B"));
        Run(game, .1f);
        Assert.Equal("A", card.Info!.Title);
        Run(game, 1);
        Assert.Equal("B", card.Info!.Title);
        Assert.True(card.FaceUp);
        Assert.Null(card.Pose);
    }

    [Fact]
    public void TheMesh_HasAFrontABackAndAnEdge_WithTheBackTheRightWayRound()
    {
        var mesh = CardMeshes.Get(new CardDesign { Width = 2, Height = 3, Corner = .2f, Thickness = .1f }, 1, 0);
        Assert.Equal(new Vector3(2, 3, .1f), mesh.Bounds.Size);
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var (p, n, uv) = (mesh.Positions[i], mesh.Normals[i], mesh.UVs![i]);
            if (n.Z > .5f) { Assert.Equal(p.X / 2 + .5f, uv.X, 4); Assert.Equal(.5f - p.Y / 3, uv.Y, 4); }
            else if (n.Z < -.5f) Assert.Equal(2.5f - p.X / 2, uv.X, 4);     // from behind, left and right change places
            else Assert.Equal(4.5f, uv.X);
        }
        for (var i = 0; i < mesh.Indices.Count; i += 3)       // every triangle faces the way its normal says
        {
            Vector3 a = mesh.Positions[(int)mesh.Indices[i]], b = mesh.Positions[(int)mesh.Indices[i + 1]], c = mesh.Positions[(int)mesh.Indices[i + 2]];
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), mesh.Normals[(int)mesh.Indices[i]]) > 0);
        }
    }

    [Fact]
    public void TheText_FillsInValues_AndTheFaceIsPaintedOnce_AndNotSaved()
    {
        var strike = new TestStrike { Title = "Strike", Text = "Deal {Damage}, not {Nothing}." };
        Assert.Equal("Deal 6, not {Nothing}.", CardFaces.Fill(strike));
        var copy = new CardCopy(strike) { CostChange = -5 };
        copy.Values["damage"] = "9";
        Assert.Equal(("Deal 9, not {Nothing}.", 0), (copy.Text, copy.Cost));

        var card = Put("Card", new PlayingCard { Info = strike }).Get<PlayingCard>()!;
        _ = card.Mesh;
        var looks = card.Entity!.Get<MeshRenderer>()!;
        var front = looks.Textures["Front"];
        var image = Textures.Load(front)!;
        Assert.Equal(716, image.Height);
        Assert.True(image.Pixels[(image.Width / 2 + image.Width * (image.Height / 3)) * 4 + 3] == 0, "the picture's window is clear");
        Assert.NotEqual(front, looks.Textures["Back"]);
        _ = card.Mesh;
        Assert.Same(image, Textures.Load(looks.Textures["Front"]));
        looks.Textures["Mine"] = "Assets/Mine.png";
        var text = SceneFile.Serialize(_scene);
        Assert.DoesNotContain("card:", text);
        Assert.Contains("Assets/Mine.png", text);
    }

    [Fact]
    public void Burning_RemovesTheCard()
    {
        var card = Put("Card", new PlayingCard { Info = Card("A") }).Get<PlayingCard>()!;
        using var game = new GameSession(_scene);
        card.Burn(.3f);
        Run(game, .5f);
        Assert.DoesNotContain(game.Scene.All(), e => e.Name == "Card");
    }

    [Theory]
    [InlineData(20)]
    [InlineData(240)]
    public void Moving_GetsThere_InAboutTheTimeAsked_AtAnyFrameRate(int rate)
    {
        var card = Put("Card", new PlayingCard { Info = Card("A") }).Get<PlayingCard>()!;
        using var game = new GameSession(_scene);
        var there = false;
        card.GoTo(new(2, 1, 0), Quaternions.Euler(0, 0, 90), Vector3.One * 2, .2f, then: () => there = true);
        Run(game, .2f, 1f / rate);
        Assert.InRange(card.Entity!.Transform.Position.X, 1.6f, 2);
        Run(game, .8f, 1f / rate);
        Assert.True(there);
        Assert.Equal(new Vector3(2, 1, 0), card.Entity.Transform.Position);
        Assert.Equal(90, card.Entity.Transform.Rotation.Z, 2);
    }

    [Fact]
    public void AFlipAction_TurnsAllCardsUnderIt_OneAfterAnother_AndBack()
    {
        var row = _scene.Create("Row");
        row.Add(new CardFlip { When = CardFlipWhen.GameStarts, Stagger = .2f, BackAfter = 1 });
        var cards = Enumerable.Range(0, 3).Select(i =>
        {
            var e = _scene.Create($"{i}", row);
            return (PlayingCard)e.Add(new PlayingCard { Info = Card("A"), FaceUp = false, FlipSeconds = .1f });
        }).ToList();
        using var game = new GameSession(_scene);
        game.Tick(1 / 60f);
        Run(game, .12f);
        Assert.Equal((true, false), (cards[0].IsFlipping || cards[0].Pose is null, cards[2].IsFlipping));
        Run(game, .7f);
        Assert.All(cards, c => Assert.Null(c.Pose));
        Run(game, 1.6f);
        Assert.All(cards, c => Assert.False(c.FaceUp));
    }

    [Fact]
    public void AFlipAction_AnswersToItsKey_AndCanBeOnce()
    {
        var card = Put("A", new PlayingCard { Info = Card("A"), FlipSeconds = .05f });
        card.Add(new CardFlip { When = CardFlipWhen.KeyPressed, Button = "F", OnlyOnce = true });
        using var game = new GameSession(_scene);
        Run(game, .1f);
        Press(game, "F");
        Assert.False(card.Get<PlayingCard>()!.FaceUp);
        Run(game, .2f);
        Press(game, "F");
        Assert.False(card.Get<PlayingCard>()!.FaceUp);
    }

    [Fact]
    public void AFlipAction_TurnsOnlyTheCardThatIsClicked()
    {
        var a = Put("A", new PlayingCard { Info = Card("A") }, new(-1, 0, 0));
        var b = Put("B", new PlayingCard { Info = Card("B") }, new(1, 0, 0));
        foreach (var e in new[] { a, b }) e.Add(new CardFlip());
        using var game = new GameSession(_scene);
        Mouse(game, new(-1, 0, 0));
        Mouse(game, new(-1, 0, 0), left: true);
        Assert.Equal((false, true), (a.Get<PlayingCard>()!.FaceUp, b.Get<PlayingCard>()!.FaceUp));
    }

    // ---------------------------------------------------------------- piles and decks

    [Fact]
    public void APile_ShufflesTheSameWayForASeed_AndKeepsEveryCard()
    {
        List<CardCount> some = [.. "ABCDEFGH".Select(c => new CardCount { Card = Card(c.ToString()), Count = 3 })];
        string Order(int seed) => string.Concat(new CardPile { StartsWith = some, Seed = seed }.Cards.Select(c => c.Info.Title));
        Assert.Equal(Order(5), Order(5));
        Assert.NotEqual(Order(5), Order(6));
        Assert.Equal(24, Order(5).Length);
        Assert.All("ABCDEFGH", c => Assert.Equal(3, Order(9).Count(o => o == c)));
        Assert.Equal("ABCDEFGH", string.Concat(new CardPile { StartsWith = some, Shuffled = false }.Cards.Select(c => c.Info.Title).Distinct().Reverse()));
    }

    [Fact]
    public void ADeck_KeepsToItsRules()
    {
        var (a, b) = (Card("A"), Card("B"));
        var deck = new CardDeck { Fewest = 3, Most = 4, MostOfEach = 2 };
        Assert.True(deck.Add(a) && deck.Add(a));
        Assert.False(deck.Add(a));
        Assert.Contains("at least 3", Assert.Single(deck.Problems()));
        Assert.True(deck.Add(b));
        Assert.Empty(deck.Problems());
        Assert.True(deck.Remove(a) && deck.Remove(a));
        Assert.False(deck.Remove(a));
        Assert.Equal(1, deck.Count);
        Assert.Equal(2, CardLibrary.Offer(5, [a, b, a]).Distinct().Count());
    }

    [Fact]
    public void ACardGained_StaysInAKeptDeck_InTheNextScene()
    {
        foreach (var title in new[] { "A", "B" }) Assert.True(DataAssets.Save(Card(title), $"Assets/{title}.asset", out _));
        var pile = Put("Draw", new CardPile { KeptAs = "Mine", StartsWith = [new() { Card = CardLibrary.Find("A"), Count = 2 }] }).Get<CardPile>()!;
        using var game = new GameSession(_scene);
        game.Tick(1 / 60f);
        pile.Gain(CardLibrary.Find("B")!);
        Assert.Equal(2, pile.Count);                    // it's in the deck, not in this fight's pile
        Assert.True(pile.Lose(CardLibrary.Find("A")!));
        var next = new CardPile { KeptAs = "Mine", StartsWith = [new() { Card = CardLibrary.Find("A"), Count = 9 }] };
        Assert.Equal("AB", string.Concat(next.Cards.Select(c => c.Info.Title).Order()));
    }

    [Fact]
    public void APile_IsAsThickAsItIsFull_AndTakesACardThatFliesToIt()
    {
        var pile = Put("Pile", new CardPile { StartsWith = [new() { Card = Card("A"), Count = 10 }] }).Get<CardPile>()!;
        var thick = CardDesign.Standard.Thickness;
        Assert.Equal(10 * thick, pile.Entity!.Get<MeshRenderer>()!.Mesh().Bounds.Size.Z, 4);
        using var game = new GameSession(_scene);
        game.Tick(1 / 60f);
        var card = pile.Draw()!;
        Assert.False(card.FaceUp);
        Assert.Equal((9, 9 * thick), (pile.Count, pile.Mesh.Bounds.Size.Z), new Close());
        card.Entity!.Transform.Position = new(4, 0, 0);
        Assert.True(pile.Put(card));
        Assert.Equal(10, pile.Count);
        Assert.Equal(9 * thick, pile.Mesh.Bounds.Size.Z, 4);
        Run(game, 1.5f);
        Assert.Equal(10 * thick, pile.Mesh.Bounds.Size.Z, 4);
        Assert.Null(card.Entity?.Scene);
        pile.TakeAll();
        Assert.Equal(0, pile.Mesh.Bounds.Size.X);
    }

    sealed class Close : IEqualityComparer<(int, float)>
    {
        public bool Equals((int, float) a, (int, float) b) => a.Item1 == b.Item1 && MathF.Abs(a.Item2 - b.Item2) < 1e-4f;
        public int GetHashCode((int, float) x) => x.Item1;
    }

    // ---------------------------------------------------------------- the hand

    [Fact]
    public void TheFan_IsEven_StaysInItsWidth_AndCurvesAsAsked()
    {
        var hand = new CardHand { Fan = 40, MostWidth = 3, Spacing = .5f };
        foreach (var count in new[] { 1, 2, 5, 9, 30 })
        {
            var places = Enumerable.Range(0, count).Select(i => hand.PlaceOf(i, count)).ToList();
            Assert.InRange(places[^1].Place.X - places[0].Place.X, 0, 3.001f);
            for (var i = 0; i < count; i++)
            {
                Assert.Equal(-places[i].Place.X, places[count - 1 - i].Place.X, 4);
                Assert.Equal(places[i].Place.Y, places[count - 1 - i].Place.Y, 4);
                if (i > 0) Assert.True(places[i].Place.Z > places[i - 1].Place.Z && places[i].Place.X > places[i - 1].Place.X);
            }
        }
        var full = Enumerable.Range(0, 30).Select(i => hand.PlaceOf(i, 30)).ToList();
        Assert.Equal(40, Quaternions.Angle(full[0].Turn, full[^1].Turn), 1);
        Assert.True(Transform.ToEulerDegrees(full[0].Turn).Z > 0, "the left card leans left");
        Assert.True(full[0].Place.Y < -.1f);
        hand.Fan = 0;
        Assert.All(Enumerable.Range(0, 7), i => Assert.Equal((0, Quaternion.Identity), (hand.PlaceOf(i, 7).Place.Y, hand.PlaceOf(i, 7).Turn)));
        hand.Fan = -40;
        Assert.True(hand.PlaceOf(0, 30).Place.Y > .1f);
        (hand.Fan, hand.Align) = (0, CardAlign.Left);
        Assert.Equal(-1.5f, hand.PlaceOf(0, 3).Place.X, 4);
    }

    [Fact]
    public void ATurn_DealsAHand_SpendsEnergy_AndReshuffles()
    {
        var (game, player) = Table(8);
        using var _ = game;
        Run(game, 2);
        Assert.Equal((5, 3, 3), (player.Cards!.Count, player.Draws!.Count, player.Energy));
        for (var i = 0; i < 3; i++) Assert.True(player.Play(player.Cards.Cards[0]));
        Assert.False(player.Play(player.Cards.Cards[0]));       // no energy left
        Assert.Equal((2, 0), (player.Cards.Count, player.Energy));
        Run(game, 1);
        player.EndTurn();
        Assert.False(player.CanPlay(new PlayingCard { Info = Card("A", 0) }));
        Run(game, 1.5f);
        Assert.Equal((0, 5), (player.Cards.Count, player.Discards!.Count));
        player.StartTurn();
        Run(game, 1.5f);
        Assert.Equal((5, 3, 0), (player.Cards.Count, player.Draws.Count, player.Discards.Count));
        Assert.Equal(5, game.Scene.Active<PlayingCard>().Count());      // the rest are only in piles
    }

    [Fact]
    public void AFullHand_SendsMoreToTheDiscardPile()
    {
        var (game, player) = Table(20, h => h.MostCards = 6);
        using var _ = game;
        Run(game, 1);
        player.Draw(4);
        Run(game, 1);
        Assert.Equal((6, 3, 11), (player.Cards!.Count, player.Discards!.Count, player.Draws!.Count));
    }

    [Fact]
    public void PointingAlongTheFan_NeverFlickers_AndTheCardRises()
    {
        var (game, player) = Table(8);
        using var _ = game;
        Run(game, 2);
        var hand = player.Cards!;
        var last = -1;
        for (var x = -1f; x <= 1; x += .02f)
        {
            Mouse(game, new(x, -1.35f, 0));
            var first = hand.Hovered;
            if (first is null) continue;
            for (var i = 0; i < 12; i++) { Mouse(game, new(x, -1.35f, 0)); Assert.Same(first, hand.Hovered); }     // as everything moves, the pointer still
            var at = hand.Cards.ToList().IndexOf(first);
            Assert.InRange(at, Math.Max(last, 0), last + 1);
            last = at;
        }
        Assert.Equal(4, last);
        for (var i = 0; i < 60; i++) Mouse(game, new(.05f, -1.35f, 0));
        Assert.True(hand.Hovered!.Entity!.Transform.Position.Y > .25f);
        Assert.True(hand.Hovered.Entity.Transform.Scale.X > 1.2f);
    }

    [Fact]
    public void DraggingOut_PlaysACard_AndDraggingAlong_PutsTheHandInOrder()
    {
        var (game, player) = Table(8, kind: new TestStrike { Title = "Strike" });
        using var _ = game;
        Run(game, 2);
        var hand = player.Cards!;
        var first = hand.Cards[0];
        var from = first.Entity!.Transform.WorldPosition();
        Mouse(game, from);
        Mouse(game, from, true);
        for (var i = 1; i <= 10; i++) Mouse(game, from + new Vector3(.2f * i, 0, 0), true);
        Assert.Same(first, hand.Held);
        Assert.Equal(4, hand.Cards.ToList().IndexOf(first));
        Mouse(game, from + new Vector3(2, 0, 0));
        Assert.Equal((5, 0), (hand.Count, TestStrike.Dealt));

        Run(game, 1);
        from = first.Entity.Transform.WorldPosition();
        Mouse(game, from);
        Mouse(game, from, true);
        for (var i = 1; i <= 10; i++) Mouse(game, from + new Vector3(0, .2f * i, 0), true);
        Mouse(game, from + new Vector3(0, 2, 0));
        Assert.Equal((4, 6, 2), (hand.Count, TestStrike.Dealt, player.Energy));
        Run(game, 2);
        Assert.Equal(1, player.Discards!.Count);
    }

    [Fact]
    public void ACardThatNeedsATarget_IsPlayedOnlyOnOneThatTakesIt()
    {
        var (game, player) = Table(8, kind: new TestStrike { Title = "Strike", Kind = "Attack", NeedsTarget = true });
        using var _ = game;
        var wrong = game.Scene.Create("Wrong"); wrong.Transform.Position = new(-1.5f, 1, 0); wrong.Add(new CardTarget { Only = "Skill" });
        var foe = game.Scene.Create("Foe"); foe.Transform.Position = new(1.5f, 1, 0); foe.Add(new CardTarget { Only = "attack, spell" });
        Run(game, 2);
        var hand = player.Cards!;
        void Drag(Vector3 to)
        {
            var from = hand.Cards[2].Entity!.Transform.WorldPosition();
            Mouse(game, from);
            Mouse(game, from, true);
            for (var i = 1; i <= 10; i++) Mouse(game, Vector3.Lerp(from, to, i / 10f), true);
            Mouse(game, to);
            Run(game, .5f);
        }
        Drag(new(0, 2, 0));
        Drag(wrong.Transform.Position);
        Assert.Equal((5, 0), (hand.Count, TestStrike.Dealt));
        Drag(foe.Transform.Position);
        Assert.Equal((4, 6), (hand.Count, TestStrike.Dealt));
        Assert.Null(foe.Get<CardTarget>()!.AimedBy);
        Assert.False(player.Play(hand.Cards[0]));
    }

    [Fact]
    public void KeysAndAGamepad_ChooseAndPlay_AndEscapeLetsGo()
    {
        var (game, player) = Table(8, kind: new TestStrike { Title = "Strike", NeedsTarget = true });
        using var _ = game;
        foreach (var x in new[] { -1.5f, 1.5f }) { var foe = game.Scene.Create($"Foe {x}"); foe.Transform.Position = new(x, 1, 0); foe.Add(new CardTarget()); }
        Input.Update(new InputFrame());
        Run(game, 2);
        var hand = player.Cards!;
        Press(game, "Right");
        Press(game, "Right");
        Assert.Same(hand.Cards[1], hand.Hovered);
        Press(game, "Number4");
        Assert.Same(hand.Cards[3], hand.Hovered);
        Press(game, "Enter");
        Assert.Same(hand.Cards[3], hand.Held);
        Assert.Equal("Foe -1.5", hand.Aimed!.Entity!.Name);
        Press(game, "Escape");
        Assert.Null(hand.Held);
        Press(game, "Gamepad A");
        Press(game, "Gamepad DPad Right");
        Assert.Equal("Foe 1.5", hand.Aimed!.Entity!.Name);
        Press(game, "Gamepad A");
        Assert.Equal((4, 6), (hand.Count, TestStrike.Dealt));
    }

    [Fact]
    public void ATargetWhereCardsStay_PutsThemInItsRow()
    {
        var (game, player) = Table(8);
        using var _ = game;
        var field = game.Scene.Create("Field");
        field.Transform.Position = new(0, 1, 0);
        field.Add(new CardHand { Fan = 0, ForPlayer = false });
        field.Add(new CardTarget { CardGoes = CardGoes.StaysHere, Most = 1 });
        Run(game, 2);
        Assert.True(player.Play(player.Cards!.Cards[0], field.Get<CardTarget>()));
        Run(game, 2);
        Assert.Equal((1, 0), (field.Get<CardHand>()!.Count, player.Discards!.Count));
        Assert.False(player.Play(player.Cards.Cards[0], field.Get<CardTarget>()));      // it's full
    }

    [Fact]
    public void ExhaustRetainAndInnate_DoWhatTheySay()
    {
        var draw = Put("Draw", new CardPile { StartsWith = [new() { Card = Card("A"), Count = 20 }, new() { Card = new() { Title = "First", Cost = 0, Innate = true, Exhausts = true } }, new() { Card = new() { Title = "Kept", Innate = true, Retained = true } }] });
        var discard = Put("Discard", new CardPile());
        var hand = Put("Hand", new CardHand(), default, drawn: false);
        var player = (CardPlayer)Put("Player", new CardPlayer { DrawPile = draw, DiscardPile = discard, Hand = hand, DealGap = .02f }, default, drawn: false).Get<CardPlayer>()!;
        using var game = new GameSession(_scene);
        Run(game, 1);
        var first = player.Cards!.Cards.Single(c => c.Info!.Title == "First");
        Assert.True(player.Play(first));
        Run(game, 2);
        Assert.Equal(0, player.Discards!.Count);
        player.EndTurn();
        Run(game, 1);
        Assert.Equal("Kept", Assert.Single(player.Cards.Cards).Info!.Title);
    }

    // ---------------------------------------------------------------- saving, the editor

    [Fact]
    public void ASceneSavedAndOpened_KeepsCardsPilesAndWhoHoldsWhat()
    {
        Assert.True(DataAssets.Save(Card("A"), "Assets/A.asset", out _));
        var a = CardLibrary.Find("A")!;
        var pile = Put("Pile", new CardPile { StartsWith = [new() { Card = a, Count = 4 }], Mess = 3 });
        var hand = Put("Hand", new CardHand { Fan = 55 }, default, drawn: false);
        Put("Player", new CardPlayer { DrawPile = pile, Hand = hand });
        Put("Card", new PlayingCard { Info = a, FaceUp = false, FlipStyle = CardFlipStyle.Toss });
        var again = SceneFile.Copy(_scene);
        Assert.Equal(4, again.Active<CardPlayer>().Single().Draws!.List.Single().Count);
        Assert.Equal(55, again.Active<CardPlayer>().Single().Cards!.Fan);
        var card = again.Active<PlayingCard>().Single();
        Assert.Equal((a, false, CardFlipStyle.Toss), (card.Info, card.FaceUp, card.FlipStyle));
    }

    [Fact]
    public void CardsOfAProjectsOwnClass_AreNotLost_WhenTheSceneOpensBeforeScriptsAreCompiled()
    {
        ScriptTypes.Set([typeof(TestStrike)]);
        Assert.True(DataAssets.Save(new TestStrike { Title = "Strike", Damage = 8 }, "Assets/Strike.asset", out _));
        var strike = CardLibrary.Find("Strike")!;
        Assert.True(DataAssets.Save(new CardDeck { Cards = [new() { Card = strike, Count = 2 }] }, "Assets/Deck.asset", out _));
        Put("Card", new PlayingCard { Info = strike });
        Put("Pile", new CardPile { Deck = DataAssets.Load<CardDeck>("Assets/Deck.asset"), StartsWith = [new() { Card = strike, Count = 3 }] });
        var text = SceneFile.Serialize(_scene);

        ScriptTypes.Set([]);
        var early = SceneFile.Deserialize(text);
        Assert.Equal(text, SceneFile.Serialize(early));         // saving now loses nothing
        ScriptTypes.Set([typeof(TestStrike)]);
        SceneFile.RebindScripts(early);
        Assert.Equal(8, Assert.IsType<TestStrike>(early.Active<PlayingCard>().Single().Info).Damage);
        var list = early.Active<CardPile>().Single().List;
        Assert.Equal([2, 3], list.Select(c => c.Count));
        Assert.All(list, c => Assert.IsType<TestStrike>(c.Card));
    }

    [Fact]
    public void TheCreateMenu_MakesATableThatDeals()
    {
        foreach (var title in new[] { "A", "B", "C" }) Assert.True(DataAssets.Save(Card(title), $"Assets/{title}.asset", out _));
        var editor = new EditorContext();
        CardInspectors.CreateCard(editor);
        CardInspectors.CreateTable(editor);
        var preview = CardInspectors.CreateHand(editor);
        Assert.True(preview.Children[0].Transform.Rotation.Z > 0 && preview.Children[4].Transform.Rotation.Z < 0);
        using var game = new GameSession(SceneFile.Copy(editor.Scenes.Active));
        Run(game, 2);
        Assert.Equal(5, game.Scene.Active<CardPlayer>().Single().Cards!.Count);
    }
}
