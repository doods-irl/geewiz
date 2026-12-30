using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

static class CardPainting
{
    /// <summary>The front of a card, as the 3D ones show it.</summary>
    public static void Card(this BoardBrush brush, CardInfo card, CardDesign? design, Vector2 a, Vector2 b, float bright = 1, string? text = null)
    {
        design ??= CardDesign.Standard;
        var size = b - a;
        var tint = new Vector4(bright, bright, bright, 1);
        var window = CardFaces.Window(design);
        Vector2 from = a + new Vector2(window.X, window.Y) * size, to = from + new Vector2(window.Z, window.W) * size;
        if (Textures.Load(CardFaces.Picture(card)) is { } picture)
        {
            // Fills the window, cut at the sides or the top and bottom.
            var (have, want) = (picture.Width / (float)picture.Height, (to.X - from.X) / MathF.Max(1, to.Y - from.Y));
            var part = have > want ? new Vector2(want / have, 1) : new Vector2(1, have / want);
            Quad(picture, from, to, (Vector2.One - part) / 2, (Vector2.One + part) / 2);
        }
        if (Textures.Load(CardFaces.Front(card, design, card.Cost, text ?? CardFaces.Fill(card))) is { } front) Quad(front, a, b, Vector2.Zero, Vector2.One);

        void Quad(Texture of, Vector2 min, Vector2 max, Vector2 uvMin, Vector2 uvMax)
        {
            var shape = new UIShape();
            shape.Quad(min, max, uvMin, uvMax, tint);
            var round = design.Corner * size.X;
            if (min == a && round > 1) shape.Cut(Rounded(a, b, round), 1.2f);
            brush.Painter.Shape(new UISource(of, null, null, default), shape.Triangles);
        }
    }

    static Vector2[] Rounded(Vector2 a, Vector2 b, float r)
    {
        var points = new List<Vector2>();
        Vector2[] middles = [new(b.X - r, a.Y + r), new(b.X - r, b.Y - r), new(a.X + r, b.Y - r), new(a.X + r, a.Y + r)];
        for (var c = 0; c < 4; c++) for (var i = 0; i <= 4; i++) { var t = (c - 1 + i / 4f) * MathF.PI / 2; points.Add(middles[c] + r * new Vector2(MathF.Cos(t), MathF.Sin(t))); }
        return [.. points];
    }

    public static float Shape(CardDesign? design) => (design ?? CardDesign.Standard) is var d ? d.Height / MathF.Max(.01f, d.Width) : 1.4f;
}

public enum CardOrder { Cost, Name, Kind, Rarity }

/// <summary>
/// A whole screen to put a deck together in: every card there is on one side, the deck on the other. Clicking a card adds one, clicking it in the deck takes one out. It keeps to the deck's rules
/// (<see cref="CardDeck.Fewest"/>, <see cref="CardDeck.Most"/>, <see cref="CardDeck.MostOfEach"/>) and says what is still wrong. What is made is kept under <see cref="KeptAs"/>, where a Card
/// Pile with the same name plays with it. Scripts on it hear <c>OnDeckChanged()</c> and <c>OnDeckDone()</c>.
/// </summary>
public sealed class UIDeckBuilder : UIBoard
{
    public UIDeckBuilder() => Size = new(1500, 860);

    /// <summary>What the deck starts as, and its rules.</summary>
    public CardDeck? Deck { get; set; }

    /// <summary>The name it is kept by. Give a Card Pile the same one.</summary>
    public string KeptAs { get; set; } = "my deck";

    /// <summary>The cards the player has to choose from, and how many of each. Empty: every card in the project, any number.</summary>
    public CardDeck? Collection { get; set; }

    /// <summary>Only cards of these kinds, with commas between. Empty: all.</summary>
    public string Only { get; set; } = "";
    public CardDesign? Design { get; set; }
    [Range(2, 10)] public int Columns { get; set; } = 5;

    /// <summary>What the button that ends it says. Empty: there is none.</summary>
    public string DoneText { get; set; } = "Done";

    /// <summary>The menu, or the scene, Done goes to. Empty: only the scripts are told.</summary>
    public string DoneGoesTo { get; set; } = "";

    [JsonIgnore, Hide] public CardOrder SortBy { get; set; }

    /// <summary>Only this kind is shown. Empty: all.</summary>
    [JsonIgnore, Hide] public string Showing { get; set; } = "";

    /// <summary>Only cards with these words on them.</summary>
    [JsonIgnore, Hide] public string Search { get; set; } = "";

    /// <summary>What is in it now.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<CardCount> Cards => Now.Cards;

    CardDeck Now => new()
    {
        Title = Deck?.Title ?? "Deck", Fewest = Deck?.Fewest ?? 0, Most = Deck?.Most ?? 0, MostOfEach = Deck?.MostOfEach ?? 0,
        Cards = [.. (KeptDecks.Has(KeptAs) ? KeptDecks.Get(KeptAs) : Deck?.Cards ?? []).Where(c => c?.Card is not null).Select(c => new CardCount { Card = c.Card, Count = c.Count })],
    };

    void Keep(CardDeck deck) { KeptDecks.Set(KeptAs, deck.Cards); Tell("OnDeckChanged"); }

    int Owned(CardInfo card) => Collection is null ? int.MaxValue : Collection.CountOf(card);

