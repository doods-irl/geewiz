using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A card being played: which, on what, where and by whom.</summary>
public sealed record CardPlay(PlayingCard Card, Entity? Target, Vector3 Point, CardPlayer? Player)
{
    public CardInfo Info { get; } = Card.Info!;
}

public enum CardGoes
{
    /// <summary>To the discard pile once it has done what it does.</summary>
    ByTheRules,
    /// <summary>It joins the Card Hand or Card Pile on this object, or lies on it: a creature on the field, a slot.</summary>
    StaysHere,
}

/// <summary>Something cards can be played on: an enemy, a slot, the table. Scripts on it hear <c>OnCardPlayed(CardPlay)</c>, <c>OnCardOver(PlayingCard)</c> and <c>OnCardLeft()</c>.</summary>
public sealed class CardTarget : Component
{
    /// <summary>The box a card can be dropped in, around <see cref="Center"/>.</summary>
    public Vector3 Size { get; set; } = Vector3.One;
    public Vector3 Center { get; set; }

    /// <summary>Takes only cards of these kinds, with commas between (empty: any).</summary>
    public string Only { get; set; } = "";
    public CardGoes CardGoes { get; set; }

    /// <summary>The most cards that may stay here. 0: any number.</summary>
    [ShowIf(nameof(CardGoes), CardGoes.StaysHere), Min(0)] public int Most { get; set; }

    /// <summary>The card held over it now.</summary>
    [JsonIgnore, Hide] public PlayingCard? AimedBy { get; internal set; }

    public bool Accepts(PlayingCard card)
    {
        if (!Enabled || Entity is not { } e || !e.IsActiveInHierarchy() || card.Info is not { } info) return false;
        if (!string.IsNullOrWhiteSpace(Only) && !Only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(info.Kind, StringComparer.OrdinalIgnoreCase)) return false;
        if (CardGoes != CardGoes.StaysHere) return true;
        var held = e.Get<CardHand>()?.Count ?? e.Get<CardPile>()?.Count ?? e.Children.Count(c => c.Get<PlayingCard>() is not null);
        return (Most <= 0 || held < Most) && e.Get<CardHand>() is not { IsFull: true } && (e.Get<CardPile>()?.Accepts(info) ?? true);
    }

    float? HitBy(Ray ray)
    {
        if (!Matrix4x4.Invert(Entity!.Transform.WorldMatrix(), out var back)) return null;
        Vector3 from = Vector3.Transform(ray.Origin, back) - Center, way = Vector3.TransformNormal(ray.Direction, back), half = Vector3.Max(Vector3.Abs(Size) / 2, new(.001f));
        var (near, far) = (0f, float.MaxValue);
        for (var i = 0; i < 3; i++)
        {
            if (MathF.Abs(way[i]) < 1e-8f) { if (MathF.Abs(from[i]) > half[i]) return null; continue; }
            float a = (-half[i] - from[i]) / way[i], b = (half[i] - from[i]) / way[i];
            (near, far) = (MathF.Max(near, MathF.Min(a, b)), MathF.Min(far, MathF.Max(a, b)));
        }
        return near <= far ? near : null;
    }

    /// <summary>The nearest one under a ray that takes the card.</summary>
    internal static CardTarget? Under(Scene scene, Ray ray, PlayingCard card) =>
        scene.Active<CardTarget>().Where(t => t.Accepts(card)).Select(t => (Target: t, At: t.HitBy(ray))).Where(t => t.At is not null).OrderBy(t => t.At).Select(t => t.Target).FirstOrDefault();

    /// <summary>All that take the card, from left to right as the camera sees them.</summary>
    internal static List<CardTarget> For(Scene scene, PlayingCard card)
    {
        var camera = Camera.MainIn(scene);
        return [.. scene.Active<CardTarget>().Where(t => t.Accepts(card)).OrderBy(t => camera?.WorldToScreenPoint(t.Entity!.Transform.WorldPosition()).X ?? 0)];
    }
}

