using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum FighterSide { Player, Foe }
public enum MoveOrder { OneAfterAnother, AtRandom }

/// <summary>Something a foe can do on its turn.</summary>
[Serializable]
public sealed class CardMove
{
    public string Title = "Strike";
    public List<CardEffect> Effects = [];

    /// <summary>At random: how often it comes up beside the others.</summary>
    [Min(0)] public float Chance = 1;

    /// <summary>At random: the most times running. 0: any number.</summary>
    [Min(0)] public int MostRunning = 2;

    /// <summary>Only once its health is down to this share of the whole. 1: always.</summary>
    [Range(0, 1)] public float BelowHealth = 1;

    /// <summary>What it opens with: later turns choose from the rest.</summary>
    public bool Opens;

    /// <summary>The player sees only that something is coming.</summary>
    public bool Hidden;

    public override string ToString() => Title;
}

/// <summary>
/// Someone in a card battle, the player or a foe: with a <see cref="Health"/> beside it, and guard, statuses and (for a foe) moves of its own. A <see cref="CardBattle"/> runs the turns, and
/// <see cref="UIFighters"/> shows it all over their heads, with what each foe is about to do.
/// <code>
/// foe.Give(poison, 3);
/// foe.Hurt(player.DamageTo(foe, 6), player);
/// </code>
/// Scripts on it hear <c>OnGuarded()</c>, <c>OnStatusChanged(CardStatus)</c>, <c>OnFighterTurn()</c> and <c>OnMove(CardMove)</c>, besides what Health tells them.
/// </summary>
public sealed class Fighter : Component
{
    public FighterSide Side { get; set; } = FighterSide.Foe;

    /// <summary>Its name. Empty: the object's.</summary>
    public string Title { get; set; } = "";
    public List<StatusCount> StartsWith { get; set; } = [];

    /// <summary>Its guard is still there on its next turn.</summary>
    public bool KeepsGuard { get; set; }

    /// <summary>How far above its middle its name and health are shown, in metres.</summary>
    public float LabelHeight { get; set; } = 1.2f;

    /// <summary>It moves towards what it hits, and shakes when it is hit.</summary>
    public bool MovesWhenHit { get; set; } = true;

    [ShowIf(nameof(Side), FighterSide.Foe), Header("Moves")] public MoveOrder Order { get; set; } = MoveOrder.AtRandom;
    [ShowIf(nameof(Side), FighterSide.Foe)] public List<CardMove> Moves { get; set; } = [];

    [JsonIgnore, Hide] public int Guard { get; private set; }

    /// <summary>What it will do on its next turn, for all to see.</summary>
    [JsonIgnore, Hide] public CardMove? Next { get; set; }
    [JsonIgnore, Hide] public Health? Health => Entity?.Get<Health>();
    [JsonIgnore, Hide] public bool IsGone => Entity is not { Scene: not null } e || !e.IsActiveInHierarchy() || Health is { } h && (h.IsGone || h.Current <= 0);
    [JsonIgnore, Hide] public string Name => Title.Length > 0 ? Title : Entity?.Name ?? "";
    [JsonIgnore, Hide] public IReadOnlyList<StatusCount> Statuses { get { Ready(); return _statuses; } }

    readonly List<StatusCount> _statuses = [];
    readonly HashSet<CardStatus> _fresh = [];
    bool _ready, _acting;
    CardMove? _last;
    int _running, _at = -1;
    Vector3 _offset, _lunge;
    float _lunged = 1, _shake;

    void Ready()
    {
        if (_ready || GameSession.Current is null) return;
        _ready = true;
        foreach (var some in StartsWith) if (some?.Status is { } status) Give(status, some.Count);
    }

    /// <summary>The fighter an object is, or belongs to.</summary>
    public static Fighter? Of(Entity? on)
    {
        for (var at = on; at is not null; at = at.Parent) if (at.Get<Fighter>() is { Enabled: true } fighter) return fighter;
        return null;
    }