    /// <summary>Whether one more may go in.</summary>
    public bool CanAdd(CardInfo card) => Now is var deck && deck.HasRoomFor(card) && deck.CountOf(card) < Owned(card);
    public bool Add(CardInfo card)
    {
        var deck = Now;
        if (deck.CountOf(card) >= Owned(card) || !deck.Add(card)) return false;
        Keep(deck);
        return true;
    }

    public bool Remove(CardInfo card)
    {
        var deck = Now;
        if (!deck.Remove(card)) return false;
        Keep(deck);
        return true;
    }

    /// <summary>Back to the deck it started as.</summary>
    public void StartOver() { KeptDecks.Set(KeptAs, Deck?.Cards ?? []); Tell("OnDeckChanged"); }

    /// <summary>What keeps it from being played with.</summary>
    public IEnumerable<string> Problems() => Now.Problems();

    public void Done()
    {
        if (Problems().Any()) return;
        if (!KeptDecks.Has(KeptAs)) Keep(Now);
        Tell("OnDeckDone");
        if (DoneGoesTo.Trim() is { Length: > 0 } to && Entity?.Scene is { } scene && !UIMenu.Show(scene, to)) Game.LoadScene(to);
    }

    List<CardInfo> All()
    {
        var only = Only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return [.. (Collection is { } c ? c.Cards.Select(x => x?.Card).OfType<CardInfo>().Distinct() : Playable()).Where(x => only.Length == 0 || only.Contains(x.Kind, StringComparer.OrdinalIgnoreCase))];
    }

    // The better versions of cards are got by upgrading, not chosen.
    static IEnumerable<CardInfo> Playable()
    {
        var better = CardLibrary.All.Select(c => c.Upgraded).OfType<CardInfo>().ToHashSet();
        return CardLibrary.All.Where(c => !better.Contains(c));
    }

    IEnumerable<CardInfo> Sorted(IEnumerable<CardInfo> cards) => SortBy switch
    {
        CardOrder.Name => cards.OrderBy(c => c.Title, StringComparer.CurrentCulture),
        CardOrder.Kind => cards.OrderBy(c => c.Kind, StringComparer.CurrentCulture).ThenBy(c => c.Cost).ThenBy(c => c.Title, StringComparer.CurrentCulture),
        CardOrder.Rarity => cards.OrderByDescending(c => c.Rarity).ThenBy(c => c.Cost).ThenBy(c => c.Title, StringComparer.CurrentCulture),
        _ => cards.OrderBy(c => c.Cost).ThenBy(c => c.Title, StringComparer.CurrentCulture),
    };

    internal override void Paint(BoardBrush brush)
    {
        var (s, a, b, pad) = (brush.Scale, brush.Min, brush.Max, 16 * brush.Scale);
        brush.Box(a, b, BackColor, CornerRadius);
        var deck = Now;
        var side = MathF.Min((b.X - a.X) * .34f, 400 * s);
        var split = b.X - side;
        var bar = 40 * s;

        // The kinds, and the order.
        var all = All();
        var x = a.X + pad;
        foreach (var kind in all.Select(c => c.Kind).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCulture).Prepend(""))
        {
            var name = kind.Length == 0 ? "All" : kind;
            var wide = brush.WidthOf(name, FontSize * .9f) + 28 * s;
            if (x + wide > split - 210 * s) break;
            brush.Button("kind " + kind, name, new(x, a.Y + pad), new(x + wide, a.Y + pad + bar), () => Showing = kind, on: Showing.Equals(kind, StringComparison.OrdinalIgnoreCase));
            x += wide + 8 * s;
        }
        brush.Button("sort", $"By {SortBy.ToString().ToLowerInvariant()}", new(split - pad - 180 * s, a.Y + pad), new(split - pad, a.Y + pad + bar), () => SortBy = (CardOrder)(((int)SortBy + 1) % 4));

        // The cards.
        var shown = Sorted(all.Where(c => (Showing.Length == 0 || c.Kind.Equals(Showing, StringComparison.OrdinalIgnoreCase)) &&
            (Search.Length == 0 || c.Title.Contains(Search, StringComparison.CurrentCultureIgnoreCase) || CardFaces.Fill(c).Contains(Search, StringComparison.CurrentCultureIgnoreCase)))).ToList();
        Vector2 gridA = new(a.X + pad, a.Y + 2 * pad + bar), gridB = new(split - pad, b.Y - pad);
        var (columns, gap) = (Math.Max(1, Columns), 14 * s);
        var w = (gridB.X - gridA.X - 12 * s - gap * (columns - 1)) / columns;
        var h = w * CardPainting.Shape(Design);
        var row = h + gap + 24 * s;
        var rows = (shown.Count + columns - 1) / columns;
        brush.Scrolled("cards", gridA, gridB, rows * row, down =>
        {
            for (var i = 0; i < shown.Count; i++)
            {
                var card = shown[i];
                var p = gridA + new Vector2(i % columns * (w + gap), i / columns * row - down);
                var (min, max) = (p, p + new Vector2(w, h));
                var (has, own) = (deck.CountOf(card), Owned(card));
                var room = deck.HasRoomFor(card) && has < own;
                var over = brush.Spot("card " + card.Name, min, max, () => Add(card), () => Remove(card));
                if (max.Y < gridA.Y || min.Y > gridB.Y) continue;
                if (over) brush.Box(min - new Vector2(4 * s), max + new Vector2(4 * s), AccentColor with { W = room ? .9f : .35f }, 12);
                brush.Card(card, Design, min, max, room || has > 0 ? 1 : .45f);
                var says = own == int.MaxValue ? has > 0 ? $"{has} in the deck" : "" : $"{has} of {own}";
                brush.Write(says, new(min.X, max.Y + 2 * s), new(max.X, max.Y + 24 * s), FontSize * .75f, has > 0 ? AccentColor : TextColor with { W = .5f }, TextAlign.Center);
            }
        });
        if (shown.Count == 0) brush.Write(CardLibrary.All.Count == 0 ? "The project has no cards yet." : "No cards like that.", gridA, gridB, FontSize, TextColor with { W = .5f }, TextAlign.Center);

