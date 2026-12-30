using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum CardAlign { Left, Middle, Right }

/// <summary>
/// A hand of cards held in a fan, or a row of them on a table (Fan 0). Cards make room for one another, the one pointed at rises out of the fan, and it can be dragged along to put the
/// hand in order, or out to play it. Usually it's under the camera, a little below the middle of the view; +Z is towards the player.
/// <code>
/// hand.Take(pile.Draw());
/// foreach (var card in hand.Cards) …
/// </code>
/// Scripts on it hear <c>OnCardPlayed(CardPlay)</c>, <c>OnCardHovered(PlayingCard)</c> and <c>OnHandChanged()</c>.
/// </summary>
public sealed class CardHand : Component
{
    /// <summary>Degrees from the first card to the last when the hand is full. 0 is a straight row; below 0 it curves the other way.</summary>
    [Header("Fan")] [Range(-120, 120)] public float Fan { get; set; } = 26;

    /// <summary>Metres from one card to the next, while there's room.</summary>
    [Range(.01f, 3)] public float Spacing { get; set; } = .46f;

    /// <summary>The widest it gets: more cards move closer together.</summary>
    [Range(.1f, 20)] public float MostWidth { get; set; } = 3;

    /// <summary>How much the ends drop. 1 follows a circle, 0 keeps the cards level.</summary>
    [Range(0, 3)] public float Arch { get; set; } = 1;

    /// <summary>How much each card turns with the fan. 0 keeps them upright.</summary>
    [Range(0, 2)] public float Turn { get; set; } = 1;
    public CardAlign Align { get; set; } = CardAlign.Middle;

    /// <summary>Metres each card is in front of the last.</summary>
    [Range(0, .2f)] public float Layer { get; set; } = .012f;

    /// <summary>The left card is on top instead of the right one.</summary>
    public bool LeftOnTop { get; set; }

    /// <summary>Degrees all the cards tip back.</summary>
    [Range(-90, 90)] public float TipBack { get; set; }
    [Range(.05f, 5)] public float CardSize { get; set; } = 1;
    public bool FaceUp { get; set; } = true;

    /// <summary>The card pointed at.</summary>
    [Header("Pointed At")] [Range(0, 3)] public float Rise { get; set; } = .32f;
    [Range(0, 2)] public float Forward { get; set; } = .25f;
    [Range(.5f, 3)] public float Grow { get; set; } = 1.25f;
    public bool Straighten { get; set; } = true;

    /// <summary>How far its neighbours move aside, in metres, and how many of them do.</summary>
    [Range(0, 2)] public float PushAside { get; set; } = .2f;
    [Range(1, 10)] public int PushReach { get; set; } = 3;

    /// <summary>Degrees it leans towards the pointer.</summary>
    [Range(0, 45)] public float LeanToPointer { get; set; } = 9;

    /// <summary>The player can point at the cards and play them. Off for another player's hand.</summary>
    [Header("Playing")] public bool ForPlayer { get; set; } = true;
    public bool CanReorder { get; set; } = true;
    public bool CanPlay { get; set; } = true;

    /// <summary>How far above the hand a card must be let go of to be played, in metres.</summary>
    [Range(.1f, 5)] public float PlayAbove { get; set; } = .8f;

    /// <summary>A click picks a card up and the next one puts it down, as well as dragging.</summary>
    public bool ClickToHold { get; set; } = true;

    /// <summary>Arrow keys, number keys and a gamepad choose and play cards too.</summary>
    public bool KeysAndGamepad { get; set; } = true;

    /// <summary>How far a card swings as it is dragged.</summary>
    [Range(0, 3)] public float DragSwing { get; set; } = 1;

    /// <summary>The most cards it holds. 0: any number.</summary>
    [Min(0)] public int MostCards { get; set; } = 10;
    [ColorWheel(alpha: false)] public Vector4 PlayableGlow { get; set; } = new(.35f, .82f, 1, 1);
    [Range(0, 5)] public float GlowStrength { get; set; } = .9f;

    /// <summary>Cards that can't be played now lose their colour.</summary>
    public bool GreyOut { get; set; } = true;

    /// <summary>About how many seconds a card takes to get to its place.</summary>
    [Header("Movement")] [Range(.02f, 2)] public float MoveSeconds { get; set; } = .24f;
    [SoundFile] public string TakeSound { get; set; } = "";
    [SoundFile] public string HoverSound { get; set; } = "";

    [JsonIgnore, Hide] public Action? Changed { get; set; }