    public int Has(CardStatus status) => Statuses.FirstOrDefault(s => s.Status == status)?.Count ?? 0;
    public int Has(string status) => Statuses.FirstOrDefault(s => s.Status!.Title.Equals(status, StringComparison.OrdinalIgnoreCase) || s.Status.Name.Equals(status, StringComparison.OrdinalIgnoreCase))?.Count ?? 0;

    /// <summary>Gives it some of a status, or takes some with a number below 0.</summary>
    public void Give(CardStatus status, int count = 1)
    {
        Ready();
        var known = _statuses.Find(s => s.Status == status);
        var (from, to) = (known?.Count ?? 0, Math.Clamp((known?.Count ?? 0) + count, 0, 9999));
        if (from == to) return;
        if (known is null) _statuses.Add(new() { Status = status, Count = to });
        else if (to == 0) _statuses.Remove(known);
        else known.Count = to;
        // A foe's own gift to itself would wear off as the turn it was given in ends, before it did anything.
        if (_acting && Side == FighterSide.Foe && count > 0) _fresh.Add(status);
        Ask(status, () => status.Changed(this, from, to));
        if (Entity is { } e) ScriptRunner.Send(e, "OnStatusChanged", status);
    }

    static void Ask(CardStatus status, Action what)
    {
        try { what(); }
        catch (Exception e) { Core.Log.Error($"The status {status.Title} threw: {e}"); }
    }

    /// <summary>What a blow of <paramref name="amount"/> comes to once both sides' statuses have had their say.</summary>
    public int DamageTo(Fighter? to, int amount)
    {
        float damage = amount + Statuses.Sum(s => s.Status!.DamageDealt * s.Count);
        foreach (var s in Statuses) damage *= s.Status!.DealtTimes;
        if (to is not null)
        {
            damage += to.Statuses.Sum(s => s.Status!.DamageTaken * s.Count);
            foreach (var s in to.Statuses) damage *= s.Status!.TakenTimes;
        }
        return Math.Max(0, (int)MathF.Floor(damage + 1e-3f));
    }

    /// <summary>What <paramref name="amount"/> of guard comes to with its statuses.</summary>
    public int GuardFrom(int amount)
    {
        float guard = amount + Statuses.Sum(s => s.Status!.GuardGained * s.Count);
        foreach (var s in Statuses) guard *= s.Status!.GuardTimes;
        return Math.Max(0, (int)MathF.Floor(guard + 1e-3f));
    }

    public void AddGuard(int amount)
    {
        if (amount == 0) return;
        Guard = Math.Clamp(Guard + amount, 0, 9999);
        if (Entity is { } e) ScriptRunner.Send(e, "OnGuarded");
    }

    /// <summary>A blow: guard takes what it can, health the rest. Returns what health lost.</summary>
    public int Hurt(int amount, Fighter? by = null)
    {
        if (amount <= 0 || IsGone) return 0;
        var kept = Math.Min(Guard, amount);
        Guard -= kept;
        _shake = kept == amount ? .15f : .35f;
        LoseHealth(amount - kept, by);
        var back = Statuses.Sum(s => s.Status!.HurtsBack * s.Count);
        if (back > 0 && by is { IsGone: false } && by != this)
        {
            var saved = Math.Min(by.Guard, back);
            by.Guard -= saved;
            by.LoseHealth(back - saved, this);
        }
        return amount - kept;
    }

    /// <summary>Health goes, whatever its guard.</summary>
    public void LoseHealth(int amount, Fighter? by = null) { if (amount > 0) Health?.Hurt(amount, by?.Entity); }

    // ---------------------------------------------------------------- turns (called by the battle)