        // The deck.
        brush.Box(new(split, a.Y), b, new(1, 1, 1, .05f), CornerRadius);
        var left = split + pad;
        var right = b.X - pad;
        brush.Write(deck.Title, new(left, a.Y + pad), new(right - 90 * s, a.Y + pad + bar), FontSize * 1.25f, TextColor, bold: true);
        brush.Write(deck.Most > 0 ? $"{deck.Count}/{deck.Most}" : deck.Count.ToString(CultureInfo.CurrentCulture), new(right - 100 * s, a.Y + pad), new(right, a.Y + pad + bar), FontSize * 1.1f, AccentColor, TextAlign.Right, bold: true);
        // How much its cards cost, as bars.
        var y = a.Y + pad + bar + 6 * s;
        var costs = Enumerable.Range(0, 7).Select(c => deck.Cards.Where(k => c == 6 ? k.Card!.Cost >= 6 : k.Card!.Cost == c).Sum(k => k.Count)).ToArray();
        var tall = 46 * s;
        var step = (right - left) / 7;
        for (var c = 0; c < 7; c++)
        {
            var high = tall * costs[c] / Math.Max(1, costs.Max());
            brush.Box(new(left + c * step + 3 * s, y + tall - high), new(left + (c + 1) * step - 3 * s, y + tall), AccentColor with { W = .75f }, 3);
            brush.Write(c == 6 ? "6+" : c.ToString(CultureInfo.InvariantCulture), new(left + c * step, y + tall), new(left + (c + 1) * step, y + tall + 20 * s), FontSize * .65f, TextColor with { W = .5f }, TextAlign.Center);
        }
        y += tall + 28 * s;
        var problems = deck.Problems().ToList();
        var foot = b.Y - pad - bar - (problems.Count > 0 ? 50 * s : 8 * s);
        var line = 34 * s;
        var lines = Sorted(deck.Cards.Select(c => c.Card!).Distinct()).ToList();
        CardInfo? about = null;
        var beside = Vector2.Zero;
        brush.Scrolled("deck", new(left, y), new(right, foot), lines.Count * line, down =>
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var card = lines[i];
                Vector2 min = new(left, y + i * line - down), max = new(right - 10 * s, min.Y + line - 4 * s);
                var over = brush.Spot("deck " + card.Name, min, max, () => Remove(card), () => Add(card));
                if (max.Y < y || min.Y > foot) continue;
                if (over) (about, beside) = (card, min);
                var tone = card.Color;
                brush.Box(min, max, new Vector4(tone.X, tone.Y, tone.Z, over ? .6f : .32f), 6);
                brush.Write(card.Cost.ToString(CultureInfo.InvariantCulture), min, new(min.X + 30 * s, max.Y), FontSize * .85f, new(.6f, .82f, 1, 1), TextAlign.Center, bold: true);
                brush.Write(card.Title, new(min.X + 34 * s, min.Y), new(max.X - 40 * s, max.Y), FontSize * .85f, TextColor);
                brush.Write($"×{deck.CountOf(card)}", new(max.X - 44 * s, min.Y), new(max.X - 8 * s, max.Y), FontSize * .85f, AccentColor, TextAlign.Right, bold: true);
            }
        });
        if (problems.Count > 0) brush.Write(problems[0], new(left, foot + 4 * s), new(right, foot + 50 * s), FontSize * .75f, new(1, .6f, .45f, 1), wrap: true);
        var floor = b.Y - pad;
        var middle = DoneText.Length > 0 ? left + (right - left) * .42f : right;
        brush.Button("over", "Start over", new(left, floor - bar), new(middle - 4 * s, floor), StartOver);
        if (DoneText.Length > 0) brush.Button("done", DoneText, new(middle + 4 * s, floor - bar), new(right, floor), Done, on: problems.Count == 0, enabled: problems.Count == 0);
        // A card in the deck that is pointed at shows itself beside the list.
        if (about is not null)
        {
            var big = new Vector2(230 * s, 230 * s * CardPainting.Shape(Design));
            var at = new Vector2(split - big.X - 10 * s, Math.Clamp(beside.Y - big.Y / 3, a.Y + pad, MathF.Max(a.Y + pad, b.Y - pad - big.Y)));
            brush.Box(at - new Vector2(5 * s), at + big + new Vector2(5 * s), new(0, 0, 0, .6f), 14);
            brush.Card(about, Design, at, at + big);
        }
    }
}

