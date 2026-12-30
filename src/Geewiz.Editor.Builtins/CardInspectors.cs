using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of cards, piles, hands and card players, and the menu items that make them.</summary>
public static class CardInspectors
{
    static void Members<T>(Gui gui, IEditorContext editor, T component, MemberEditor members) where T : Component
    {
        foreach (var member in ReflectionInspector.Members(typeof(T))) if (member.Name is not (nameof(Component.Entity) or nameof(Component.Enabled))) members.Draw(gui, editor, component, member);
    }

    /// <summary>Cards are drawn by a Mesh Renderer with the Card shader: says what's missing, with a button that puts it right.</summary>
    static void Drawn(Gui gui, IEditorContext editor, Entity entity)
    {
        var renderer = entity.Get<MeshRenderer>();
        if (renderer is null)
        {
            gui.Callout("Nothing draws it: it needs a Mesh Renderer beside it with the Card shader.", TextTone.Warning);
            if (gui.Button("Add Mesh Renderer##cards")) editor.Scenes.AddComponent(entity, new MeshRenderer { Shader = "Card" });
        }
        else if (renderer.Shader != "Card")
            gui.Callout($"The Mesh Renderer uses the {renderer.Shader} shader. Choose Card there to see the card's two sides.", TextTone.Warning);
    }