    readonly List<PlayingCard> _cards = [];
    [JsonIgnore, Hide] public IReadOnlyList<PlayingCard> Cards => _cards;
    [JsonIgnore, Hide] public int Count => _cards.Count;
    [JsonIgnore, Hide] public bool IsFull => MostCards > 0 && _cards.Count >= MostCards;

    /// <summary>The card pointed at, or chosen with the keys.</summary>
    [JsonIgnore, Hide] public PlayingCard? Hovered { get; private set; }

    /// <summary>The card being dragged or held.</summary>
    [JsonIgnore, Hide] public PlayingCard? Held { get; private set; }

    /// <summary>What the held card is over.</summary>
    [JsonIgnore, Hide] public CardTarget? Aimed { get; private set; }

    bool _found, _sticky, _byKeys, _changed;
    Vector2 _pressedAt, _lastPointer;
    Vector3 _heldAt;
    Entity? _arrow;
    PlayingCard? _pressed;

    // ---------------------------------------------------------------- what is in it

    /// <summary>A card comes into the hand. False: it's full.</summary>
    public bool Take(PlayingCard? card, int at = -1)
    {
        if (card?.Entity is null || Entity is null || card.Hand == this) return false;
        Find();
        if (IsFull) return false;
        card.Hand?.Release(card);
        card.MoveUnder(Entity);
        _cards.Insert(at < 0 || at > _cards.Count ? _cards.Count : at, card);
        card.Hand = this;
        card.Show(FaceUp);
        _changed = true;
        if (TakeSound.Length > 0) Audio.PlayOneShot(TakeSound, card.Entity.Transform.WorldPosition());
        return true;
    }

    /// <summary>A card leaves the hand, staying in the scene where it is.</summary>
    public bool Release(PlayingCard card)
    {
        if (!_cards.Remove(card)) return false;
        card.Hand = null;
        (card.LeanTo, card.Glow, card.Grey) = (default, 0, 0);
        card.MoveUnder(Entity?.Parent is { } p && p.Get<Camera>() is null ? p : null);
        if (Hovered == card) Hovered = null;
        if (_pressed == card) _pressed = null;
        if (Held == card) Drop();
        _changed = true;
        return true;
    }

    /// <summary>Puts the cards in order.</summary>
    public void Sort(Comparison<CardInfo> by)
    {
        var sorted = _cards.OrderBy(c => c.Info, Comparer<CardInfo?>.Create((a, b) => a is null || b is null ? 0 : by(a, b))).ToList();
        _cards.Clear();
        _cards.AddRange(sorted);
        _changed = true;
    }

    void Find()
    {
        if (_found) return;
        _found = true;
        foreach (var child in Entity?.Children ?? []) if (child.Get<PlayingCard>() is { } card && !_cards.Contains(card)) { _cards.Add(card); card.Hand = this; }
    }

    void Drop() { Held = null; (_sticky, _byKeys) = (false, false); Aim(null); }

    void Aim(CardTarget? at)
    {
        if (Aimed == at) return;
        if (Aimed is { } was) { was.AimedBy = null; if (was.Entity is { } e) ScriptRunner.Send(e, "OnCardLeft"); }
        Aimed = at;
        if (at is null) return;
        at.AimedBy = Held;
        if (at.Entity is { } on && Held is not null) ScriptRunner.Send(on, "OnCardOver", Held);
    }

    // ---------------------------------------------------------------- the fan