    /// <summary>False: a status makes it miss the turn.</summary>
    internal bool BeginTurn(CardPlayer? player = null)
    {
        Ready();
        _acting = true;
        if (!KeepsGuard) Guard = 0;
        var goes = true;
        foreach (var some in _statuses.ToList())
        {
            var (status, count) = (some.Status!, some.Count);
            LoseHealth(status.HurtsEachTurn * count);
            if (IsGone) return false;
            Health?.Heal(status.HealsEachTurn * count);
            AddGuard(status.GuardEachTurn * count);
            if (player is not null) { player.Energy = Math.Max(0, player.Energy + status.EnergyEachTurn * count); player.Draw(status.DrawsEachTurn * count); }
            goes &= !status.SkipsTurn;
            Ask(status, () => status.TurnStarted(this, count));
        }
        if (Entity is { } e) ScriptRunner.Send(e, "OnFighterTurn");
        return goes && !IsGone;
    }

    internal void EndTurn()
    {
        foreach (var some in _statuses.ToList())
            if (!_fresh.Contains(some.Status!) && some.Status!.Wears is var wears && wears != StatusWears.Never) Give(some.Status!, wears == StatusWears.AllEachTurn ? -some.Count : -1);
        _fresh.Clear();
        _acting = false;
    }

    /// <summary>Chooses what it does on its next turn.</summary>
    public void ChooseNext(RandomStream luck)
    {
        var share = Health?.Share ?? 1;
        var can = Moves.Where(m => m is not null && share <= m.BelowHealth).ToList();
        if (_last is null && _at < 0 && can.Find(m => m.Opens) is { } opening) { Settle(opening); return; }
        if (can.Any(m => !m.Opens)) can.RemoveAll(m => m.Opens);
        if (can.Count == 0) { Next = null; return; }
        if (Order == MoveOrder.OneAfterAnother)
        {
            for (var i = 1; i <= Moves.Count; i++)
                if (can.Contains(Moves[(_at + i + Moves.Count) % Moves.Count])) { Settle(Moves[(_at + i + Moves.Count) % Moves.Count]); return; }
            return;
        }
        var fresh = can.Where(m => m != _last || m.MostRunning <= 0 || _running < m.MostRunning).ToList();
        if (fresh.Count > 0) can = fresh;
        var at = luck.Value() * can.Sum(m => MathF.Max(0, m.Chance));
        Settle(can.FirstOrDefault(m => (at -= MathF.Max(0, m.Chance)) < 0) ?? can[^1]);

        void Settle(CardMove move) { _running = move == _last ? _running + 1 : 1; (Next, _last, _at) = (move, move, Moves.IndexOf(move)); }
    }

    /// <summary>Does what it said it would.</summary>
    internal void Act(Fighter? target)
    {
        if (Next is not { } move || Entity is not { Scene: { } scene } entity) return;
        if (move.Effects.Any(e => e.Harms) && target?.Entity is { } at) Lunge(at.Transform.WorldPosition());
        CardEffect.Run(move.Effects, this, target, scene);
        ScriptRunner.Send(entity, "OnMove", move);
    }

    internal void Lunge(Vector3 to)
    {
        var way = to - Entity!.Transform.WorldPosition();
        if (!MovesWhenHit || way.LengthSquared() < .01f) return;
        (_lunge, _lunged) = (Vector3.Normalize(way) * MathF.Min(.5f, way.Length() * .3f), 0);
    }

    internal void Tick(float dt)
    {
        Ready();
        if (Entity is not { } entity || !MovesWhenHit && _offset == default) return;
        _lunged = MathF.Min(1, _lunged + dt / .35f);
        _shake = MathF.Max(0, _shake - dt);
        var want = _lunge * MathF.Sin(MathF.PI * MathF.Sqrt(_lunged)) + new Vector3(MathF.Sin(_shake * 70) * _shake * .35f, 0, 0);
        // Only what it adds changes, so whatever else moves the object still does.
        entity.Transform.Position += want - _offset;
        _offset = want;
    }
}

public enum BattleState { NotStarted, PlayersTurn, FoesTurn, Won, Lost }