public enum CardChoiceFor
{
    /// <summary>Cards the player hasn't got: the one chosen joins the deck.</summary>
    Reward,
    /// <summary>One in the deck becomes its better version.</summary>
    Upgrade,
    /// <summary>One leaves the deck for good.</summary>
    Remove,
    /// <summary>Only to see what is in the deck.</summary>
    Look,
}

/// <summary>
/// A screen to choose a card on: a reward after a battle, one to upgrade at a rest, one to be rid of. It changes the kept deck <see cref="KeptAs"/> itself.
/// Scripts on it hear <c>OnCardChosen(CardInfo)</c> (the card as it is now), and <c>OnChoiceSkipped()</c>.
/// </summary>
public sealed class UICardChoice : UIBoard
{
    public UICardChoice() => Size = new(1300, 760);

    public CardChoiceFor For { get; set; }

    /// <summary>The kept deck it is about: the Card Pile's own Kept As.</summary>
    public string KeptAs { get; set; } = "my deck";

    /// <summary>What the kept deck is until it is changed the first time.</summary>
    public CardDeck? StartsAs { get; set; }

    /// <summary>Where rewards come from. Empty: every card in the project.</summary>
    [ShowIf(nameof(For), CardChoiceFor.Reward)] public CardDeck? From { get; set; }
    [ShowIf(nameof(For), CardChoiceFor.Reward), Range(1, 10)] public int Offers { get; set; } = 3;

    /// <summary>Words over the cards. Empty: what it is for.</summary>
    public string Heading { get; set; } = "";
    public bool CanSkip { get; set; } = true;
    public CardDesign? Design { get; set; }

    /// <summary>Its object is turned off once the choice is made.</summary>
    public bool ClosesAfter { get; set; } = true;

    /// <summary>Then: a menu to show, or a scene to go to (back to the map).</summary>
    public string ThenGoesTo { get; set; } = "";

    List<CardInfo>? _offers;
    CardInfo? _sure;

    /// <summary>The cards to choose from now.</summary>
    [JsonIgnore, Hide]
    public IReadOnlyList<CardInfo> Cards
    {
        get
        {
            if (For == CardChoiceFor.Reward)
            {
                if (_offers is not null) return _offers;
                var better = CardLibrary.All.Select(c => c.Upgraded).OfType<CardInfo>().ToHashSet();
                return _offers = CardLibrary.Offer(Offers, From?.Cards.Select(c => c?.Card).OfType<CardInfo>() ?? CardLibrary.All.Where(c => !better.Contains(c)));
            }
            return [.. Deck().SelectMany(c => Enumerable.Repeat(c.Card!, Math.Min(c.Count, 200))).Where(c => For != CardChoiceFor.Upgrade || c.Upgraded is not null).OrderBy(c => c.Cost).ThenBy(c => c.Title, StringComparer.CurrentCulture)];
        }
    }

    List<CardCount> Deck() => KeptDecks.Has(KeptAs) ? KeptDecks.Get(KeptAs) : [.. (StartsAs?.Cards ?? []).Where(c => c?.Card is not null)];

    /// <summary>Other cards to choose from: for the next battle's reward. A list of your own, or null to pick again.</summary>
    public void Offer(IEnumerable<CardInfo>? cards = null) => _offers = cards?.ToList();

    /// <summary>Shows it, for something, with new cards on offer.</summary>
    public void Open(CardChoiceFor what)
    {
        (For, _offers, _sure) = (what, null, null);
        if (Entity is { } e) e.Active = true;
    }

    public void Choose(CardInfo card)
    {
        if (For == CardChoiceFor.Look || !Cards.Contains(card)) return;
        if (!KeptDecks.Has(KeptAs)) KeptDecks.Set(KeptAs, Deck());
        var now = card;
        switch (For)
        {
            case CardChoiceFor.Reward: KeptDecks.Gain(KeptAs, card); break;
            case CardChoiceFor.Remove: KeptDecks.Lose(KeptAs, card); break;
            case CardChoiceFor.Upgrade: KeptDecks.Upgrade(KeptAs, card); now = card.Upgraded!; break;
        }
        (_offers, _sure) = (null, null);
        Tell("OnCardChosen", now);
        Close();
    }

    public void Skip()
    {
        (_offers, _sure) = (null, null);
        Tell("OnChoiceSkipped");
        Close();
    }

    void Close()
    {
        if (ClosesAfter && Entity is { } e) e.Active = false;
        if (ThenGoesTo.Trim() is { Length: > 0 } to && Entity?.Scene is { } scene && !UIMenu.Show(scene, to)) Game.LoadScene(to);
    }

