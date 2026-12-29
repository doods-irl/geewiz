using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// What can be made of what, in a file of its own (Project panel > New Data Asset > Recipe). Made by hand (<see cref="Crafting.Make"/>), or at a <see cref="CraftStation"/>.
/// </summary>
public class Recipe : DataAsset
{
    /// <summary>Empty: the title of what it makes.</summary>
    public string Title = "";
    [Multiline(3)] public string About = "";
    public List<ItemCount> Needs = [];
    public List<ItemCount> Makes = [];

    /// <summary>The kind of station it takes ("Forge"). Empty: made by hand, anywhere.</summary>
    public string Station = "";

    /// <summary>How long it takes at a station.</summary>
    [Min(0)] public float Seconds;

    /// <summary>The player doesn't know it until a script says so (<see cref="Crafting.Learn"/>).</summary>
    public bool MustBeLearned;

    internal string Called => Title.Trim().Length > 0 ? Title : Makes.FirstOrDefault(m => m?.Item is not null)?.Item!.Title ?? Name;
    internal static IEnumerable<(GameItem Item, int Count)> Sum(IEnumerable<ItemCount> some) =>
        some.Where(s => s?.Item is not null && s.Count > 0).GroupBy(s => s.Item!).Select(g => (g.Key, g.Sum(s => s.Count)));
}

/// <summary>
/// Making things from what is in an <see cref="Inventory"/>.
/// <code>if (Crafting.Make(bag, bandage)) sound.Play();</code>
/// </summary>
public static class Crafting
{
    [ThreadStatic] static (string? Root, int Version, IReadOnlyList<Recipe> All)? _all;

    /// <summary>The project's recipes, by title.</summary>
    public static IReadOnlyList<Recipe> All
    {
        get
        {
            if (_all is { } known && known.Root == DataAssets.ProjectRoot && known.Version == DataAssets.Version) return known.All;
            var all = DataAssets.All<Recipe>().OrderBy(r => r.Called, StringComparer.CurrentCultureIgnoreCase).ToList();
            _all = (DataAssets.ProjectRoot, DataAssets.Version, all);
            return all;
        }
    }

    static string Key(Recipe recipe) => $"recipe {recipe.Name}";

    public static bool Knows(Recipe recipe) => !recipe.MustBeLearned || Dialogue.Variables.Has(Key(recipe));

    /// <summary>The player knows it from now on; saved games remember.</summary>
    public static void Learn(Recipe recipe) => Dialogue.Variables.Set(Key(recipe), true);

    /// <summary>What an inventory has everything for, however full it is.</summary>
    public static bool HasFor(Inventory bag, Recipe recipe) => Recipe.Sum(recipe.Needs).All(n => bag.Has(n.Item, n.Count));

    /// <summary>Makes it by hand, now. All or nothing: false, with nothing taken, if something is missing or there is no room for what it makes.</summary>
    public static bool Make(Inventory bag, Recipe recipe)
    {
        if (!Recipe.Sum(recipe.Makes).Any() || !bag.Exchange(Recipe.Sum(recipe.Needs), Recipe.Sum(recipe.Makes))) return false;
        if (bag.Entity is { } entity) ScriptRunner.Send(entity, "OnMade", recipe);
        return true;
    }

    internal static void Forget() => _all = null;
}

/// <summary>
/// A place where things are made: a forge, a stove, a workbench. It makes every <see cref="Recipe"/> whose Station is its <see cref="Kind"/>, one after another. With a <see cref="Usable"/> the
/// player walks up and uses it, and a <see cref="UITrade"/> shows what it makes. Scripts on it hear <c>void OnMade(Recipe recipe)</c>.
/// </summary>
public sealed class CraftStation : Component
{
    /// <summary>What recipes call it.</summary>
    public string Kind { get; set; } = "Workbench";

    /// <summary>What needs no station can be made here too.</summary>
    public bool ByHandToo { get; set; } = true;

    /// <summary>2: twice as fast as the recipes say.</summary>
    [Min(0.01f)] public float Speed { get; set; } = 1;

    /// <summary>The most that can wait to be made.</summary>
    [Min(1)] public int Queue { get; set; } = 5;

    /// <summary>The menu that using it shows (a UI Menu's Id), with a UI Trade in it.</summary>
    public string Menu { get; set; } = "";

    readonly List<(Recipe Recipe, Inventory For)> _orders = [];
    float _done;

