using System.Globalization;

namespace Geewiz;

/// <summary>
/// Decks the player changes as they play, by name: the deck of a run, one put together in a <see cref="UIDeckBuilder"/>. They go into saved games, and a Card Pile with the same name in
/// <see cref="CardPile.KeptAs"/> plays with it.
/// <code>
/// KeptDecks.Gain("run", card);
/// KeptDecks.Upgrade("run", card);       // one of them becomes its better version
/// </code>
/// </summary>
public static class KeptDecks
{
    static string Key(string name) => $"cards {name.Trim()}";

    public static bool Has(string name) => name.Trim().Length > 0 && GameSession.Current is not null && Dialogue.Variables.Has(Key(name));

    /// <summary>What is in it. Nothing when there is no such deck yet.</summary>
    public static List<CardCount> Get(string name)
    {
        var list = new List<CardCount>();
        if (!Has(name)) return list;
        foreach (var line in Dialogue.Variables.GetText(Key(name)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count)) continue;
            if (CardLibrary.Find(parts[1]) is { } card) list.Add(new() { Card = card, Count = Math.Min(count, 10_000) });
            else Core.Log.Warning($"There's no card called \"{parts[1]}\" any more: it is left out of the deck.");
        }
        return list;
    }

    public static void Set(string name, IEnumerable<CardCount> cards) =>
        Dialogue.Variables.Set(Key(name), string.Join('\n', cards.Where(c => c?.Card is not null && c.Count > 0).Select(c => FormattableString.Invariant($"{c.Count}\t{c.Card!.Name}"))));

    public static void Gain(string name, CardInfo card, int count = 1)
    {
        var list = Get(name);
        if (list.Find(c => c.Card == card) is { } known) known.Count += count; else list.Add(new() { Card = card, Count = count });
        Set(name, list);
    }

    public static bool Lose(string name, CardInfo card)
    {
        var list = Get(name);
        if (list.Find(c => c.Card == card) is not { } known) return false;
        known.Count--;
        Set(name, list);
        return true;
    }

    /// <summary>One of a card becomes its better version for good. False: there is none of it, or nothing better.</summary>
    public static bool Upgrade(string name, CardInfo card)
    {
        if (card.Upgraded is not { } better || !Lose(name, card)) return false;
        Gain(name, better);
        return true;
    }
}