/// <summary>
/// A player of a card game: ties a draw pile, a hand and a discard pile together with turns and energy. All parts but the hand are optional.
/// <code>
/// player.EndTurn();        // the hand goes to the discard pile
/// player.StartTurn();      // energy back, five new cards
/// player.Draw(2);          // reshuffles the discard pile when the draw pile runs out
/// </code>
/// Scripts on it hear <c>OnTurnStarted()</c>, <c>OnTurnEnded()</c>, <c>OnCardDrawn(PlayingCard)</c>, <c>OnCardPlayed(CardPlay)</c> and <c>OnReshuffled()</c>.
/// What a card does goes in its own class (<see cref="CardInfo.Played"/>), or in one of those.
/// </summary>
public sealed class CardPlayer : Component
{
    [JsonIgnore, Accepts(typeof(CardPile))] public Entity? DrawPile { get => Of(ref _draw, DrawPileId); set => (_draw, DrawPileId) = (value, value?.Id); }
    [JsonIgnore, Accepts(typeof(CardHand))] public Entity? Hand { get => Of(ref _hand, HandId); set => (_hand, HandId) = (value, value?.Id); }
    [JsonIgnore, Accepts(typeof(CardPile))] public Entity? DiscardPile { get => Of(ref _discard, DiscardPileId); set => (_discard, DiscardPileId) = (value, value?.Id); }

    /// <summary>Where cards that are used up go. Empty: they burn away.</summary>
    [JsonIgnore, Accepts(typeof(CardPile))] public Entity? ExhaustPile { get => Of(ref _exhaust, ExhaustPileId); set => (_exhaust, ExhaustPileId) = (value, value?.Id); }

    [Hide] public Guid? DrawPileId { get; set; }
    [Hide] public Guid? HandId { get; set; }
    [Hide] public Guid? DiscardPileId { get; set; }
    [Hide] public Guid? ExhaustPileId { get; set; }
    Entity? _draw, _hand, _discard, _exhaust;

    Entity? Of(ref Entity? known, Guid? id) => known is { } k && k.Id == id ? k : known = id is { } i ? Entity?.Scene?.Find(i) : null;

    /// <summary>What playing cards costs. Off: any number may be played.</summary>
    [Header("Turns")] public bool UsesEnergy { get; set; } = true;
    [ShowIf(nameof(UsesEnergy)), Min(0)] public int EnergyEachTurn { get; set; } = 3;

    /// <summary>What is left over is kept for the next turn.</summary>
    [ShowIf(nameof(UsesEnergy))] public bool KeepsEnergy { get; set; }
    [Min(0)] public int CardsEachTurn { get; set; } = 5;

    /// <summary>The hand goes to the discard pile at the end of a turn, but for cards that are Retained.</summary>
    public bool DiscardsHand { get; set; } = true;

    /// <summary>Shuffles the discard pile into the draw pile when that runs out.</summary>
    public bool Reshuffles { get; set; } = true;

    /// <summary>The first turn starts with the game.</summary>
    public bool StartsAtOnce { get; set; } = true;

    /// <summary>Seconds between one card dealt and the next.</summary>
    [Header("Movement")] [Range(0, 1)] public float DealGap { get; set; } = .11f;

    /// <summary>Seconds a played card shows itself before it goes.</summary>
    [Range(0, 3)] public float ShowSeconds { get; set; } = .45f;

    [JsonIgnore, Hide] public int Energy { get; set; }
    [JsonIgnore, Hide] public int Turn { get; private set; }

    /// <summary>It is this player's turn: cards can be played.</summary>
    [JsonIgnore, Hide] public bool IsTurn { get; private set; }

    /// <summary>Cards are still being dealt.</summary>
    [JsonIgnore, Hide] public bool IsDealing => _toDraw > 0;

