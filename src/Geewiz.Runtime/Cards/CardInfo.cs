using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum CardRarity { Common, Uncommon, Rare, Legendary }

/// <summary>
/// A kind of card, in a file of its own (Project panel > New Data Asset > Card Info): what is written on it and what it costs. A script extends it for what it does:
/// <code>
/// public class Attack : CardInfo { public int Damage = 6; }      // its Text can say "Deal {Damage} damage."
/// </code>
/// </summary>
public class CardInfo : DataAsset
{
    public string Title = "New Card";
    [Min(0)] public int Cost = 1;

    /// <summary>What sort of card it is ("Attack", "Skill"): written under the picture, and piles can take only some kinds.</summary>
    public string Kind = "";

    /// <summary>Its rules. Tags work (&lt;b&gt;, &lt;color=red&gt;), and a field's name in braces is its value: {Damage}. Empty: written from its effects.</summary>
    [Multiline(3)] public string Text = "";
    [PictureFile] public string Picture = "";
    [ColorWheel(alpha: false)] public Vector4 Color = new(.72f, .25f, .22f, 1);
    public CardRarity Rarity;

    /// <summary>Written in the bottom corners, for games with strength and health. Empty: not shown.</summary>
    public string LeftNumber = "";
    public string RightNumber = "";

    /// <summary>It has to be dropped on something with a Card Target.</summary>
    public bool NeedsTarget;

    /// <summary>It goes away for the rest of the game when played, instead of to the discard pile.</summary>
    public bool Exhausts;

    /// <summary>It stays in the hand when the turn ends.</summary>
    public bool Retained;

    /// <summary>It is always in the first hand.</summary>
    public bool Innate;

    /// <summary>What it does in a battle between <see cref="Fighter"/>s, one after another. Its Text can name their numbers: {Damage}, {Guard}, {Weak} (the second of a kind: {Damage2}).</summary>
    [Header("Effects")] public List<CardEffect> Effects = [];

    /// <summary>The card it becomes when it's upgraded. Empty: it can't be.</summary>
    public CardInfo? Upgraded;

    /// <summary>It has to be aimed: ticked, or because of what it does.</summary>
    internal bool WantsTarget => NeedsTarget || Effects.Any(e => e?.Aims == true);

    internal IEnumerable<(CardEffect Effect, string Word)> Words()
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var effect in Effects)
        {
            if (effect is null) continue;
            var n = seen[effect.Word] = seen.GetValueOrDefault(effect.Word) + 1;
            yield return (effect, n == 1 ? effect.Word : effect.Word + n);
        }
    }

    /// <summary>What it does when a <see cref="CardPlayer"/> plays it, after its effects: override it in a card class of your own.</summary>
    public virtual void Played(CardPlay play) { }

    /// <summary>Whether it may be played now, besides having the energy for it.</summary>
    public virtual bool CanPlay(CardPlayer player) => true;
}

/// <summary>A kind of card and how many of it.</summary>
[Serializable]
public sealed class CardCount
{
    public CardInfo? Card;
    [Min(1)] public int Count = 1;

    public override string ToString() => $"{Card?.Title ?? "none"} ×{Count}";
}

/// <summary>What the back of a card is drawn with when it has no picture of its own.</summary>
public enum CardBackPattern { Diamonds, Rays, Rings, Plain }

/// <summary>
/// How cards look, in a file of its own (New Data Asset > Card Design) that any number of cards and piles share: their size, their back, and how the front is laid out.
/// </summary>
public class CardDesign : DataAsset
{
    /// <summary>In metres (a real playing card is 0.063 by 0.088; these are ten times that, to be easy to see).</summary>
    [Min(.01f)] public float Width = .63f;
    [Min(.01f)] public float Height = .88f;
    [Range(0, .5f)] public float Corner = .06f;
    [Range(.0005f, .05f)] public float Thickness = .006f;

    /// <summary>The whole back as a picture. Empty: the pattern below.</summary>
    [Header("Back")] [PictureFile] public string BackPicture = "";
    public CardBackPattern Pattern = CardBackPattern.Diamonds;
    [ColorWheel(alpha: false)] public Vector4 BackColor = new(.13f, .16f, .32f, 1);
    [ColorWheel(alpha: false)] public Vector4 BackAccent = new(.85f, .68f, .36f, 1);

    /// <summary>A picture laid over the front, clear where the card's own picture and words show through. Empty: a drawn frame in the card's colour.</summary>
    [Header("Front")] [PictureFile] public string Frame = "";

    /// <summary>The card's picture covers the whole front, under the words.</summary>
    public bool FullPicture;
    public bool ShowCost = true;
    public bool ShowTitle = true;
    public bool ShowText = true;
    [ColorWheel(alpha: false)] public Vector4 Paper = new(.94f, .90f, .82f, 1);
    [ColorWheel(alpha: false)] public Vector4 Ink = new(.12f, .10f, .10f, 1);
    [ColorWheel(alpha: false)] public Vector4 EdgeColor = new(.92f, .89f, .83f, 1);

    /// <summary>A font file in the project. Empty: Geewiz's own.</summary>
    public string Font = "";
    [Range(.5f, 2)] public float TextSize = 1;

    [Header("Surface")] [Range(0, 1)] public float Smoothness = .55f;

    /// <summary>How deep the card's picture lies behind its frame, like a window: it shifts as the card turns.</summary>
    [Range(0, .3f)] public float PictureDepth = .06f;

    /// <summary>How strongly the front shines in rainbow colours, by how rare the card is.</summary>
    [Range(0, 1)] public float UncommonFoil;
    [Range(0, 1)] public float RareFoil = .55f;
    [Range(0, 1)] public float LegendaryFoil = .9f;

    internal static readonly CardDesign Standard = new();

    internal float FoilOf(CardRarity rarity) => rarity switch { CardRarity.Uncommon => UncommonFoil, CardRarity.Rare => RareFoil, CardRarity.Legendary => LegendaryFoil, _ => 0 };

    internal int LookKey()
    {
        var h = new HashCode();
        h.Add(Width / MathF.Max(Height, .001f)); h.Add(Corner); h.Add(BackPicture); h.Add(Pattern); h.Add(BackColor); h.Add(BackAccent); h.Add(Frame); h.Add(FullPicture); h.Add(ShowCost);
        h.Add(ShowTitle); h.Add(ShowText); h.Add(Paper); h.Add(Ink); h.Add(Font); h.Add(TextSize);
        return h.ToHashCode();
    }
}