    internal override void Paint(BoardBrush brush)
    {
        var (s, a, b, pad) = (brush.Scale, brush.Min, brush.Max, 20 * brush.Scale);
        brush.Box(a, b, BackColor, CornerRadius);
        var cards = Cards;
        var head = 60 * s;
        var says = Heading.Length > 0 ? Heading : For switch { CardChoiceFor.Reward => "Choose a card", CardChoiceFor.Upgrade => "Choose a card to upgrade", CardChoiceFor.Remove => "Choose a card to be rid of", _ => $"Your deck · {cards.Count}" };
        brush.Write(says, new(a.X + pad, a.Y + pad / 2), new(b.X - pad, a.Y + pad / 2 + head), FontSize * 1.5f, TextColor, TextAlign.Center, bold: true);
        var foot = 52 * s;
        Vector2 min = new(a.X + pad, a.Y + pad + head), max = new(b.X - pad, b.Y - pad - foot);
        var sure = _sure is { } chosen && cards.Contains(chosen) ? chosen : _sure = null;
        if (sure is not null)
        {
            // What it is, and what it would become.
            var high = MathF.Min(max.Y - min.Y, 460 * s);
            var wide = high / CardPainting.Shape(Design);
            var middle = (min + max) / 2;
            var space = 70 * s;
            Vector2 left = new(middle.X - space - wide, middle.Y - high / 2), right = new(middle.X + space, middle.Y - high / 2);
            brush.Card(sure, Design, left, left + new Vector2(wide, high));
            brush.Card(sure.Upgraded!, Design, right, right + new Vector2(wide, high));
            brush.Fill([middle + new Vector2(-26, -22) * s, middle + new Vector2(26, 0) * s, middle + new Vector2(-26, 22) * s], AccentColor);
            brush.Button("yes", "Upgrade", new(middle.X + 8 * s, b.Y - pad - foot + 8 * s), new(middle.X + 208 * s, b.Y - pad), () => Choose(sure), on: true);
            brush.Button("no", "Back", new(middle.X - 208 * s, b.Y - pad - foot + 8 * s), new(middle.X - 8 * s, b.Y - pad), () => _sure = null);
            return;
        }
        var few = cards.Count <= 5;
        var gap = (few ? 36 : 16) * s;
        var columns = few ? Math.Max(1, cards.Count) : 6;
        var w = MathF.Min((max.X - min.X - 12 * s - gap * (columns - 1)) / columns, few ? 300 * s : float.MaxValue);
        if (few) w = MathF.Min(w, (max.Y - min.Y - 20 * s) / CardPainting.Shape(Design));
        var h = w * CardPainting.Shape(Design);
        var start = few ? new Vector2((min.X + max.X - columns * w - (columns - 1) * gap) / 2, (min.Y + max.Y - h) / 2) : min + new Vector2(0, 6 * s);
        void Cards_(float down)
        {
            for (var i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                var p = start + new Vector2(i % columns * (w + gap), i / columns * (h + gap) - down);
                var over = brush.Spot($"card {i}", p, p + new Vector2(w, h), For == CardChoiceFor.Look ? null : For == CardChoiceFor.Upgrade ? () => _sure = card : () => Choose(card));
                if (p.Y > max.Y || p.Y + h < min.Y) continue;
                var grow = new Vector2(over && few ? 10 * s : 0);
                if (over) brush.Box(p - grow - new Vector2(4 * s), p + new Vector2(w, h) + grow + new Vector2(4 * s), AccentColor with { W = .9f }, 14);
                brush.Card(card, Design, p - grow, p + new Vector2(w, h) + grow);
            }
        }
        if (few) Cards_(0);
        else brush.Scrolled("cards", min, max, (cards.Count + columns - 1) / columns * (h + gap), Cards_);
        if (cards.Count == 0) brush.Write(For == CardChoiceFor.Upgrade ? "Nothing in the deck can be upgraded." : "There are no cards.", min, max, FontSize, TextColor with { W = .6f }, TextAlign.Center);
        var mid = (a.X + b.X) / 2;
        if (CanSkip || For == CardChoiceFor.Look || cards.Count == 0)
            brush.Button("skip", For == CardChoiceFor.Look ? "Close" : "Skip", new(mid - 100 * s, b.Y - pad - foot + 8 * s), new(mid + 100 * s, b.Y - pad), Skip);
    }
}

/// <summary>
/// The map of a run (<see cref="RunMap"/>): its stops from the bottom up, the roads between them, where the player has been and where they can go now. Clicking one of those goes there.
/// Scripts on it hear <c>OnStopChosen(RunStop)</c>.
/// </summary>
public sealed class UIRunMap : UIBoard
{
    public UIRunMap() => Size = new(900, 900);

    public RunMap? Map { get; set; }
    [Range(40, 300)] public float FloorHeight { get; set; } = 110;
    [Range(16, 150)] public float StopSize { get; set; } = 54;
    public Vector4 RoadColor { get; set; } = new(1, 1, 1, .28f);

    /// <summary>What each picture means, at the side.</summary>
    public bool ShowKey { get; set; } = true;

    /// <summary>Clicking a stop only tells the scripts, and one of them goes there (<see cref="RunMap.Go"/>).</summary>
    public bool OnlyTells { get; set; }

    /// <summary>Where a stop is drawn: across 0..1, and a little up or down.</summary>
    public static Vector2 PlaceOf(RunStop stop) => stop.Place;

    RunStop? _seen;
    bool _scrolled;
    int _waited;

    public void Choose(RunStop stop)
    {
        if (Map is not { } map || !map.Choices.Contains(stop)) return;
        if (!OnlyTells) map.Go(stop, scene: false);
        Tell("OnStopChosen", stop);
        if (!OnlyTells && stop.Scene.Length > 0) Game.LoadScene(stop.Scene);
    }