/// <summary>
/// Runs a card battle between a <see cref="CardPlayer"/> and the foes in the scene: the player's turn, then each foe does what it showed it would, then the player's again, until one side is gone.
/// Scripts on it hear <c>OnFoesTurn()</c>, <c>OnBattleWon()</c> and <c>OnBattleLost()</c>. A Fighter for the player (Side: Player) has the health they lose.
/// </summary>
public sealed class CardBattle : Component
{
    /// <summary>Empty: the scene's.</summary>
    [JsonIgnore, Accepts(typeof(CardPlayer))] public Entity? Player { get => PlayerId is { } id ? Entity?.Scene?.Find(id) : null; set => PlayerId = value?.Id; }
    [Hide] public Guid? PlayerId { get; set; }

    /// <summary>A button that ends the turn, and a key that does (E, Gamepad Y). Empty: none.</summary>
    [JsonIgnore, Accepts(typeof(UIButton))] public Entity? EndTurnButton { get => EndTurnButtonId is { } id ? Entity?.Scene?.Find(id) : null; set => EndTurnButtonId = value?.Id; }
    [Hide] public Guid? EndTurnButtonId { get; set; }
    public string EndTurnKey { get; set; } = "E";

    /// <summary>Seconds each foe takes.</summary>
    [Range(0, 5)] public float FoeSeconds { get; set; } = .8f;

    /// <summary>0: different every time. Any other number: the foes choose the same moves each time.</summary>
    [Min(0)] public int Seed { get; set; }

    /// <summary>The player's health goes on from one battle to the next under this name, and into saved games. Empty: it starts afresh.</summary>
    public string KeepHealthAs { get; set; } = "";

    /// <summary>Cards in the hand show what they come to now, with statuses counted.</summary>
    public bool ShowRealNumbers { get; set; } = true;

    [JsonIgnore, Hide] public BattleState State { get; private set; }
    [JsonIgnore, Hide] public bool IsOver => State is BattleState.Won or BattleState.Lost;
    [JsonIgnore, Hide] public CardPlayer? Cards => (Player ?? Entity)?.Get<CardPlayer>() ?? Entity?.Scene?.Active<CardPlayer>().FirstOrDefault();
    [JsonIgnore, Hide] public Fighter? Hero => Entity?.Scene?.Active<Fighter>().FirstOrDefault(f => f.Side == FighterSide.Player);
    [JsonIgnore, Hide] public IReadOnlyList<Fighter> Foes => Entity?.Scene is { } scene ? [.. scene.Active<Fighter>().Where(f => f is { Side: FighterSide.Foe, IsGone: false })] : [];

    internal RandomStream Luck => _luck ??= new((ulong)(Seed != 0 ? Seed : Random.Shared.Next(1, int.MaxValue)));
    RandomStream? _luck;
    readonly Queue<Fighter> _toGo = new();
    int _turn;
    float _wait;
    bool _hadFoes;

    string Kept => $"health {KeepHealthAs.Trim()}";

    /// <summary>The health kept under a name between battles, for a rest or a trap on the way. Null: none has been kept yet.</summary>
    public static float? KeptHealth(string name) => Dialogue.Variables.Has($"health {name.Trim()}") ? (float)Dialogue.Variables.GetNumber($"health {name.Trim()}") : null;
    public static void KeepHealth(string name, float health) => Dialogue.Variables.Set($"health {name.Trim()}", (double)MathF.Max(1, health));