    [JsonIgnore, Hide] public CardHand? Cards => Hand?.Get<CardHand>();
    [JsonIgnore, Hide] public CardPile? Draws => DrawPile?.Get<CardPile>();
    [JsonIgnore, Hide] public CardPile? Discards => DiscardPile?.Get<CardPile>();

    /// <summary>A card was played, by any player.</summary>
    [field: ThreadStatic] public static event Action<CardPlay>? Played;

    bool _began;
    int _toDraw;
    float _untilDeal;
    readonly List<(PlayingCard Card, float Left, bool Gone)> _showing = [];

    public void StartTurn()
    {
        if (Turn++ == 0) Draws?.BringUp(c => c.Innate);
        Energy = (KeepsEnergy ? Energy : 0) + EnergyEachTurn;
        IsTurn = true;
        Tell("OnTurnStarted");
        Draw(Turn == 1 && Draws is { } d ? Math.Max(CardsEachTurn, d.Cards.Count(c => c.Info.Innate)) : CardsEachTurn);
    }

    public void EndTurn()
    {
        if (!IsTurn) return;
        (IsTurn, _toDraw) = (false, 0);
        if (DiscardsHand && Cards is { } hand) foreach (var card in hand.Cards.ToList()) if (card.Info?.Retained != true) Discard(card);
        Tell("OnTurnEnded");
    }

    /// <summary>Deals cards from the draw pile, one after another.</summary>
    public void Draw(int count = 1) => _toDraw += Math.Max(count, 0);

    public void Discard(PlayingCard card)
    {
        if (Discards is { } pile && pile.Put(card)) return;
        card.Hand?.Release(card);
        card.Burn(.4f);
    }

    /// <summary>Takes a card out of the game.</summary>
    public void Exhaust(PlayingCard card)
    {
        if (ExhaustPile?.Get<CardPile>() is { } pile && pile.Put(card)) return;
        card.Hand?.Release(card);
        card.Burn();
    }

    /// <summary>Whether a card may be played now: it's this player's turn, there's energy for it, and it agrees.</summary>
    public bool CanPlay(PlayingCard card) => IsTurn && card.Info is { } info && (!UsesEnergy || card.Cost <= Energy) && Agrees(info);

    bool Agrees(CardInfo info)
    {
        try { return info.CanPlay(this); }
        catch (Exception e) { Core.Log.Error($"{info.Title}'s CanPlay threw: {e}"); return false; }
    }

    /// <summary>Plays a card from the hand. False: it can't be now, or needs a target.</summary>
    public bool Play(PlayingCard card, CardTarget? target = null, Vector3? point = null)
    {
        if (!CanPlay(card) || card.Entity is null || target is not null && !target.Accepts(card) || target is null && card.Info!.WantsTarget) return false;
        if (UsesEnergy) Energy -= card.Cost;
        var play = new CardPlay(card, target?.Entity, point ?? target?.Entity?.Transform.WorldPosition() ?? card.Entity.Transform.WorldPosition(), this);
        card.Hand?.Release(card);
        Settle(play, target, this);
        if (play.Info.Effects.Count > 0)
        {
            var by = Fighter.Of(Entity) ?? Entity!.Scene!.Active<Fighter>().FirstOrDefault(f => f.Side == FighterSide.Player);
            var on = Fighter.Of(play.Target);
            if (on?.Entity is { } struck && on != by && play.Info.Effects.Any(e => e.Harms)) by?.Lunge(struck.Transform.WorldPosition());
            CardEffect.Run(play.Info.Effects, by, on, Entity!.Scene!, this);
        }
        try { play.Info.Played(play); }
        catch (Exception e) { Core.Log.Error($"{play.Info.Title}'s Played threw: {e}"); }
        Tell("OnCardPlayed", play);
        try { Played?.Invoke(play); } catch (Exception e) { Core.Log.Error($"A script's card handler threw: {e}"); }
        return true;
    }

