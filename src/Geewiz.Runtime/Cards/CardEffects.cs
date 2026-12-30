using System.Globalization;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What a card or a foe's move can do without a script.</summary>
public enum EffectDoes
{
    Damage, Guard, Heal,
    /// <summary>Health that guard doesn't save.</summary>
    LoseHealth,
    GiveStatus, RemoveStatus,
    Draw, Energy,
    /// <summary>Copies of a card go to the player's discard pile.</summary>
    AddCard,
    /// <summary>Cards in the hand become their better versions, until the battle ends.</summary>
    UpgradeHand,
}

public enum EffectOn
{
    /// <summary>Damage and harmful statuses: the other side. Guard, healing and helpful statuses: whoever does it.</summary>
    TheUsual,
    Target, Self, AllFoes, RandomFoe, Everyone,
}

/// <summary>One thing a card or a move does: deal 6 damage twice, give 2 Weak to everyone.</summary>
[Serializable]
public sealed class CardEffect
{
    public EffectDoes Does;
    [Min(0)] public int Amount = 6;

    /// <summary>That many times over.</summary>
    [ShowIf(nameof(Does), EffectDoes.Damage), Min(1)] public int Times = 1;
    public EffectOn On;
    [ShowIf(nameof(IsStatus))] public CardStatus? Status;
    [ShowIf(nameof(Does), EffectDoes.AddCard)] public CardInfo? Card;

    public override string ToString() => $"{(IsStatus ? Status?.Title ?? "Status" : Does)} {Amount}{(Times > 1 && Does == EffectDoes.Damage ? $"×{Times}" : "")}";

    [JsonIgnore, Hide] public bool IsStatus => Does is EffectDoes.GiveStatus or EffectDoes.RemoveStatus;
    internal bool Harms => Does is EffectDoes.Damage or EffectDoes.LoseHealth || Does == EffectDoes.GiveStatus && Status is { Good: false } || Does == EffectDoes.RemoveStatus && Status is { Good: true };

    /// <summary>A card with it has to be aimed at someone.</summary>
    internal bool Aims => On == EffectOn.Target || On == EffectOn.TheUsual && Harms;

    /// <summary>What a card's text calls its number: {Damage}, {Guard}, {Weak}.</summary>
    internal string Word => IsStatus ? (Status?.Title ?? "Status").Replace(" ", "") : Does.ToString();

    /// <summary>It in words, for a card with no text of its own. <paramref name="amount"/> is what it comes to now.</summary>
    public string Say(string? amount = null)
    {
        var n = $"<b>{amount ?? Amount.ToString(CultureInfo.InvariantCulture)}</b>";
        var to = On switch { EffectOn.AllFoes => " to every foe", EffectOn.RandomFoe => " to a random foe", EffectOn.Everyone => " to everyone", EffectOn.Self => " to yourself", _ => "" };
        var status = Status?.Title ?? "status";
        return Does switch
        {
            EffectDoes.Damage => $"Deal {n} damage{to}{(Times > 1 ? $" <b>{Times}</b> times" : "")}.",
            EffectDoes.LoseHealth => On == EffectOn.Self ? $"Lose {n} health." : $"Take {n} health{to.Replace(" to ", " from ")}.",
            EffectDoes.Guard => $"Gain {n} guard.",
            EffectDoes.Heal => $"Heal {n}{(On == EffectOn.Self ? "" : to)}.",
            EffectDoes.GiveStatus => Harms || On is not (EffectOn.TheUsual or EffectOn.Self) ? $"Give {n} {status}{to}." : $"Gain {n} {status}.",
            EffectDoes.RemoveStatus => $"Remove {(Amount == 0 ? "all" : n)} {status}{to}.",
            EffectDoes.Draw => $"Draw {n} {(Amount == 1 ? "card" : "cards")}.",
            EffectDoes.Energy => $"Gain {n} energy.",
            EffectDoes.AddCard => $"Add {n} {Card?.Title ?? "card"} to the discard pile.",
            _ => "Upgrade the cards in the hand.",
        };
    }

    /// <summary>Does all of them, by someone, aimed at someone (or no one).</summary>
    public static void Run(IEnumerable<CardEffect> effects, Fighter? by, Fighter? target, Scene scene, CardPlayer? player = null)
    {
        player ??= scene.Active<CardPlayer>().FirstOrDefault();
        var battle = scene.Active<CardBattle>().FirstOrDefault();
        foreach (var effect in effects.ToList())
        {
            switch (effect.Does)
            {
                case EffectDoes.Draw: player?.Draw(effect.Amount); continue;
                case EffectDoes.Energy: if (player is not null) player.Energy += effect.Amount; continue;
                case EffectDoes.AddCard:
                    if (effect.Card is { } card && (player?.Discards ?? player?.Draws) is { } pile) for (var i = 0; i < Math.Min(effect.Amount, 100); i++) pile.Add(new CardCopy(card));
                    continue;
                case EffectDoes.UpgradeHand:
                    foreach (var held in player?.Cards?.Cards.ToList() ?? []) held.Upgrade();
                    continue;
            }
            for (var time = 0; time < (effect.Does == EffectDoes.Damage ? Math.Clamp(effect.Times, 1, 100) : 1); time++)
                foreach (var on in Reached(effect, by, target, scene, battle)) effect.Do(by, on);
        }
    }