    [ComponentInspector(typeof(PlayingCard))]
    public static void Draw(Gui gui, IEditorContext editor, PlayingCard card, MemberEditor members)
    {
        Drawn(gui, editor, card.Entity!);
        if (card.Info is null) gui.Callout(CardLibrary.All.Count == 0 ? "The project has no cards yet: Project panel > New Data Asset > Card Info." : "Choose what is written on it in Info.", TextTone.Muted);
        if (editor.PlayMode.State != PlayState.Editing)
        {
            if (gui.Button("Flip##card")) card.Flip();
            gui.SameLine();
            if (gui.Button("Burn##card")) card.Burn();
        }
        Members(gui, editor, card, members);
        gui.Paragraph("From a script: Flip(), Show(faceUp), ChangeTo(info), GoTo(place, turn), Burn(). Scripts on it hear OnFlipped().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardPile))]
    public static void Draw(Gui gui, IEditorContext editor, CardPile pile, MemberEditor members)
    {
        Drawn(gui, editor, pile.Entity!);
        if (editor.PlayMode.State != PlayState.Editing) gui.Text($"{pile.Count} cards · top: {pile.Top?.Info.Title ?? "none"}", TextTone.Muted);
        else gui.Text($"Starts with {pile.List.Sum(c => c.Count)} cards", TextTone.Muted);
        foreach (var problem in pile.Deck?.Problems() ?? []) gui.Callout(problem, TextTone.Warning);
        Members(gui, editor, pile, members);
        gui.Paragraph("From a script: Draw(), Put(card), Shuffle(), Peek(3), Gain(info), Lose(info). Scripts on it hear OnPileChanged().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardHand))]
    public static void Draw(Gui gui, IEditorContext editor, CardHand hand, MemberEditor members)
    {
        var playing = editor.PlayMode.State != PlayState.Editing;
        if (playing) gui.Text($"{hand.Count} cards{(hand.Hovered?.Info is { } over ? $" · pointing at {over.Title}" : "")}", TextTone.Muted);
        else gui.Text("Cards put under this object show the fan as you change it.", TextTone.Muted);
        Members(gui, editor, hand, members);
        if (!playing) hand.ArrangeNow();
        gui.Paragraph("From a script: Take(card), Release(card), Sort(…). Scripts on it hear OnCardPlayed(CardPlay), OnCardHovered(PlayingCard) and OnHandChanged().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardPlayer))]
    public static void Draw(Gui gui, IEditorContext editor, CardPlayer player, MemberEditor members)
    {
        if (player.Hand is null) gui.Callout("Choose the Hand its cards go in.", TextTone.Warning);
        if (player.DrawPile is null) gui.Callout("Choose the Draw Pile its cards come from.", TextTone.Warning);
        if (editor.PlayMode.State != PlayState.Editing)
        {
            gui.Text($"Turn {player.Turn} · {player.Energy} energy · {(player.IsTurn ? "playing" : "waiting")}", TextTone.Muted);
            if (gui.Button("Start Turn##cards")) player.StartTurn();
            gui.SameLine();
            if (gui.Button("End Turn##cards")) player.EndTurn();
            gui.SameLine();
            if (gui.Button("Draw##cards")) player.Draw();
        }
        Members(gui, editor, player, members);
        gui.Paragraph("What a card does goes in a class of its own: public class Attack : CardInfo { public int Damage = 6; public override void Played(CardPlay play) { … } }", TextTone.Muted);
    }

    [ComponentInspector(typeof(Fighter))]
    public static void Draw(Gui gui, IEditorContext editor, Fighter fighter, MemberEditor members)
    {
        if (fighter.Entity!.Get<Health>() is null)
        {
            gui.Callout("It needs Health beside it: what it has to lose.", TextTone.Warning);
            if (gui.Button("Add Health##fighter")) editor.Scenes.AddComponent(fighter.Entity, new Health { Most = 40, Current = 40, WhenGone = fighter.Side == FighterSide.Foe ? WhenGone.TurnOff : WhenGone.TellScripts, GoneDelay = .4f });
        }
        if (editor.PlayMode.State != PlayState.Editing)
        {
            gui.Text($"{fighter.Guard} guard · {(fighter.Statuses.Count == 0 ? "no statuses" : string.Join(", ", fighter.Statuses.Select(s => $"{s.Status!.Title} {s.Count}")))}", TextTone.Muted);
            if (fighter.Next is { } next) gui.Text($"Next: {next.Title}", TextTone.Muted);
        }
        Members(gui, editor, fighter, members);
        gui.Paragraph("From a script: Hurt(amount, by), DamageTo(foe, amount), AddGuard(5), Give(status, 2), Has(\"Poison\"). Scripts on it hear OnFighterTurn(), OnMove(CardMove), OnGuarded() and OnStatusChanged(CardStatus).", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardBattle))]
    public static void Draw(Gui gui, IEditorContext editor, CardBattle battle, MemberEditor members)
    {
        if (battle.Cards is null) gui.Callout("There is no Card Player in the scene to battle with.", TextTone.Warning);
        if (editor.PlayMode.State != PlayState.Editing) gui.Text($"{battle.State} · {battle.Foes.Count} foes left", TextTone.Muted);
        else if (battle.Foes.Count == 0) gui.Callout("There are no foes: objects with a Fighter whose Side is Foe.", TextTone.Warning);
        Members(gui, editor, battle, members);
        gui.Paragraph("Scripts on it hear OnFoesTurn(), OnBattleWon() and OnBattleLost().", TextTone.Muted);
    }

    // ---------------------------------------------------------------- their files

    /// <summary>Under a card's fields when its file is selected: how it looks, beside what it becomes, with a button that makes that.</summary>
    public static void DrawInfo(Gui gui, IEditorContext editor, CardInfo card, string path)
    {
        gui.Space();
        var design = DataAssets.All<CardDesign>().FirstOrDefault() ?? new CardDesign();
        var both = card.Upgraded is { } u && u != card;
        var size = gui.Canvas("card preview", 300);
        var wide = MathF.Min(size.Y * design.Width / design.Height, both ? size.X / 2 - 12 : size.X);
        var tall = wide * design.Height / design.Width;
        Show(card, both ? size.X / 2 - wide - 8 : (size.X - wide) / 2);
        if (both) Show(card.Upgraded!, size.X / 2 + 8);
        if (card.Upgraded == card) gui.Callout("It is its own better version. Choose another card in Upgraded.", TextTone.Warning);
        if (card.Upgraded is null)
        {
            if (gui.Button("Make Its Better Version##card")) Better(card, path);
            gui.Tooltip("Copies it to a file of its own with a + after its name and better numbers to start from, and chooses that in Upgraded");
        }

        void Show(CardInfo what, float x)
        {
            var at = new Vector2(x, (size.Y - tall) / 2);
            var window = CardFaces.Window(design);
            var from = at + new Vector2(window.X * wide, window.Y * tall);
            if (Textures.Load(CardFaces.Picture(what)) is { } picture) gui.OverlayTexture(picture, from, from + new Vector2(window.Z * wide, window.W * tall));
            if (Textures.Load(CardFaces.Front(what, design, what.Cost, CardFaces.Fill(what))) is { } front) gui.OverlayTexture(front, at, at + new Vector2(wide, tall));
        }
    }

    /// <summary>A better version of a card in a file beside it: its numbers up by a third, chosen as what it becomes.</summary>
    public static CardInfo? Better(CardInfo card, string path)
    {
        if (DataAssets.ProjectRoot is not { } root) return null;
        var start = path[..^Path.GetExtension(path).Length] + "+";
        var to = start + Path.GetExtension(path);
        for (var n = 2; File.Exists(Path.Combine(root, to)); n++) to = $"{start} {n}{Path.GetExtension(path)}";
        // The same class, with everything it says: read back from its own text.
        File.WriteAllText(Path.Combine(root, to), DataAssets.Serialize(card));
        DataAssets.Refresh(to);
        if (DataAssets.Load(to) is not CardInfo better) return null;
        better.Title = card.Title + "+";
        better.Upgraded = null;
        foreach (var effect in better.Effects)
            if (effect is not null && effect.Does is not (EffectDoes.Energy or EffectDoes.UpgradeHand or EffectDoes.AddCard) && effect.Amount > 0) effect.Amount += Math.Max(1, (int)MathF.Round(effect.Amount / 3f));
        if (!DataAssets.Save(better, to, out var error)) { Geewiz.Core.Log.Error($"Couldn't save {to}: {error}"); return null; }
        card.Upgraded = better;
        return better;
    }

    public static void DrawDeck(Gui gui, CardDeck deck)
    {
        gui.Space();
        gui.Text($"{deck.Count} cards", TextTone.Muted);
        foreach (var problem in deck.Problems()) gui.Callout(problem, TextTone.Warning);
        if (deck.Count == 0) return;
        // How much they cost, as bars.
        var costs = Enumerable.Range(0, 7).Select(c => deck.Cards.Where(k => k?.Card is { } card && (c == 6 ? card.Cost >= 6 : card.Cost == c)).Sum(k => k.Count)).ToArray();
        var size = gui.Canvas("deck costs", 84);
        var step = size.X / 7;
        for (var c = 0; c < 7; c++)
        {
            var high = (size.Y - 22) * costs[c] / Math.Max(1, costs.Max());
            gui.OverlayRect(new(c * step + 4, size.Y - 20 - high), new((c + 1) * step - 4, size.Y - 20), new Vector4(.36f, .6f, .95f, .9f));
            gui.OverlayText(new(c * step + step / 2 - 6, size.Y - 17), c == 6 ? "6+" : c.ToString(System.Globalization.CultureInfo.InvariantCulture), new Vector4(1, 1, 1, .6f));
        }
    }

    public static void DrawStatus(Gui gui, CardStatus status)
    {
        gui.Space();
        gui.Text("With 2 of it, the player reads:", TextTone.Muted);
        var says = status.Say(2);
        gui.Paragraph(says.Length > 0 ? says : "Nothing: give it numbers above, or write About.");
    }

    [ThreadStatic] static int _seed;

    /// <summary>A run's plan drawn out, to see what maps it gives.</summary>
    public static void DrawMap(Gui gui, RunMap map)
    {
        gui.Space();
        if (map.Stops.Count == 0)
        {
            gui.Callout("It has no Stops yet: what there may be on the way.", TextTone.Warning);
            if (gui.Button("Add the Usual Ones##map")) map.Stops.AddRange(UsualStops());
        }
        if (_seed == 0) _seed = map.Seed != 0 ? map.Seed : 1;
        var stops = map.Draw(_seed);
        gui.Text($"{stops.Count} stops: {string.Join(", ", stops.GroupBy(s => s.Kind).Select(g => $"{g.Count()} {g.Key.Title}"))}", TextTone.Muted);
        var floors = stops.Max(s => s.Floor);
        var size = gui.Canvas("run map", Math.Clamp(floors * 26, 120, 420));
        var step = size.Y / floors;
        Vector2 At(RunStop s) => new(12 + UIRunMap.PlaceOf(s).X * (size.X - 24), size.Y - (s.Floor - .5f + UIRunMap.PlaceOf(s).Y) * step);
        foreach (var stop in stops) foreach (var next in stop.Next) gui.OverlayLine(At(stop), At(next), new Vector4(1, 1, 1, .3f), 1.5f);
        foreach (var stop in stops)
        {
            var half = new Vector2(stop.Next.Count == 0 ? 8 : 6);
            gui.OverlayRect(At(stop) - half, At(stop) + half, stop.Kind.Color with { W = 1 });
        }
        if (gui.Button("Another Map##map")) _seed++;
        gui.Tooltip("Each run draws a new one");
    }

    /// <summary>What most such games have on the way.</summary>
    public static List<RunStopKind> UsualStops() =>
    [
        new() { Title = "Fight", About = "Foes in the way. A card for winning.", Icon = BoardIcon.Sword, Color = new(.86f, .45f, .38f, 1), Chance = 5, AlwaysOn = "1" },
        new() { Title = "Hard Fight", About = "Tougher foes, and a better reward.", Icon = BoardIcon.Skull, Color = new(.95f, .62f, .25f, 1), Chance = 1.4f, FromFloor = 5, NotTwiceRunning = true },
        new() { Title = "Chance", About = "Anything might happen.", Icon = BoardIcon.Question, Color = new(.55f, .75f, .55f, 1), Chance = 2.2f, FromFloor = 2 },
        new() { Title = "Shop", About = "Cards to buy, and to be rid of.", Icon = BoardIcon.Coin, Color = new(.95f, .82f, .35f, 1), Chance = .9f, FromFloor = 3, NotTwiceRunning = true },
        new() { Title = "Rest", About = "Heal, or upgrade a card.", Icon = BoardIcon.Flame, Color = new(1, .55f, .3f, 1), Chance = 1, FromFloor = 5, NotTwiceRunning = true },
        new() { Title = "Last Foe", About = "The end of the road.", Icon = BoardIcon.Crown, Color = new(.78f, .45f, .95f, 1), Chance = 0, AlwaysOn = "last" },
    ];

    // ---------------------------------------------------------------- making them

    [MenuItem("GameObject/Cards/Card Battle", Order = 144)] static void BattleItem(IEditorContext editor) => CreateBattle(editor);
    [MenuItem("GameObject/Cards/Foe", Order = 145)] static void FoeItem(IEditorContext editor) => CreateFoe(editor);
    [MenuItem("GameObject/Cards/Deck Builder", Order = 146)] static void BuilderItem(IEditorContext editor) => CreateBuilder(editor);
    [MenuItem("GameObject/Cards/Card Choice", Order = 147)] static void ChoiceItem(IEditorContext editor) => CreateChoice(editor);
    [MenuItem("GameObject/Cards/Run Map", Order = 148)] static void MapItem(IEditorContext editor) => CreateMap(editor);

    /// <summary>A foe with two moves, which cards can be played on.</summary>
    public static Entity CreateFoe(IEditorContext editor) => SceneCommands.Create(editor, "Foe", e =>
    {
        e.Transform.Position = new(0, 1, -2);
        e.Add(new MeshRenderer { Shape = PrimitiveShape.Capsule, Color = new(.55f, .32f, .42f, 1) });
        e.Add(new Health { Most = 30, Current = 30, WhenGone = WhenGone.TurnOff, GoneDelay = .4f });
        e.Add(new Fighter { Moves = [new() { Title = "Strike", Effects = [new() { Does = EffectDoes.Damage, Amount = 6 }], Chance = 2 }, new() { Title = "Brace", Effects = [new() { Does = EffectDoes.Guard, Amount = 6 }] }] });
        e.Add(new CardTarget { Size = new(1.4f, 2.4f, 1.4f) });
    });

    /// <summary>A whole battle: a card table, the player, a foe, and what shows them.</summary>
    public static Entity CreateBattle(IEditorContext editor)
    {
        using var group = editor.Undo.BeginGroup("Create Card Battle");
        var table = editor.Scenes.Active.Active<CardPlayer>().FirstOrDefault()?.Entity ?? CreateTable(editor);
        editor.Scenes.AddComponent(table, new Health { Most = 60, Current = 60 });
        editor.Scenes.AddComponent(table, new Fighter { Side = FighterSide.Player, Title = "You", MovesWhenHit = false });
        CreateFoe(editor);
        editor.Selection.Clear();
        SceneCommands.CreateUI<UIFighters>(editor, "Fighters", new(200, 60));
        editor.Selection.Clear();
        var end = SceneCommands.CreateUI<UIButton>(editor, "End Turn", new(220, 64), b => (b.Text, b.Anchor, b.Offset) = ("End Turn", UIAnchor.BottomRight, new(-40, -160)));
        editor.Scenes.AddComponent(table, new CardBattle { EndTurnButton = end });
        editor.Selection.Select(table);
        return table;
    }

    public static Entity CreateBuilder(IEditorContext editor) => SceneCommands.CreateUI<UIDeckBuilder>(editor, "Deck Builder", new(1500, 860), b => b.Deck = DataAssets.All<CardDeck>().FirstOrDefault());
    public static Entity CreateChoice(IEditorContext editor) => SceneCommands.CreateUI<UICardChoice>(editor, "Card Choice", new(1300, 760), c => c.StartsAs = DataAssets.All<CardDeck>().FirstOrDefault());
    public static Entity CreateMap(IEditorContext editor) => SceneCommands.CreateUI<UIRunMap>(editor, "Run Map", new(900, 900), m => m.Map = DataAssets.All<RunMap>().FirstOrDefault());

    static MeshRenderer Look() => new() { Shader = "Card" };
    static readonly Vector3 Lying = new(-90, 0, 0);

    [MenuItem("GameObject/Cards/Card", Order = 140)] static void CardItem(IEditorContext editor) => CreateCard(editor);
    [MenuItem("GameObject/Cards/Card Pile", Order = 141)] static void PileItem(IEditorContext editor) => CreatePile(editor);
    [MenuItem("GameObject/Cards/Card Hand", Order = 142)] static void HandItem(IEditorContext editor) => CreateHand(editor);
    [MenuItem("GameObject/Cards/Card Table", Order = 143)] static void TableItem(IEditorContext editor) => CreateTable(editor);

    static CardInfo? Some(int i) => CardLibrary.All is { Count: > 0 } all ? all[i % all.Count] : null;

    /// <summary>A card that turns over when it's clicked.</summary>
    public static Entity CreateCard(IEditorContext editor) =>
        SceneCommands.Create(editor, "Card", e => { e.Add(Look()); e.Add(new PlayingCard { Info = Some(0) }); e.Add(new CardFlip()); });

    /// <summary>A pile lying down, with two of every card in the project.</summary>
    public static Entity CreatePile(IEditorContext editor) =>
        SceneCommands.Create(editor, "Card Pile", e => { e.Transform.Rotation = Lying; e.Add(Look()); e.Add(new CardPile { StartsWith = Few() }); });

    static List<CardCount> Few() => [.. CardLibrary.All.Take(20).Select(c => new CardCount { Card = c, Count = 2 })];

    /// <summary>A hand in front of the scene's camera, with five cards in it to show the fan.</summary>
    public static Entity CreateHand(IEditorContext editor, bool cards = true)
    {
        var eyes = Camera.MainIn(editor.Scenes.Active)?.Entity;
        var hand = editor.Scenes.CreateEntity("Card Hand", eyes, e =>
        {
            e.Transform.Position = eyes is null ? new(0, 1, 0) : new(0, -1.25f, -3.2f);
            e.Add(new CardHand());
        });
        for (var i = 0; cards && i < 5; i++)
        {
            var n = i;
            editor.Scenes.CreateEntity($"Card {i + 1}", hand, e => { e.Add(Look()); e.Add(new PlayingCard { Info = Some(n) }); });
        }
        hand.Get<CardHand>()!.ArrangeNow();
        editor.Selection.Select(hand);
        return hand;
    }

    /// <summary>Everything a player needs: a draw pile, a discard pile, a hand, and the Card Player that ties them together.</summary>
    public static Entity CreateTable(IEditorContext editor)
    {
        var hand = CreateHand(editor, cards: false);
        var table = SceneCommands.Create(editor, "Card Table", _ => { });
        Entity Pile(string name, float x, Action<CardPile> set) => editor.Scenes.CreateEntity(name, table, e =>
        {
            (e.Transform.Position, e.Transform.Rotation) = (new(x, 0, 0), Lying);
            e.Add(Look());
            var pile = new CardPile();
            set(pile);
            e.Add(pile);
        });
        var draw = Pile("Draw Pile", -1.8f, p => p.StartsWith = Few());
        var discard = Pile("Discard Pile", 1.8f, p => (p.FaceUp, p.Mess, p.Shuffled) = (true, 5, false));
        editor.Scenes.AddComponent(table, new CardPlayer { DrawPile = draw, DiscardPile = discard, Hand = hand });
        editor.Selection.Select(table);
        return table;
    }
}