    /// <summary>What it is making and what waits, first to last.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<Recipe> Orders => [.. _orders.Select(o => o.Recipe)];

    /// <summary>How far along the first is, 0 to 1.</summary>
    [JsonIgnore, Hide] public float Progress => _orders.Count == 0 ? 0 : _orders[0].Recipe.Seconds <= 0 ? 1 : Math.Clamp(_done / _orders[0].Recipe.Seconds, 0, 1);

    /// <summary>The first is ready, but there is no room for it.</summary>
    [JsonIgnore, Hide] public bool IsStuck { get; private set; }

    public bool Can(Recipe recipe) => string.Equals(recipe.Station.Trim(), Kind.Trim(), StringComparison.OrdinalIgnoreCase) || ByHandToo && recipe.Station.Trim().Length == 0;

    /// <summary>What it makes that the player knows.</summary>
    public IEnumerable<Recipe> Recipes() => Crafting.All.Where(r => Can(r) && Crafting.Knows(r));

    /// <summary>Takes what it needs from an inventory and starts, or puts it in the queue. False if it can't.</summary>
    public bool Make(Recipe recipe, Inventory bag)
    {
        if (!Can(recipe) || !Recipe.Sum(recipe.Makes).Any()) return false;
        if (recipe.Seconds <= 0 && _orders.Count == 0)
        {
            if (!Crafting.Make(bag, recipe)) return false;
            if (Entity is { } entity && entity != bag.Entity) ScriptRunner.Send(entity, "OnMade", recipe);
            return true;
        }
        if (_orders.Count >= Math.Max(1, Queue) || !bag.Exchange(Recipe.Sum(recipe.Needs), [])) return false;
        _orders.Add((recipe, bag));
        return true;
    }

    /// <summary>Takes the last one off the queue and gives back what it took. False if there is no room for that, or nothing waits.</summary>
    public bool Cancel()
    {
        if (_orders.Count == 0) return false;
        var (recipe, bag) = _orders[^1];
        if (!bag.Exchange([], Recipe.Sum(recipe.Needs))) return false;
        _orders.RemoveAt(_orders.Count - 1);
        if (_orders.Count == 0) (_done, IsStuck) = (0, false);
        return true;
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var station in scene.Active<CraftStation>().Where(s => s.Enabled && s._orders.Count > 0).ToList()) station.Tick(seconds);
    }

    void Tick(float seconds)
    {
        _done += seconds * MathF.Max(Speed, .01f);
        while (_orders.Count > 0 && _done >= _orders[0].Recipe.Seconds)
        {
            var (recipe, bag) = _orders[0];
            // Into the bag; or into the station's own inventory, if it has one.
            var made = Recipe.Sum(recipe.Makes).ToList();
            IsStuck = !(bag.Exchange([], made) || Entity?.Get<Inventory>() is { } own && own.Exchange([], made));
            if (IsStuck) { _done = recipe.Seconds; return; }
            _done -= recipe.Seconds;
            _orders.RemoveAt(0);
            if (bag.Entity is { } who) ScriptRunner.Send(who, "OnMade", recipe);
            if (Entity is { } entity && entity != bag.Entity) ScriptRunner.Send(entity, "OnMade", recipe);
        }
        if (_orders.Count == 0) _done = 0;
    }
}

/// <summary>Something a <see cref="Shop"/> has for sale.</summary>
[Serializable]
public sealed class ShopItem
{
    public GameItem? Item;
    /// <summary>0: what the item is worth.</summary>
    [Min(0)] public int Price;
    /// <summary>How many there are (0: any number).</summary>
    [Min(0)] public int Stock;
}

/// <summary>
/// Sells items, and buys them, for an item that is the money. With a <see cref="Usable"/> the player walks up to it, and a <see cref="UITrade"/> shows what there is. Scripts on it hear
/// <c>void OnBought(GameItem item)</c> when the player buys and <c>void OnSold(GameItem item)</c> when they sell.
/// </summary>
public sealed class Shop : Component
{
    /// <summary>The item that is paid with: coins.</summary>
    public GameItem? Money { get; set; }

    public List<ShopItem> Sells { get; set; } = [];

    /// <summary>Everything costs this many times its price.</summary>
    [Min(0)] public float PriceTimes { get; set; } = 1;

    /// <summary>It buys from the player too.</summary>
    public bool Buys { get; set; } = true;