    static List<Fighter> Reached(CardEffect effect, Fighter? by, Fighter? target, Scene scene, CardBattle? battle)
    {
        var mine = by?.Side ?? FighterSide.Player;
        var all = scene.Active<Fighter>().Where(f => f.Enabled && !f.IsGone).ToList();
        var others = all.Where(f => f.Side != mine).ToList();
        List<Fighter> One(Fighter? f) => f is { IsGone: false } ? [f] : [];
        return effect.On switch
        {
            EffectOn.Self => One(by),
            EffectOn.AllFoes => others,
            EffectOn.Everyone => all,
            EffectOn.RandomFoe => others.Count == 0 ? [] : [others[(battle?.Luck.Int(others.Count) ?? Random.Shared.Next(others.Count))]],
            EffectOn.TheUsual when !effect.Harms => One(by),
            // Aimed at no one: there may be only one it can be.
            _ => target is not null ? One(target) : One(others.FirstOrDefault()),
        };
    }

    void Do(Fighter? by, Fighter on)
    {
        switch (Does)
        {
            case EffectDoes.Damage: on.Hurt(by?.DamageTo(on, Amount) ?? Amount, by); break;
            case EffectDoes.LoseHealth: on.LoseHealth(Amount, by); break;
            case EffectDoes.Guard: on.AddGuard(on.GuardFrom(Amount)); break;
            case EffectDoes.Heal: on.Health?.Heal(Amount); break;
            case EffectDoes.GiveStatus when Status is { } status: on.Give(status, Amount); break;
            case EffectDoes.RemoveStatus when Status is { } status: on.Give(status, Amount == 0 ? -on.Has(status) : -Amount); break;
        }
    }
}

public enum StatusWears { Never, OneEachTurn, AllEachTurn }

/// <summary>
/// Something a fighter can have some of: Poison 3, Weak 2, Strength 1. In a file of its own (Project panel &gt; New Data Asset &gt; Card Status); its numbers say what it does, and a script
/// extends it for what they can't say. Each number counts once for every one the fighter has, but for the "times" ones, which hold while it has any.
/// </summary>
public class CardStatus : DataAsset
{
    public string Title = "New Status";

    /// <summary>What it does, for the note beside it. {0} is how many there are. Empty: written from the numbers below.</summary>
    [Multiline(2)] public string About = "";
    [PictureFile] public string Picture = "";

    /// <summary>Drawn when it has no picture.</summary>
    public BoardIcon Icon = BoardIcon.Up;
    [ColorWheel(alpha: false)] public System.Numerics.Vector4 Color = new(.95f, .55f, .3f, 1);

    /// <summary>It helps whoever has it. Off: it harms them, and cards that give it are aimed at a foe.</summary>
    public bool Good;

    /// <summary>What goes away when its holder's turn ends.</summary>
    public StatusWears Wears = StatusWears.OneEachTurn;

    [Header("Each Turn, As It Starts")] [Min(0)] public int HurtsEachTurn;
    [Min(0)] public int HealsEachTurn;
    [Min(0)] public int GuardEachTurn;

    /// <summary>For the player's own.</summary>
    public int EnergyEachTurn;
    [Min(0)] public int DrawsEachTurn;

    /// <summary>The turn is passed over.</summary>
    public bool SkipsTurn;

    [Header("Fighting")] public int DamageDealt;
    public int DamageTaken;
    [Min(0)] public float DealtTimes = 1;
    [Min(0)] public float TakenTimes = 1;
    public int GuardGained;
    [Min(0)] public float GuardTimes = 1;

    /// <summary>Those who hit it lose this much.</summary>
    [Min(0)] public int HurtsBack;

    /// <summary>For a script's own rules, once at the start of its holder's turn and once when it is given or taken.</summary>
    public virtual void TurnStarted(Fighter fighter, int count) { }
    public virtual void Changed(Fighter fighter, int from, int to) { }

    /// <summary>What <paramref name="count"/> of it does, in words.</summary>
    public string Say(int count)
    {
        if (About.Length > 0) return About.Replace("{0}", count.ToString(CultureInfo.InvariantCulture));
        var says = new List<string>();
        void Each(int each, string text) { if (each != 0) says.Add(string.Format(CultureInfo.InvariantCulture, text, each * count)); }
        void Times(float times, string more, string less) { if (times != 1) says.Add(string.Format(CultureInfo.InvariantCulture, times > 1 ? more : less, MathF.Round(MathF.Abs(times - 1) * 100))); }
        Each(HurtsEachTurn, "Loses {0} health each turn.");
        Each(HealsEachTurn, "Heals {0} each turn.");
        Each(GuardEachTurn, "Gains {0} guard each turn.");
        Each(EnergyEachTurn, "{0:+0;-0} energy each turn.");
        Each(DrawsEachTurn, "Draws {0} more each turn.");
        if (SkipsTurn) says.Add("Misses its turn.");
        Each(DamageDealt, "Deals {0:+0;-0} damage.");
        Times(DealtTimes, "Deals {0}% more damage.", "Deals {0}% less damage.");
        Each(DamageTaken, "Takes {0:+0;-0} damage.");
        Times(TakenTimes, "Takes {0}% more damage.", "Takes {0}% less damage.");
        Each(GuardGained, "Gains {0:+0;-0} guard from cards.");
        Times(GuardTimes, "Gains {0}% more guard.", "Gains {0}% less guard.");
        Each(HurtsBack, "Hurts those who hit it for {0}.");
        if (Wears != StatusWears.Never) says.Add(Wears == StatusWears.OneEachTurn ? "One wears off each turn." : "Wears off when the turn ends.");
        return string.Join(" ", says);
    }
}

[Serializable]
public sealed class StatusCount
{
    public CardStatus? Status;
    [Min(1)] public int Count = 1;

    public override string ToString() => $"{Status?.Title ?? "none"} {Count}";
}