    internal void Tick(float dt)
    {
        if (IsOver || dt <= 0 || Cards is not { } cards) return;
        var hero = Hero;
        if (State == BattleState.NotStarted)
        {
            State = BattleState.PlayersTurn;
            if (KeepHealthAs.Trim().Length > 0 && hero?.Health is { } health && Dialogue.Variables.Has(Kept)) health.Current = Math.Clamp((float)Dialogue.Variables.GetNumber(Kept), 1, health.Most);
        }
        var foes = Foes;
        _hadFoes |= foes.Count > 0;
        // (Foes that come later in the battle show what they will do too.)
        foreach (var foe in foes) if (foe.Next is null && State == BattleState.PlayersTurn) foe.ChooseNext(Luck);
        if (hero is { IsGone: true }) { End(BattleState.Lost, cards, hero); return; }
        if (_hadFoes && foes.Count == 0) { End(BattleState.Won, cards, hero); return; }
        if (State == BattleState.PlayersTurn)
        {
            if (cards.Turn == 0) return;
            if (cards.Turn != _turn)
            {
                _turn = cards.Turn;
                if (hero?.BeginTurn(cards) == false) { cards.EndTurn(); return; }
            }
            var button = EndTurnButton?.Get<UIButton>();
            if (button is not null) button.Interactable = cards.IsTurn && !cards.IsDealing;
            if (cards.IsTurn && !cards.IsDealing && (button?.Clicked == true || EndTurnKey.Trim().Length > 0 && !Input.IsTyping && Input.RawPressed(EndTurnKey.Trim()))) cards.EndTurn();
            if (ShowRealNumbers) Show(cards, hero, foes);
            if (cards.IsTurn) return;
            hero?.EndTurn();
            State = BattleState.FoesTurn;
            foreach (var foe in foes) _toGo.Enqueue(foe);
            _wait = FoeSeconds;
            Tell("OnFoesTurn");
            return;
        }
        if ((_wait -= dt) > 0) return;
        _wait = FoeSeconds;
        while (_toGo.TryDequeue(out var next))
        {
            if (next.IsGone) continue;
            if (next.BeginTurn()) next.Act(hero);
            next.EndTurn();
            return;
        }
        foreach (var foe in foes) foe.ChooseNext(Luck);
        State = BattleState.PlayersTurn;
        cards.StartTurn();
    }

    /// <summary>A card says "deal 9" when strength makes its 6 a 9, and what it does to the foe it is held over.</summary>
    static void Show(CardPlayer cards, Fighter? hero, IReadOnlyList<Fighter> foes)
    {
        if (hero is null) return;
        foreach (var card in cards.Cards?.Cards ?? [])
        {
            if (card.Info is not { Effects.Count: > 0 } info || card.Copy is not { } copy) continue;
            var target = Fighter.Of(card.Hand?.Held == card ? card.Hand?.Aimed?.Entity : null) ?? (foes.Count == 1 ? foes[0] : null);
            foreach (var (effect, word) in info.Words())
            {
                if (effect.Does is not (EffectDoes.Damage or EffectDoes.Guard)) continue;
                var now = effect.Does == EffectDoes.Damage ? hero.DamageTo(target, effect.Amount) : hero.GuardFrom(effect.Amount);
                var text = now.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (now == effect.Amount) copy.Values.Remove(word); else copy.Values[word] = now > effect.Amount ? $"<color=#1c7a2e>{text}</color>" : $"<color=#a8241c>{text}</color>";
            }
        }
    }

    void End(BattleState how, CardPlayer cards, Fighter? hero)
    {
        State = how;
        _toGo.Clear();
        if (KeepHealthAs.Trim().Length > 0 && hero?.Health is { } health)
        {
            if (how == BattleState.Won) Dialogue.Variables.Set(Kept, (double)health.Current);
            else Dialogue.Variables.Set(Kept, (double)health.Most);
        }
        cards.EndTurn();
        if (EndTurnButton?.Get<UIButton>() is { } button) button.Interactable = false;
        Tell(how == BattleState.Won ? "OnBattleWon" : "OnBattleLost");
    }

    void Tell(string what) { if (Entity is { } e) ScriptRunner.Send(e, what); }

    internal static void UpdateAll(Scene scene, float dt)
    {
        foreach (var fighter in scene.Active<Fighter>().Where(f => f.Enabled).ToList()) fighter.Tick(dt);
        foreach (var battle in scene.Active<CardBattle>().Where(b => b.Enabled).ToList()) battle.Tick(dt);
    }
}
