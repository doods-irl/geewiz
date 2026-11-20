namespace Geewiz;

/// <summary>A stable, case-insensitive identifier for gameplay data.</summary>
public readonly record struct GameId
{
    public string Value { get; }
    public GameId(string value) => Value = string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("An ID can't be empty.", nameof(value)) : value.Trim().ToLowerInvariant();
    public override string ToString() => Value ?? "";
    public static implicit operator GameId(string value) => new(value);
    public static implicit operator string(GameId value) => value.Value;
}

/// <summary>A compact set of stable gameplay tags such as enemy, poisoned, or quest.target.</summary>
public sealed class TagSet : IEnumerable<GameId>
{
    readonly HashSet<GameId> _tags = [];
    public int Count => _tags.Count;
    public bool Add(GameId tag) => _tags.Add(tag);
    public bool Remove(GameId tag) => _tags.Remove(tag);
    public bool Has(GameId tag) => _tags.Contains(tag);
    public bool HasAll(params GameId[] tags) => tags.All(_tags.Contains);
    public bool HasAny(params GameId[] tags) => tags.Any(_tags.Contains);
    public void Clear() => _tags.Clear();
    public IEnumerator<GameId> GetEnumerator() => _tags.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