    internal override void Paint(BoardBrush brush)
    {
        var (s, a, b, pad) = (brush.Scale, brush.Min, brush.Max, 20 * brush.Scale);
        brush.Box(a, b, BackColor, CornerRadius);
        if (Map is not { } map) { brush.Write("Choose a Run Map for it.", a, b, FontSize, TextColor with { W = .6f }, TextAlign.Center); return; }
        // The scene's scripts go first: starting a run may be theirs to do.
        if (GameSession.Current is not null && !map.HasBegun && _waited++ < 3) return;
        // (In the editor, with no game running, a map to look at.)
        var playing = GameSession.Current is not null;
        IReadOnlyList<RunStop> stops = playing ? map.Map : map.Draw(map.Seed != 0 ? map.Seed : 7);
        var choices = playing ? map.Choices : [.. stops.Where(x => x.Floor == 1)];
        IReadOnlyList<RunStop> been = playing ? map.Been : [];
        var here = been.LastOrDefault();
        var head = 46 * s;
        brush.Write(map.Title, new(a.X + pad, a.Y + 8 * s), new(b.X - pad, a.Y + 8 * s + head), FontSize * 1.35f, TextColor, TextAlign.Center, bold: true);
        var kinds = stops.Select(x => x.Kind).Distinct().ToList();
        var key = ShowKey ? 190 * s : 0;
        Vector2 min = new(a.X + pad, a.Y + head + 12 * s), max = new(b.X - pad - key, b.Y - pad);
        var step = FloorHeight * s;
        var floors = stops.Count == 0 ? 1 : stops.Max(x => x.Floor);
        var tall = MathF.Max(floors * step, max.Y - min.Y);
        // Where the player is comes into view by itself, when the map opens and after each step.
        if (!_scrolled || _seen != here) { (_scrolled, _seen) = (true, here); ScrollTo("map", tall - ((here?.Floor ?? 0) + 1.2f) * step - (max.Y - min.Y) / 2); }
        RunStop? over = null;
        var size = StopSize * s;
        brush.Scrolled("map", min, max, tall, down =>
        {
            Vector2 At(RunStop stop) => new(min.X + size + stop.Place.X * (max.X - min.X - 2 * size), min.Y + tall - (stop.Floor - .5f + stop.Place.Y) * step - down);
            foreach (var stop in stops)
                foreach (var next in stop.Next)
                {
                    Vector2 p = At(stop), q = At(next);
                    if (MathF.Max(p.Y, q.Y) < min.Y || MathF.Min(p.Y, q.Y) > max.Y) continue;
                    var way = Vector2.Normalize(q - p);
                    (p, q) = (p + way * size * .62f, q - way * size * .62f);
                    var walked = been.Contains(stop) && been.Contains(next);
                    var open = stop == here && choices.Contains(next);
                    var color = walked ? AccentColor : open ? TextColor with { W = .85f } : RoadColor;
                    // A dashed line, whole where the player has walked.
                    var length = Vector2.Distance(p, q);
                    if (Vector2.Dot(q - p, way) <= 0) continue;
                    var dash = walked ? length : 11 * s;
                    for (var d = 0f; d < length; d += dash + 8 * s) brush.Line(p + way * d, p + way * MathF.Min(length, d + dash), walked ? 5 : 3.5f, color);
                }
            foreach (var stop in stops)
            {
                var at = At(stop);
                var (can, was) = (choices.Contains(stop), been.Contains(stop));
                var big = stop.Next.Count == 0 && floors > 1 ? size * 1.45f : size;
                var half = new Vector2(big / 2);
                // Every stop can be pointed at, to see what it is; only the next ones can be gone to.
                if (brush.Spot("stop " + stop.Id, at - half, at + half, can ? () => Choose(stop) : null)) over = stop;
                if (at.Y + big < min.Y || at.Y - big > max.Y) continue;
                var pulse = can && playing ? 1 + .07f * MathF.Sin((float)RichText.Now * 4) : 1;
                if (over == stop) pulse *= 1.12f;
                half *= pulse;
                var tone = stop.Kind.Color;
                var dim = can || was ? 1 : .5f;
                brush.Box(at - half, at + half, new(tone.X * .34f * dim, tone.Y * .34f * dim, tone.Z * .34f * dim, 1), big / s);
                brush.Frame(at - half, at + half, stop == here ? AccentColor : can ? TextColor : new(tone.X * dim, tone.Y * dim, tone.Z * dim, 1), big / s, can || stop == here ? 4 : 2);
                if (!brush.Picture(stop.Kind.Picture, at - half * .66f, at + half * .66f, new(dim, dim, dim, 1)))
                    brush.Icon(stop.Kind.Icon, at, big * .52f * pulse, new(MathF.Min(1, tone.X * 1.15f) * dim, MathF.Min(1, tone.Y * 1.15f) * dim, MathF.Min(1, tone.Z * 1.15f) * dim, 1));
                if (was && stop != here) brush.Icon(BoardIcon.Tick, at + half * .72f, 20 * s, AccentColor);
            }
        });
        if (ShowKey)
        {
            var y = min.Y;
            foreach (var kind in kinds)
            {
                Vector2 p = new(b.X - pad - key + 14 * s, y), icon = new(28 * s);
                if (over?.Kind == kind) brush.Box(p - new Vector2(6 * s, 4 * s), new(b.X - pad, y + 32 * s), new(1, 1, 1, .1f), 6);
                if (!brush.Picture(kind.Picture, p, p + icon)) brush.Icon(kind.Icon, p + icon / 2, 24 * s, kind.Color);
                brush.Write(kind.Title, new(p.X + 38 * s, y), new(b.X - pad, y + 28 * s), FontSize * .85f, TextColor);
                y += 38 * s;
            }
            if (over is not null)
            {
                var kind = over.Kind;
                brush.Write(kind.Title, new(max.X + 14 * s, y + 16 * s), new(b.X - pad, y + 44 * s), FontSize, AccentColor, bold: true);
                brush.Write(kind.About, new(max.X + 14 * s, y + 48 * s), new(b.X - pad, b.Y - pad), FontSize * .8f, TextColor with { W = .8f }, vertical: VerticalAlign.Top, wrap: true);
            }
        }
    }
}

