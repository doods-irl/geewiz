using System.Globalization;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A list of cards in a file of its own (New Data Asset > Card Deck), with the rules it must keep to.</summary>
public class CardDeck : DataAsset
{
    public string Title = "New Deck";
    public List<CardCount> Cards = [];

    /// <summary>The fewest and most cards it may have, and the most of one kind. 0: any number.</summary>
    [Header("Rules")] [Min(0)] public int Fewest;
    [Min(0)] public int Most;
    [Min(0)] public int MostOfEach;

    public int Count => Cards.Where(c => c?.Card is not null).Sum(c => Math.Max(c.Count, 0));
    public int CountOf(CardInfo card) => Cards.Where(c => c?.Card == card).Sum(c => Math.Max(c.Count, 0));

    /// <summary>Whether another of a card may go in.</summary>
    public bool HasRoomFor(CardInfo card) => (Most <= 0 || Count < Most) && (MostOfEach <= 0 || CountOf(card) < MostOfEach);

    public bool Add(CardInfo card)
    {
        if (!HasRoomFor(card)) return false;
        if (Cards.FirstOrDefault(c => c.Card == card) is { } known) known.Count++; else Cards.Add(new() { Card = card });
        return true;
    }

    public bool Remove(CardInfo card)
    {
        if (Cards.FirstOrDefault(c => c.Card == card && c.Count > 0) is not { } known) return false;
        if (--known.Count <= 0) Cards.Remove(known);
        return true;
    }

    /// <summary>What keeps it from being played with, in words. Nothing: it's fine.</summary>
    public IEnumerable<string> Problems()
    {
        if (Fewest > 0 && Count < Fewest) yield return $"It has {Count} cards and needs at least {Fewest}.";
        if (Most > 0 && Count > Most) yield return $"It has {Count} cards and may have at most {Most}.";
        if (MostOfEach > 0)
            foreach (var card in Cards.Where(c => c?.Card is not null).Select(c => c.Card!).Distinct())
                if (CountOf(card) > MostOfEach) yield return $"It has {CountOf(card)} of {card.Title} and may have at most {MostOfEach}.";
    }
}

/// <summary>Every kind of card in the project.</summary>
public static class CardLibrary
{
    public static IReadOnlyList<CardInfo> All => DataAssets.All<CardInfo>();

    /// <summary>A card by its file's name, or its title.</summary>
    public static CardInfo? Find(string name) =>
        All.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All.FirstOrDefault(c => c.Title.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Different cards picked at random, for a reward or a shop. Rarer ones come up less often.</summary>
    public static List<CardInfo> Offer(int count, IEnumerable<CardInfo>? from = null, Random? random = null)
    {
        random ??= Random.Shared;
        var (left, picked) = ((from ?? All).Distinct().ToList(), new List<CardInfo>());
        static double Weight(CardInfo c) => c.Rarity switch { CardRarity.Common => 60, CardRarity.Uncommon => 30, CardRarity.Rare => 9, _ => 2 };
        while (picked.Count < count && left.Count > 0)
        {
            var at = random.NextDouble() * left.Sum(Weight);
            var i = 0;
            while (i < left.Count - 1 && (at -= Weight(left[i])) > 0) i++;
            picked.Add(left[i]);
            left.RemoveAt(i);
        }
        return picked;
    }
}

public enum CardPlace { Top, Bottom, Anywhere }

/// <summary>
/// A pile of cards: the draw pile, the discard pile. It holds cards without an object for each, and a Mesh Renderer beside it with the <b>Card</b> shader draws it as thick as it is full.
/// <code>
/// pile.Shuffle();
/// var card = pile.Draw();        // a Playing Card on top of the pile, to move wherever it goes
/// discard.Put(card);             // flies over and joins it
/// </code>
/// </summary>
public sealed class CardPile : Component
{
    /// <summary>What is in it to begin with.</summary>
    public CardDeck? Deck { get; set; }

    /// <summary>More cards to begin with, beside the deck's.</summary>
    public List<CardCount> StartsWith { get; set; } = [];
    public bool Shuffled { get; set; } = true;

    /// <summary>The same number shuffles the same way every time. 0: differently each time.</summary>
    [Min(0)] public int Seed { get; set; }

    /// <summary>Takes only cards of these kinds, with commas between (empty: any).</summary>
    public string Only { get; set; } = "";

    /// <summary>
    /// A name to remember the deck by: cards the player gains and loses for good (<see cref="Gain"/>, <see cref="Lose"/>) go from scene to scene and into saved games.
    /// </summary>
    public string KeptAs { get; set; } = "";

    [Header("Look")] public CardDesign? Design { get; set; }

    /// <summary>Shows the top card's front.</summary>
    public bool FaceUp { get; set; }

    /// <summary>How untidily the cards lie, in degrees.</summary>
    [Range(0, 30)] public float Mess { get; set; }

    /// <summary>A prefab for the cards drawn from it, with a Playing Card on it. Empty: a plain one.</summary>
    [PrefabFile] public string CardPrefab { get; set; } = "";