    /// <summary>What becomes of a card's object once it's played, and telling the target.</summary>
    internal static void Settle(CardPlay play, CardTarget? target, CardPlayer? player)
    {
        var card = play.Card;
        if (target is { CardGoes: CardGoes.StaysHere, Entity: { } home })
        {
            if (home.Get<CardHand>() is { } row) row.Take(card);
            else if (home.Get<CardPile>() is { } pile) pile.Put(card);
            else
            {
                card.MoveUnder(home);
                card.GoTo(target.Center + new Vector3(0, 0, .01f + .01f * home.Children.Count(c => c.Get<PlayingCard>() is not null)), Quaternion.Identity, Vector3.One);
            }
        }
        else if (player is not null)
        {
            card.Flash(.7f);
            player._showing.Add((card, player.ShowSeconds, play.Info.Exhausts));
        }
        else card.Burn(.6f);
        if (play.Target is { } on) ScriptRunner.Send(on, "OnCardPlayed", play);
    }

    void Tell(string what, object? about = null) { if (Entity is { } e) ScriptRunner.Send(e, what, about); }

    internal void Tick(float dt)
    {
        if (!_began) { _began = true; if (StartsAtOnce && Turn == 0) StartTurn(); }
        for (var i = _showing.Count - 1; i >= 0; i--)
        {
            var (card, left, gone) = _showing[i];
            if ((left -= dt) > 0) { _showing[i] = (card, left, gone); continue; }
            _showing.RemoveAt(i);
            if (card.Entity is not { Scene: not null } || card.Hand is not null) continue;      // what it did put it somewhere else
            if (gone) Exhaust(card); else Discard(card);
        }
        _untilDeal -= dt;
        while (_toDraw > 0 && _untilDeal <= 0 && dt > 0)
        {
            _untilDeal = MathF.Max(_untilDeal, -dt) + DealGap;
            _toDraw--;
            if (Draws is not { } pile || Cards is not { } hand) { _toDraw = 0; break; }
            if (pile.Count == 0)
            {
                if (!Reshuffles || Discards is not { Count: > 0 } used) { _toDraw = 0; break; }
                foreach (var copy in used.TakeAll()) pile.Add(copy);
                pile.Shuffle();
                Tell("OnReshuffled");
            }
            if (pile.Draw() is not { } card) { _toDraw = 0; break; }
            if (!hand.Take(card)) { Discard(card); continue; }                                   // no room for it
            Tell("OnCardDrawn", card);
        }
    }
}

public enum CardFlipWhen { Clicked, PointedAt, KeyPressed, GameStarts, EverySoOften, Never }
public enum CardFlipTo { OtherSide, FaceUp, FaceDown }

/// <summary>
/// Turns the card on the same object over when something happens, or all the cards under it one after another (a deal revealed in a wave, a board of pairs).
/// A script does the same with <see cref="Go"/>.
/// </summary>
public sealed class CardFlip : Component
{
    public CardFlipWhen When { get; set; } = CardFlipWhen.Clicked;
    public CardFlipTo To { get; set; } = CardFlipTo.OtherSide;

    /// <summary>A key or button by name: Space, F, Gamepad X.</summary>
    [ShowIf(nameof(When), CardFlipWhen.KeyPressed)] public string Button { get; set; } = "Space";
    [ShowIf(nameof(When), CardFlipWhen.EverySoOften), Min(.1f)] public float Every { get; set; } = 3;
    [Min(0)] public float Delay { get; set; }

    /// <summary>With several cards: seconds from one to the next.</summary>
    [Range(0, 2)] public float Stagger { get; set; } = .08f;

    /// <summary>Clicking or pointing turns only the card under the pointer, not all of them.</summary>
    [ShowIf(nameof(IsPointed))] public bool OnlyThatOne { get; set; } = true;

    /// <summary>Turns them back after this many seconds. 0: they stay.</summary>
    [Min(0)] public float BackAfter { get; set; }
    public bool OnlyOnce { get; set; }

    [JsonIgnore, Hide] public bool IsPointed => When is CardFlipWhen.Clicked or CardFlipWhen.PointedAt;