/// <summary>
/// Every <see cref="Fighter"/>'s health, guard and statuses under their feet, and over each foe what it is about to do. One of these does the whole scene. Pointing at a status or a move
/// says what it does.
/// </summary>
public sealed class UIFighters : UIBoard
{
    public UIFighters()
    {
        (Anchor, Margin, FontSize) = (UIAnchor.Stretch, 0, 20);
        BackColor = new(.05f, .06f, .08f, .8f);
    }

    [Range(60, 500)] public float BarWidth { get; set; } = 170;
    public Vector4 HealthColor { get; set; } = new(.86f, .23f, .25f, 1);
    public Vector4 GuardColor { get; set; } = new(.42f, .68f, 1, 1);

    /// <summary>What foes are about to do. Off: the player has to guess.</summary>
    public bool ShowMoves { get; set; } = true;
    public bool ShowNames { get; set; } = true;

    /// <summary>The player's energy, and how many cards are left to draw, in the bottom left corner.</summary>
    public bool ShowEnergy { get; set; } = true;

    /// <summary>The health bars are this far below each fighter's middle, in metres.</summary>
    public float BarsBelow { get; set; } = 1.1f;

    internal override bool Interactive => false;

    internal override void Paint(BoardBrush brush)
    {
        if (Entity?.Scene is not { } scene || Camera.MainIn(scene) is not { } camera) return;
        var s = brush.Scale;
        var mouse = Input.MousePosition;
        var over = ((string Title, string Text, Vector2 At)?)null;
        bool Over(Vector2 a, Vector2 b) => mouse.X >= a.X && mouse.Y >= a.Y && mouse.X < b.X && mouse.Y < b.Y;
        foreach (var fighter in scene.Active<Fighter>().Where(f => f.Enabled && !f.IsGone))
        {
            var place = fighter.Entity!.Transform.WorldPosition();
            var low = camera.WorldToScreenPoint(place - new Vector3(0, BarsBelow, 0));
            var high = camera.WorldToScreenPoint(place + new Vector3(0, fighter.LabelHeight, 0));
            if (!(low.Z > 0) || float.IsNaN(low.X)) continue;
            var half = BarWidth * s / 2;
            var bar = 18 * s;
            Vector2 a = new(low.X - half, low.Y), b = new(low.X + half, low.Y + bar);
            if (fighter.Health is { } health)
            {
                brush.Box(a, b, BackColor, 9);
                var to = a.X + (b.X - a.X) * health.Share;
                if (health.Share > 0) brush.Box(a, new(MathF.Max(to, a.X + bar * .8f), b.Y), fighter.Guard > 0 ? Vector4.Lerp(HealthColor, GuardColor, .55f) : HealthColor, 9);
                brush.Write($"{MathF.Ceiling(MathF.Min(health.Current, health.Most)).ToString(CultureInfo.CurrentCulture)}/{health.Most.ToString("0", CultureInfo.CurrentCulture)}", a, b, FontSize * .78f, TextColor, TextAlign.Center, bold: true, outlined: true);
                if (fighter.Guard > 0)
                {
                    brush.Frame(a, b, GuardColor, 9, 2);
                    var at = new Vector2(a.X - 4 * s, (a.Y + b.Y) / 2);
                    brush.Icon(BoardIcon.Shield, at, 36 * s, GuardColor);
                    brush.Write(fighter.Guard.ToString(CultureInfo.CurrentCulture), at - new Vector2(24 * s), at + new Vector2(24 * s), FontSize * .85f, TextColor, TextAlign.Center, bold: true, outlined: true);
                }
            }
            var y = b.Y + 4 * s;
            if (ShowNames) { brush.Write(fighter.Name, new(low.X - half * 1.5f, y), new(low.X + half * 1.5f, y + 22 * s), FontSize * .8f, TextColor with { W = .85f }, TextAlign.Center, outlined: true); y += 24 * s; }
            // Its statuses in a row.
            var each = 30 * s;
            var statuses = fighter.Statuses;
            var x = low.X - statuses.Count * each / 2;
            foreach (var some in statuses)
            {
                var (status, p) = (some.Status!, new Vector2(x, y));
                var q = p + new Vector2(each - 2 * s);
                if (!brush.Picture(status.Picture, p, q)) brush.Icon(status.Icon, (p + q) / 2, 22 * s, status.Color);
                brush.Write(some.Count.ToString(CultureInfo.CurrentCulture), p, q + new Vector2(3 * s), FontSize * .68f, TextColor, TextAlign.Right, VerticalAlign.Bottom, bold: true, outlined: true);
                if (Over(p, q)) over = ($"{status.Title} {some.Count}", status.Say(some.Count), new(q.X, p.Y));
                x += each;
            }
            if (!ShowMoves || fighter.Side != FighterSide.Foe || fighter.Next is not { } next) continue;
            // What it is about to do.
            var signs = Signs(fighter, next, scene);
            var wide = signs.Sum(i => 40 * s + (i.Text.Length > 0 ? brush.WidthOf(i.Text, FontSize * 1.15f) + 4 * s : 0));
            var top = high.Y - 44 * s + MathF.Sin((float)RichText.Now * 2.2f + low.X) * 3 * s;
            Vector2 m = new(high.X - wide / 2 - 8 * s, top), n = new(high.X + wide / 2 + 8 * s, top + 44 * s);
            brush.Box(m, n, BackColor with { W = BackColor.W * .8f }, 12);
            var at2 = m.X + 8 * s;
            foreach (var (icon, text, color, _) in signs)
            {
                brush.Icon(icon, new(at2 + 18 * s, top + 22 * s), 28 * s, color);
                at2 += 40 * s;
                if (text.Length == 0) continue;
                var wd = brush.WidthOf(text, FontSize * 1.15f) + 4 * s;
                brush.Write(text, new(at2 - 2 * s, top), new(at2 + wd + 6 * s, top + 44 * s), FontSize * 1.15f, TextColor, bold: true, outlined: true);
                at2 += wd;
            }
            if (Over(m, n)) over = (next.Hidden ? "?" : next.Title, string.Join(" ", signs.Select(i => i.Says)), new(n.X, m.Y));
        }
        if (ShowEnergy && scene.Active<CardPlayer>().FirstOrDefault() is { } player)
        {
            var middle = new Vector2(brush.Min.X + 90 * s, brush.Max.Y - 210 * s);
            var half = new Vector2(46 * s);
            if (player.UsesEnergy)
            {
                brush.Box(middle - half, middle + half, BackColor with { W = 1 }, 46);
                brush.Frame(middle - half, middle + half, player.Energy > 0 ? AccentColor : TextColor with { W = .3f }, 46, 4);
                brush.Write($"{player.Energy}/{player.EnergyEachTurn}", middle - half, middle + half, FontSize * 1.6f, TextColor with { W = player.Energy > 0 ? 1 : .5f }, TextAlign.Center, bold: true);
                if (Over(middle - half, middle + half)) over = ("Energy", "What playing cards costs. It is back at the start of each turn.", new(middle.X + half.X, middle.Y - half.Y));
            }
            if (player.Draws is { } draws)
                brush.Write($"{draws.Count} to draw{(player.Discards is { } used ? $" · {used.Count} used" : "")}", new(brush.Min.X + 24 * s, middle.Y + 54 * s), new(brush.Min.X + 400 * s, middle.Y + 80 * s), FontSize * .8f, TextColor with { W = .75f }, outlined: true);
        }
        if (over is { } note) brush.Note(note.Title, note.Text, note.At);
    }