    /// <summary>Where a card is held, beside the hand: the <paramref name="index"/>th of <paramref name="count"/>, moved along the fan by <paramref name="along"/> metres.</summary>
    public (Vector3 Place, Quaternion Turn) PlaceOf(int index, int count, float along = 0)
    {
        var step = count > 1 ? MathF.Min(Spacing, MostWidth / (count - 1)) : 0;
        var u = Align switch { CardAlign.Left => index * step - MostWidth / 2, CardAlign.Right => MostWidth / 2 - (count - 1 - index) * step, _ => (index - (count - 1) / 2f) * step } + along;
        var angle = Fan * MathF.PI / 180;
        Vector3 place;
        var turn = 0f;
        if (MathF.Abs(angle) < .001f) place = new(u, 0, 0);
        else
        {
            var radius = MostWidth / angle;
            turn = u / radius;
            place = new(radius * MathF.Sin(turn), radius * (MathF.Cos(turn) - 1) * Arch, 0);
        }
        place.Z = (LeftOnTop ? count - 1 - index : index) * Layer;
        return (place, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -turn * Turn) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -TipBack * MathF.PI / 180));
    }

    /// <summary>Puts the cards under this object in their places at once (the editor does, so that the fan shows while it's being set up).</summary>
    public void ArrangeNow()
    {
        var cards = (Entity?.Children ?? []).Where(c => c.Get<PlayingCard>() is not null).ToList();
        for (var i = 0; i < cards.Count; i++)
        {
            var (place, turn) = PlaceOf(i, cards.Count);
            var (t, angles) = (cards[i].Transform, Transform.ToEulerDegrees(turn));
            if (t.Position != place) t.Position = place;
            if (t.Rotation != angles) t.Rotation = angles;
            if (t.Scale != new Vector3(CardSize)) t.Scale = new(CardSize);
        }
    }

    (Vector3 Place, Quaternion Turn, float Size) Lifted(int index, int count)
    {
        var (place, turn) = PlaceOf(index, count);
        // It rises from the fan's top line, so that a card at the end of the fan comes up as far as the middle one.
        return (new(place.X, (Straighten ? 0 : place.Y) + Rise, place.Z + Forward), Straighten ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -TipBack * MathF.PI / 180) : turn, CardSize * Grow);
    }

    /// <summary>The card under a pointer's ray: judged by where the cards rest, not by where they have moved, so that nothing flickers as they make room.</summary>
    PlayingCard? CardAt(Ray ray)
    {
        if (Entity is null) return null;
        var hand = Entity.Transform.WorldMatrix();
        for (var i = 0; i < _cards.Count; i++)
        {
            var k = LeftOnTop ? i : _cards.Count - 1 - i;
            var (place, turn) = PlaceOf(k, _cards.Count);
            if (Hit(_cards[k], place, turn, CardSize)) return _cards[k];
        }
        if (Hovered is { } up && _cards.IndexOf(up) is var at and >= 0)
        {
            var (place, turn, size) = Lifted(at, _cards.Count);
            if (Hit(up, place, turn, size)) return up;
        }
        return null;

        bool Hit(PlayingCard card, Vector3 place, Quaternion turn, float size) =>
            PlayingCard.HitBy(ray, Matrix4x4.CreateScale(size) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(place) * hand, card.Size / 2) is not null;
    }

    Vector3? OnPlane(Ray ray, float z)
    {
        if (!Matrix4x4.Invert(Entity!.Transform.WorldMatrix(), out var back)) return null;
        Vector3 from = Vector3.Transform(ray.Origin, back), way = Vector3.TransformNormal(ray.Direction, back);
        if (MathF.Abs(way.Z) < 1e-6f || (z - from.Z) / way.Z is not (var t and > 0)) return null;
        return from + way * t;
    }

    // ---------------------------------------------------------------- each frame

    internal void Tick(float dt, CardPlayer? player)
    {
        Find();
        for (var i = _cards.Count - 1; i >= 0; i--)
            if (_cards[i].Entity is not { Scene: not null } e || ScriptRunner.IsGoing(e)) { if (Held == _cards[i]) Drop(); if (Hovered == _cards[i]) Hovered = null; _cards.RemoveAt(i); _changed = true; }
        if (_changed)
        {
            _changed = false;
            try { Changed?.Invoke(); } catch (Exception e) { Core.Log.Error($"A script's hand handler threw: {e}"); }
            ScriptRunner.Send(Entity!, "OnHandChanged");
        }
        if (dt <= 0) return;
        if (ForPlayer && Entity?.Scene is { } scene && Camera.MainIn(scene) is { } camera) Point(scene, camera, player);
        else { Hovered = null; if (Held is not null) Drop(); }
        Arrange(player);
    }

    bool Ready(PlayingCard card, CardPlayer? player) => CanPlay && card.Info is not null && (player is null || player.CanPlay(card));

    void Point(Scene scene, Camera camera, CardPlayer? player)
    {
        var pointer = Input.MousePosition;
        var ray = camera.ScreenPointToRay(pointer);
        var moved = pointer != _lastPointer;
        _lastPointer = pointer;
        if (moved && !(_byKeys && Held is not null)) _byKeys = false;
        var before = Hovered;

        if (KeysAndGamepad && !Input.IsTyping && !UINavigation.IsActive(scene) && Keys(scene, player)) { Hello(before); return; }
        if (_byKeys) { if (Hovered is { } kept && !_cards.Contains(kept)) Hovered = null; Hello(before); return; }

        var usable = Input.MouseOverGame && !Input.PointerOverUI;
        if (Held is null)
        {
            if (_pressed is null) Hovered = usable ? CardAt(ray) : null;
            Hello(before);
            if (usable && Input.MousePressed(0) && Hovered is { } under) (_pressed, _pressedAt) = (under, pointer);
            if (_pressed is null) return;
            var far = Vector2.Distance(pointer, _pressedAt) > MathF.Max(6, Screen.Height * .012f);
            var click = Input.MouseReleased(0) && !far && ClickToHold && Ready(_pressed, player);
            if (far && Input.MouseDown(0) && (CanReorder || Ready(_pressed, player)) || click) (Held, _sticky, _pressed, _heldAt) = (_pressed, click, null, _pressed.Entity!.Transform.Position);
            else if (!Input.MouseDown(0)) _pressed = null;
            if (Held is null) return;
        }

        Hovered = Held;
        if (Input.MousePressed(1) || Input.Pressed(Key.Escape)) { Drop(); return; }
        var ready = Ready(Held, player);
        var needs = Held.Info?.NeedsTarget == true;
        if (OnPlane(ray, Forward + .02f) is { } at)
        {
            var above = at.Y > PlayAbove;
            Aim(ready && above ? CardTarget.Under(scene, ray, Held) : null);
            if (!above && CanReorder) Reorder(at.X);
            // One that needs a target waits above the hand while an arrow points; any other follows the pointer.
            _heldAt = ready && needs && above ? new(0, PlayAbove, Forward) : at;
            var world = Aimed?.Entity is { } on ? on.Transform.WorldPosition() : ray.At(MathF.Max(1, Vector3.Distance(ray.Origin, Entity!.Transform.WorldPosition()) * 1.6f));
            Arrow(scene, ready && needs && above, Held, world);
            if (_sticky ? Input.MousePressed(0) : Input.MouseReleased(0))
            {
                var (card, target) = (Held, Aimed);
                var play = usable && ready && above && (target is not null || !needs);
                Drop();
                if (play) Play(card, target, target?.Entity?.Transform.WorldPosition() ?? ray.At(3), player);
            }
        }
        if (Held is null) Arrow(scene, false, null, default);
    }

    void Hello(PlayingCard? before)
    {
        if (Hovered is null || Hovered == before) return;
        if (HoverSound.Length > 0) Audio.PlayOneShot(HoverSound, Hovered.Entity?.Transform.WorldPosition());
        ScriptRunner.Send(Entity!, "OnCardHovered", Hovered);
    }

    void Reorder(float x)
    {
        var from = _cards.IndexOf(Held!);
        var (to, best) = (from, float.MaxValue);
        for (var i = 0; i < _cards.Count; i++)
            if (MathF.Abs(PlaceOf(i, _cards.Count).Place.X - x) is var off && off < best - .001f) (to, best) = (i, off);
        if (to == from) return;
        _cards.RemoveAt(from);
        _cards.Insert(to, Held!);
        _changed = true;
    }

    /// <summary>Choosing with keys: left and right, then a button, then left and right among the targets. True: the keys have the hand.</summary>
    bool Keys(Scene scene, CardPlayer? player)
    {
        int way = (Input.Pressed(Key.Right) || Input.RawPressed("Gamepad DPad Right") ? 1 : 0) - (Input.Pressed(Key.Left) || Input.RawPressed("Gamepad DPad Left") ? 1 : 0);
        var ok = Input.Pressed(Key.Enter) || Input.RawPressed("Gamepad A");
        var no = Input.Pressed(Key.Escape) || Input.RawPressed("Gamepad B");
        var number = -1;
        for (var i = 0; i < 10; i++) if (Input.Pressed(Key.Number0 + i)) number = i == 0 ? 9 : i - 1;
        if (Held is not null && !_byKeys || _cards.Count == 0) return false;

        if (Held is { } held)
        {
            var all = CardTarget.For(scene, held);
            if (no || all.Count == 0 && held.Info?.NeedsTarget == true || !Ready(held, player)) { Drop(); (Hovered, _byKeys) = (held, true); Arrow(scene, false, null, default); return true; }
            if (way != 0 && all.Count > 0) Aim(all[((Math.Max(all.IndexOf(Aimed!), 0) + way) % all.Count + all.Count) % all.Count]);
            _heldAt = new(0, PlayAbove, Forward);
            Arrow(scene, Aimed is not null, held, Aimed?.Entity?.Transform.WorldPosition() ?? default);
            if (!ok) return true;
            var target = Aimed;
            Drop();
            Arrow(scene, false, null, default);
            Play(held, target, target?.Entity?.Transform.WorldPosition() ?? held.Entity!.Transform.WorldPosition(), player);
            return true;
        }
        if (number >= 0 && number < _cards.Count) { (Hovered, _byKeys, ok) = (_cards[number], true, Hovered == _cards[number]); }
        else if (way != 0)
        {
            var at = Hovered is { } h ? _cards.IndexOf(h) : -1;
            (Hovered, _byKeys) = (_cards[at < 0 ? way > 0 ? 0 : _cards.Count - 1 : (at + way + _cards.Count) % _cards.Count], true);
        }
        if (!_byKeys) return false;
        if (no) { (Hovered, _byKeys) = (null, false); return true; }
        if (ok && Hovered is { } chosen && _cards.Contains(chosen) && Ready(chosen, player))
        {
            (Held, _heldAt) = (chosen, new(0, PlayAbove, Forward));
            Aim(CardTarget.For(scene, chosen).FirstOrDefault(t => chosen.Info!.NeedsTarget));
        }
        return true;
    }

    /// <summary>Plays a card as if it were let go of over <paramref name="target"/>.</summary>
    void Play(PlayingCard card, CardTarget? target, Vector3 point, CardPlayer? player)
    {
        if (player is not null) { player.Play(card, target, point); return; }
        var play = new CardPlay(card, target?.Entity, point, null);
        Release(card);
        CardPlayer.Settle(play, target, null);
        ScriptRunner.Send(Entity!, "OnCardPlayed", play);
    }

    void Arrange(CardPlayer? player)
    {
        var out1 = Held is not null && _heldAt.Y > PlayAbove - .001f ? _cards.IndexOf(Held) : -1;      // it has left the fan: the others close up
        var count = _cards.Count - (out1 >= 0 ? 1 : 0);
        var hot = Hovered is { } hh && Held is null ? _cards.IndexOf(hh) : -1;
        for (var i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            var strong = ForPlayer && player is not null && player.IsTurn;
            var ready = Ready(card, player);
            card.GlowColor = PlayableGlow;
            card.Glow = strong && ready ? GlowStrength * (card == Hovered ? 1.8f : 1) : 0;
            card.Grey = GreyOut && strong && !ready ? .75f : 0;
            card.LeanTo = default;
            if (card == Held)
            {
                var gap = _heldAt - card.Entity!.Transform.Position;
                card.LeanTo = Vector2.Clamp(new Vector2(gap.X, -gap.Y) * 70 * DragSwing, new(-40), new(40));
                card.GoTo(_heldAt, Quaternion.Identity, new(CardSize * MathF.Max(1, Grow * .9f)), .07f);
                continue;
            }
            if (i == hot)
            {
                var (place, turn, size) = Lifted(i, _cards.Count);
                if (!_byKeys && LeanToPointer > 0 && Camera.MainIn(Entity!.Scene!) is { } camera && OnPlane(camera.ScreenPointToRay(Input.MousePosition), place.Z) is { } p)
                {
                    var off = new Vector2(p.X - place.X, p.Y - place.Y) / (card.Size * size / 2);
                    card.LeanTo = Vector2.Clamp(new(off.X, -off.Y), new(-1), new(1)) * LeanToPointer;
                }
                card.GoTo(place, turn, new(size), MoveSeconds * .6f);
                continue;
            }
            var k = out1 >= 0 && i > out1 ? i - 1 : i;
            var aside = hot >= 0 ? MathF.Sign(i - hot) * PushAside * MathF.Max(0, 1 - (Math.Abs(i - hot) - 1f) / Math.Max(PushReach, 1)) : 0;
            var (rest, way) = PlaceOf(k, count, aside);
            card.GoTo(rest, way, new(CardSize), MoveSeconds);
        }
    }

    void Arrow(Scene scene, bool on, PlayingCard? card, Vector3 to)
    {
        if (!on || card?.Entity is not { } from) { if (_arrow is not null) _arrow.Active = false; return; }
        if (_arrow is not { Scene: not null }) { _arrow = scene.Create("Card Arrow"); _arrow.Add(new LineRenderer { LocalSpace = false, Smooth = false }); }
        _arrow.Active = true;
        var line = _arrow.Get<LineRenderer>()!;
        var a = from.Transform.WorldPosition() + Entity!.Transform.Up() * card.Size.Y * .5f;
        var over = (a + to) / 2 + Entity.Transform.Up() * Vector3.Distance(a, to) * .35f;
        var points = new Vector3[25];
        for (var i = 0; i < points.Length; i++) { var t = i / (points.Length - 1f); points[i] = Vector3.Lerp(Vector3.Lerp(a, over, t), Vector3.Lerp(over, to, t), t); }
        line.SetPoints(points);
        line.Color = Aimed is not null ? new(1, .35f, .22f, 1) : new(.85f, .85f, .9f, .8f);
        line.Width = .07f;
    }
}