    /// <summary>The kinds it buys, with commas between ("Plant, Food"). Empty: any.</summary>
    [ShowIf(nameof(Buys), true)] public string BuysOnly { get; set; } = "";

    /// <summary>What it pays, as a share of what an item is worth.</summary>
    [ShowIf(nameof(Buys), true), Range(0, 1)] public float Pays { get; set; } = .5f;

    /// <summary>Everything is in stock again every so many seconds (0: never).</summary>
    [Min(0)] public float RestocksEvery { get; set; }

    /// <summary>A name to remember by what has been sold, from scene to scene and in saved games. Empty: as new each time.</summary>
    public string KeptAs { get; set; } = "";

    /// <summary>The menu that using it shows (a UI Menu's Id), with a UI Trade in it.</summary>
    public string Menu { get; set; } = "";

    readonly Dictionary<GameItem, int> _sold = [];
    float _since;

    string Key(GameItem item) => $"shop {KeptAs.Trim()} {item.Name}";
    bool IsKept => KeptAs.Trim().Length > 0 && GameSession.Current is not null;

    int Gone(GameItem item) => IsKept ? (int)Dialogue.Variables.GetNumber(Key(item)) : _sold.GetValueOrDefault(item);

    void SetGone(GameItem item, int count)
    {
        if (IsKept) Dialogue.Variables.Set(Key(item), count); else _sold[item] = count;
    }

    ShopItem? Offer(GameItem item) => Sells.FirstOrDefault(s => s?.Item == item);

    /// <summary>What one costs here.</summary>
    public int Price(GameItem item) => (int)MathF.Ceiling((Offer(item) is { Price: > 0 } offer ? offer.Price : item.Worth) * MathF.Max(PriceTimes, 0) - 1e-4f);

    /// <summary>What it pays for one. 0: it doesn't want it.</summary>
    public int PaysFor(GameItem item)
    {
        if (!Buys || item == Money) return 0;
        if (BuysOnly.Trim().Length > 0 && !BuysOnly.Split(',', StringSplitOptions.TrimEntries).Contains(item.Kind.Trim(), StringComparer.OrdinalIgnoreCase)) return 0;
        var pays = (int)MathF.Floor(item.Worth * Math.Clamp(Pays, 0, 1) + 1e-4f);
        // Never more than it sells it for, or buying and selling would make money.
        return Offer(item) is not null ? Math.Min(pays, Price(item)) : pays;
    }

    /// <summary>How many are left, or -1 for any number.</summary>
    public int Left(GameItem item) => Offer(item) is not { } offer ? 0 : offer.Stock <= 0 ? -1 : Math.Max(0, offer.Stock - Gone(item));

    /// <summary>Buys some for whoever has this inventory. All or nothing: false if it isn't sold, there isn't enough of it, of money, or of room.</summary>
    public bool Buy(Inventory bag, GameItem item, int count = 1)
    {
        if (count <= 0 || Offer(item) is not { } offer || Left(item) is >= 0 and var left && left < count) return false;
        var price = (long)Price(item) * count;
        if (price > int.MaxValue || price > 0 && Money is null) return false;
        if (!bag.Exchange(price > 0 ? [(Money!, (int)price)] : [], [(item, count)])) return false;
        if (offer.Stock > 0) SetGone(item, Gone(item) + count);
        if (Entity is { } entity) ScriptRunner.Send(entity, "OnBought", item);
        return true;
    }

    /// <summary>Sells some from an inventory to the shop, which puts what it deals in back on its shelves.</summary>
    public bool Sell(Inventory bag, GameItem item, int count = 1)
    {
        var pays = (long)PaysFor(item) * count;
        if (count <= 0 || pays <= 0 || pays > int.MaxValue || Money is null || !bag.Exchange([(item, count)], [(Money, (int)pays)])) return false;
        if (Offer(item) is { Stock: > 0 }) SetGone(item, Math.Max(0, Gone(item) - count));
        if (Entity is { } entity) ScriptRunner.Send(entity, "OnSold", item);
        return true;
    }

    /// <summary>Everything is in stock again.</summary>
    public void Restock()
    {
        foreach (var offer in Sells) if (offer?.Item is { } item) SetGone(item, 0);
        _since = 0;
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var shop in scene.Active<Shop>())
            if (shop is { Enabled: true, RestocksEvery: > 0 } && (shop._since += seconds) >= shop.RestocksEvery) shop.Restock();
    }
}