    /// <summary>A move in pictures: damage with what it comes to now, guard, statuses.</summary>
    internal static List<(BoardIcon Icon, string Text, Vector4 Color, string Says)> Signs(Fighter fighter, CardMove move, Scene scene)
    {
        var signs = new List<(BoardIcon, string, Vector4, string)>();
        if (move.Hidden) return [(BoardIcon.Question, "", new(.8f, .8f, .85f, 1), "Something is coming.")];
        var hero = scene.Active<Fighter>().FirstOrDefault(f => f.Side == FighterSide.Player);
        foreach (var effect in move.Effects)
        {
            if (effect is null) continue;
            switch (effect.Does)
            {
                case EffectDoes.Damage:
                {
                    var amount = fighter.DamageTo(hero, effect.Amount);
                    signs.Add((amount >= 20 ? BoardIcon.Swords : BoardIcon.Sword, effect.Times > 1 ? $"{amount}×{effect.Times}" : $"{amount}", new(1, .5f, .4f, 1), $"Hits for {amount}{(effect.Times > 1 ? $", {effect.Times} times" : "")}."));
                    break;
                }
                case EffectDoes.LoseHealth: signs.Add((BoardIcon.Drop, $"{effect.Amount}", new(.95f, .3f, .4f, 1), $"Takes {effect.Amount} health, whatever the guard.")); break;
                case EffectDoes.Guard: signs.Add((BoardIcon.Shield, "", new(.5f, .74f, 1, 1), "Guards itself.")); break;
                case EffectDoes.Heal: signs.Add((BoardIcon.Heart, "", new(.5f, .9f, .5f, 1), "Heals itself.")); break;
                case EffectDoes.GiveStatus when effect.Status is { } status:
                    signs.Add(effect.Harms ? (BoardIcon.Down, "", new(.8f, .55f, 1, 1), $"Gives you {effect.Amount} {status.Title}.") : (BoardIcon.Up, "", new(1, .8f, .4f, 1), $"Gains {effect.Amount} {status.Title}."));
                    break;
                default: signs.Add((BoardIcon.Question, "", new(.8f, .8f, .85f, 1), effect.Say().Replace("<b>", "").Replace("</b>", ""))); break;
            }
        }
        if (signs.Count == 0) signs.Add((BoardIcon.None, "…", new(1, 1, 1, .6f), "Does nothing this turn."));
        return signs;
    }
}