    [JsonIgnore, Hide] public Action? Changed { get; set; }

    readonly List<CardCopy> _cards = [];            // the last is the top
    bool _filled;
    int _arriving;
    Random? _random;

    /// <summary>What is in it, the top card first.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<CardCopy> Cards { get { Fill(); return [.. Enumerable.Reverse(_cards)]; } }
    [JsonIgnore, Hide] public int Count { get { Fill(); return _cards.Count; } }
    [JsonIgnore, Hide] public CardCopy? Top { get { Fill(); return _cards.LastOrDefault(); } }

    internal Random Luck => _random ??= Seed != 0 ? new Random(Seed) : new Random();

    /// <summary>The whole deck as it starts: the deck's cards, or what was kept.</summary>
    [JsonIgnore, Hide]
    public IReadOnlyList<CardCount> List
    {
        get
        {
            if (KeptAs.Trim().Length > 0 && GameSession.Current is not null && Dialogue.Variables.Has(Key)) return Parse(Dialogue.Variables.GetText(Key));
            return [.. (Deck?.Cards ?? []).Concat(StartsWith).Where(c => c?.Card is not null && c.Count > 0)];
        }
    }

    string Key => $"cards {KeptAs.Trim()}";

    static List<CardCount> Parse(string text)
    {
        var list = new List<CardCount>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count)) continue;
            if (CardLibrary.Find(parts[1]) is { } card) list.Add(new() { Card = card, Count = Math.Min(count, 10_000) });
            else Core.Log.Warning($"There's no card called \"{parts[1]}\" any more: it is left out of the deck.");
        }
        return list;
    }

    void Keep(IEnumerable<CardCount> list)
    {
        if (KeptAs.Trim().Length == 0) { StartsWith = [.. list]; Deck = null; }
        else Dialogue.Variables.Set(Key, string.Join('\n', list.Select(c => FormattableString.Invariant($"{c.Count}\t{c.Card!.Name}"))));
    }

    /// <summary>A card joins the deck for good (and this pile now, if <paramref name="now"/>).</summary>
    public void Gain(CardInfo card, bool now = false)
    {
        Fill();
        var list = List.Select(c => new CardCount { Card = c.Card, Count = c.Count }).ToList();
        if (list.FirstOrDefault(c => c.Card == card) is { } known) known.Count++; else list.Add(new() { Card = card });
        Keep(list);
        if (now) Add(new CardCopy(card), CardPlace.Anywhere);
    }

    /// <summary>One of a card leaves the deck for good (and this pile, if it's in it).</summary>
    public bool Lose(CardInfo card)
    {
        Fill();
        var list = List.Select(c => new CardCount { Card = c.Card, Count = c.Count }).ToList();
        if (list.FirstOrDefault(c => c.Card == card) is not { } known) return false;
        if (--known.Count <= 0) list.Remove(known);
        Keep(list);
        Take(card);
        return true;
    }

    void Fill()
    {
        if (_filled) return;
        _filled = true;
        foreach (var some in List) for (var i = 0; i < Math.Min(some.Count, 10_000); i++) _cards.Add(new CardCopy(some.Card!));
        if (Shuffled) Mix();
    }

    /// <summary>Back to the whole deck it starts with.</summary>
    public void Restart() { _cards.Clear(); (_filled, _arriving) = (false, 0); Fill(); Touched(); }

    public bool Accepts(CardInfo card) => string.IsNullOrWhiteSpace(Only) || Only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(card.Kind, StringComparer.OrdinalIgnoreCase);

    void Mix() { for (var i = _cards.Count - 1; i > 0; i--) { var j = Luck.Next(i + 1); (_cards[i], _cards[j]) = (_cards[j], _cards[i]); } }

    public void Shuffle() { Fill(); Mix(); Touched(); }

    /// <summary>Moves cards that match to the top, keeping their order.</summary>
    public void BringUp(Func<CardInfo, bool> which)
    {
        Fill();
        var up = _cards.Where(c => which(c.Info)).ToList();
        _cards.RemoveAll(up.Contains);
        _cards.AddRange(up);
    }

    /// <summary>Its first <paramref name="count"/> cards from the top, left where they are.</summary>
    public IReadOnlyList<CardCopy> Peek(int count) => [.. Cards.Take(count)];

    public bool Add(CardCopy card, CardPlace where = CardPlace.Top)
    {
        Fill();
        if (!Accepts(card.Info)) return false;
        _cards.Insert(where switch { CardPlace.Top => _cards.Count, CardPlace.Bottom => 0, _ => Luck.Next(_cards.Count + 1) }, card);
        Touched();
        return true;
    }

    public CardCopy? TakeTop()
    {
        Fill();
        if (_cards.Count == 0) return null;
        var card = _cards[^1];
        _cards.RemoveAt(_cards.Count - 1);
        Touched();
        return card;
    }

    /// <summary>Takes one of a kind out, wherever it is.</summary>
    public CardCopy? Take(CardInfo card)
    {
        Fill();
        if (_cards.FindLastIndex(c => c.Info == card) is var at and >= 0) { var found = _cards[at]; _cards.RemoveAt(at); Touched(); return found; }
        return null;
    }

    public List<CardCopy> TakeAll() { Fill(); var all = _cards.ToList(); _cards.Clear(); _arriving = 0; Touched(); return all; }

    /// <summary>Takes the top card and makes it an object, lying where it was. Null: the pile is empty.</summary>
    public PlayingCard? Draw()
    {
        if (Entity is not { Scene: { } scene } entity || TakeTop() is not { } copy) return null;
        return Lay(scene, entity, copy, Shown);
    }

    /// <summary>The same for one of a kind, wherever it is in the pile.</summary>
    public PlayingCard? Draw(CardInfo card) => Entity is { Scene: { } scene } entity && Take(card) is { } copy ? Lay(scene, entity, copy, Shown) : null;

    PlayingCard Lay(Scene scene, Entity entity, CardCopy copy, int under)
    {
        var card = PlayingCard.Create(scene, null, copy, Design, CardPrefab);
        var t = card.Entity!.Transform;
        t.SetWorldPosition(entity.Transform.TransformPoint(new(0, 0, Height(under + 1))));
        t.SetWorldRotation(entity.Transform.WorldRotation());
        t.Scale *= entity.Transform.WorldScale();
        card.FaceUp = FaceUp;
        card.Tick(0);
        return card;
    }

    float Height(int count) => count * MathF.Max((Design ?? CardDesign.Standard).Thickness, .0002f);

    /// <summary>A card in the scene flies over and joins the pile. It counts as in it at once.</summary>
    public bool Put(PlayingCard card, CardPlace where = CardPlace.Top, float seconds = .35f)
    {
        if (Entity is not { } entity || card.Entity is not { } moving || card.Copy is not { } copy || !Accepts(copy.Info)) return false;
        card.Hand?.Release(card);
        _arriving++;
        Add(copy, where);
        card.MoveUnder(entity);
        (card.Glow, card.Grey, card.LeanTo) = (0, 0, default);
        card.Show(FaceUp);
        card.GoTo(new(0, 0, Height(Shown + _arriving)), Quaternion.Identity, Vector3.One, seconds, 0, () => { _arriving = Math.Max(0, _arriving - 1); ScriptRunner.QueueDestroy(moving); });
        return true;
    }

    void Touched()
    {
        try { Changed?.Invoke(); } catch (Exception e) { Core.Log.Error($"A script's card pile handler threw: {e}"); }
        if (GameSession.Current is not null && Entity is { } entity) ScriptRunner.Send(entity, "OnPileChanged");
    }

    // ---------------------------------------------------------------- drawing

    int Shown => Math.Max(0, (_filled ? _cards.Count : List.Sum(c => c.Count)) - _arriving);
    int _painted;

    /// <summary>What is drawn, or null when it's empty.</summary>
    [JsonIgnore, Hide]
    public Mesh Mesh
    {
        get
        {
            if (GameSession.Current is null) Dress();
            return Shown == 0 ? Nothing : CardMeshes.Get(Design ?? CardDesign.Standard, Math.Min(Shown, 500), Mess);
        }
    }

    static readonly Mesh Nothing = Empty();
    static Mesh Empty() { var b = new MeshBuilder(); var v = b.AddVertex(default, Vector3.UnitZ); b.AddTriangle(v, v, v); return b.ToMesh("No cards"); }

    internal void Dress()
    {
        if (Entity?.Get<MeshRenderer>() is not { Shader: "Card" } r) return;
        CardCopy? top = null;
        if (FaceUp) top = _filled ? _cards.Count > _arriving ? _cards[^(1 + _arriving)] : _cards.LastOrDefault() : List.LastOrDefault() is { } c ? new CardCopy(c.Card!) : null;
        // The mesh's upper side is the front: a pile that lies face down shows the back there.
        PlayingCard.Dress(r, Design ?? CardDesign.Standard, top?.Info, top?.Cost ?? 0, top?.Text ?? "");
        if (top is not null) return;
        var back = r.Textures["Back"];
        if (r.Textures.GetValueOrDefault("Front") != back) r.Textures["Front"] = back;
        if (!r.Properties.TryGetValue("Window", out var w) || w[2] != 0) r.Properties["Window"] = [0, 0, 0, 0];
        if (r.Properties.TryGetValue("Foil", out var f) && f[0] != 0) r.Properties["Foil"] = [0];
    }

    internal void Tick()
    {
        Fill();
        // One face a frame is painted ahead, so that drawing a new card never waits for it.
        if (_painted < _cards.Count && _cards[_painted++] is { } next) { CardFaces.Front(next.Info, Design ?? CardDesign.Standard, next.Cost, next.Text); CardFaces.Picture(next.Info); }
        Dress();
    }
}