    readonly List<(PlayingCard Card, float Left)> _back = [];
    bool _began, _done;
    float _clock;
    PlayingCard? _over;

    IEnumerable<PlayingCard> Cards => Entity is null ? [] : Entity.SelfAndDescendants().Where(e => e.IsActiveInHierarchy()).Select(e => e.Get<PlayingCard>()).OfType<PlayingCard>();

    /// <summary>Turns them over now.</summary>
    public void Go() => Go(Cards);

    void Go(IEnumerable<PlayingCard> which)
    {
        if (OnlyOnce && _done) return;
        _done = true;
        var i = 0;
        foreach (var card in which.ToList())
        {
            var up = To switch { CardFlipTo.FaceUp => true, CardFlipTo.FaceDown => false, _ => !card.FaceUp };
            if (card.FaceUp == up || card.IsFlipping) continue;
            var delay = Delay + Stagger * i++;
            card.Show(up, delay);
            if (BackAfter > 0) _back.Add((card, delay + card.FlipSeconds + BackAfter));
        }
    }

    internal void Tick(float dt, PlayingCard? under)
    {
        for (var i = _back.Count - 1; i >= 0; i--)
        {
            var (card, left) = _back[i];
            if ((left -= dt) > 0) { _back[i] = (card, left); continue; }
            _back.RemoveAt(i);
            card.Flip();
        }
        var mine = under is not null && Cards.Contains(under) ? under : null;
        switch (When)
        {
            case CardFlipWhen.Clicked when mine is not null && Input.MousePressed(0):
            case CardFlipWhen.PointedAt when mine is not null && mine != _over:
                Go(OnlyThatOne ? [mine] : Cards);
                break;
            case CardFlipWhen.KeyPressed when !Input.IsTyping && Input.RawPressed(Button.Trim()):
            case CardFlipWhen.GameStarts when !_began:
                Go();
                break;
            case CardFlipWhen.EverySoOften when (_clock += dt) >= MathF.Max(Every, .1f):
                _clock = 0;
                Go();
                break;
        }
        (_began, _over) = (true, mine);
    }
}

static class CardSystem
{
    public static void UpdateAll(Scene scene, float dt)
    {
        var cards = scene.Active<PlayingCard>().Where(c => c.Enabled).ToList();
        var piles = scene.Active<CardPile>().Where(c => c.Enabled).ToList();
        var players = scene.Active<CardPlayer>().Where(c => c.Enabled).ToList();
        var hands = scene.Active<CardHand>().Where(c => c.Enabled).ToList();
        if (cards.Count + piles.Count + players.Count + hands.Count == 0) return;
        CardBattle.UpdateAll(scene, dt);
        foreach (var pile in piles) pile.Tick();
        foreach (var player in players) player.Tick(dt);
        foreach (var hand in hands) hand.Tick(dt, players.FirstOrDefault(p => p.Hand == hand.Entity));
        var flips = scene.Active<CardFlip>().Where(c => c.Enabled).ToList();
        if (flips.Count > 0)
        {
            PlayingCard? under = null;
            if (flips.Any(f => f.IsPointed) && Input.MouseOverGame && !Input.PointerOverUI && Camera.MainIn(scene) is { } camera && !hands.Any(h => h.Hovered is not null && h.Held is not null))
            {
                var ray = camera.ScreenPointToRay(Input.MousePosition);
                under = hands.Select(h => h.ForPlayer ? h.Hovered : null).FirstOrDefault(c => c is not null)
                    ?? cards.Select(c => (Card: c, At: c.HitBy(ray))).Where(c => c.At is not null).OrderBy(c => c.At).Select(c => c.Card).FirstOrDefault();
            }
            foreach (var flip in flips) flip.Tick(dt, under);
        }
        foreach (var card in scene.Active<PlayingCard>().Where(c => c.Enabled).ToList()) card.Tick(dt);
    }
}
