using System.Globalization;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A kind of thing the player can carry, in a file of its own (Project panel > New Data Asset > Game Item). A script can extend it for more: <c>public class Sword : GameItem { public int Damage = 5; }</c>
/// </summary>
public class GameItem : DataAsset
{
    public string Title = "New Item";
    [Multiline(3)] public string About = "";

    /// <summary>Its icon.</summary>
    [PictureFile] public string Picture = "";

    /// <summary>Tints the icon; without one the slot shows a plain shape in this colour.</summary>
    [ColorWheel] public System.Numerics.Vector4 Color = System.Numerics.Vector4.One;

    /// <summary>What sort of thing it is ("Weapon", "Food"): an inventory can take only some, for an equipment slot.</summary>
    public string Kind = "";

    /// <summary>How many go in one slot.</summary>
    [Min(1)] public int Stack = 1;

    /// <summary>What it costs in a <see cref="Shop"/> that doesn't say otherwise.</summary>
    [Min(0)] public int Worth;

    /// <summary>Using it uses one up: food, a potion.</summary>
    public bool UsedUp;
}

/// <summary>An item and how many of it.</summary>
[Serializable]
public sealed class ItemCount
{
    public GameItem? Item;
    [Min(1)] public int Count = 1;
}

/// <summary>What is in one slot of an <see cref="Inventory"/>.</summary>
public readonly record struct ItemSlot(GameItem? Item, int Count)
{
    [JsonIgnore] public bool IsEmpty => Item is null || Count <= 0;
}

/// <summary>
/// Slots that hold items: a player's bag, a chest, a belt, the one slot a sword goes in. A <see cref="UIInventory"/> shows it.
/// <code>
/// var left = Get&lt;Inventory&gt;().Add(potion, 3);         // how many had no room
/// if (Get&lt;Inventory&gt;().Take(key)) Open();
/// </code>
/// </summary>
public sealed class Inventory : Component
{
    [Min(1)] public int Slots { get; set; } = 20;

    /// <summary>Takes only items of these kinds, with commas between (empty: anything).</summary>
    public string Only { get; set; } = "";

    /// <summary>What is in it to begin with.</summary>
    public List<ItemCount> StartsWith { get; set; } = [];

    /// <summary>
    /// A name to remember it by ("Bag", "Mill Chest"): what is in it goes from scene to scene and into saved games. Inventories with the same name share what is in them. Empty: it is as new
    /// each time the scene starts.
    /// </summary>
    public string KeptAs { get; set; } = "";

    /// <summary>Something went in, out or to another slot.</summary>
    [JsonIgnore, Hide] public Action? Changed { get; set; }

    /// <summary>An item was used, in any inventory. Scripts on the inventory's object hear it as <c>void OnItemUsed(GameItem item)</c>.</summary>
    [field: ThreadStatic] public static event Action<Inventory, GameItem>? Used;

    ItemSlot[]? _slots;
    string? _read;          // what was last read from, or written to, the kept values

    bool IsKept => KeptAs.Trim().Length > 0 && GameSession.Current is not null;
    string Key => $"inventory {KeptAs.Trim()}";

    ItemSlot[] Now
    {
        get
        {
            var count = Math.Clamp(Slots, 1, 10_000);
            if (IsKept)
            {
                var kept = Dialogue.Variables.Has(Key) ? Dialogue.Variables.GetText(Key) : null;
                if (kept is null) { _slots = Fresh(count); Keep(); }
                else if (_slots is null || kept != _read) (_slots, _read) = (Parse(kept, count), kept);
            }
            _slots ??= Fresh(count);
            if (_slots.Length < count) Array.Resize(ref _slots, count);
            return _slots;
        }
    }

    ItemSlot[] Fresh(int count)
    {
        var slots = new ItemSlot[count];
        foreach (var some in StartsWith) if (some?.Item is { } item) Put(slots, item, some.Count);
        return slots;
    }

    static ItemSlot[] Parse(string text, int count)
    {
        var slots = new List<ItemSlot>(new ItemSlot[count]);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var at) || at > 10_000 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var many)) continue;
            if (Items.Find(parts[2]) is not { } item) { Core.Log.Warning($"There's no item called \"{parts[2]}\" any more: it is left out of the inventory."); continue; }
            while (slots.Count <= at) slots.Add(default);
            slots[at] = new(item, many);
        }
        return [.. slots];
    }

    void Keep()
    {
        if (!IsKept || _slots is null) return;
        _read = string.Join('\n', _slots.Select((s, i) => (s, i)).Where(s => !s.s.IsEmpty).Select(s => FormattableString.Invariant($"{s.i}\t{s.s.Count}\t{s.s.Item!.Name}")));
        Dialogue.Variables.Set(Key, _read);
    }

    void Touched()
    {
        Keep();
        try { Changed?.Invoke(); }
        catch (Exception e) { Core.Log.Error($"A script's inventory handler threw: {e}"); }
    }

    /// <summary>What it shows before the game runs.</summary>
    internal IReadOnlyList<ItemSlot> Shown => GameSession.Current is null && _slots is null ? Fresh(Math.Clamp(Slots, 1, 10_000)) : Now;

    /// <summary>Every slot, the empty ones too.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<ItemSlot> Contents => Now;

    public ItemSlot At(int slot) => slot >= 0 && slot < Now.Length ? Now[slot] : default;

    /// <summary>Whether this sort of item may go in it at all.</summary>
    public bool Accepts(GameItem item) => string.IsNullOrWhiteSpace(Only) || Only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(item.Kind.Trim(), StringComparer.OrdinalIgnoreCase);

    public int Count(GameItem item) => Now.Where(s => s.Item == item).Sum(s => s.Count);
    public int Count(string item) => Items.Find(item) is { } found ? Count(found) : 0;
    public bool Has(GameItem item, int count = 1) => Count(item) >= count;

    /// <summary>How many more of an item there is room for.</summary>
    public int Room(GameItem item) => !Accepts(item) ? 0 : (int)Math.Min(int.MaxValue, Now.Sum(s => s.IsEmpty ? (long)StackOf(item) : s.Item == item ? Math.Max(0, StackOf(item) - s.Count) : 0));

    static int StackOf(GameItem item) => Math.Max(1, item.Stack);

    /// <summary>Puts some in: onto those already there first, then into empty slots. Returns how many had no room.</summary>
    public int Add(GameItem item, int count = 1)
    {
        if (count <= 0 || !Accepts(item)) return Math.Max(0, count);
        var left = Put(Now, item, count);
        if (left != count) Touched();
        return left;
    }

    static int Put(ItemSlot[] slots, GameItem item, int count)
    {
        for (var pass = 0; pass < 2; pass++)
            for (var i = 0; i < slots.Length && count > 0; i++)
            {
                if (pass == 0 ? slots[i].IsEmpty || slots[i].Item != item : !slots[i].IsEmpty) continue;
                var has = pass == 0 ? slots[i].Count : 0;
                var more = Math.Min(count, StackOf(item) - has);
                if (more <= 0) continue;
                slots[i] = new(item, has + more);
                count -= more;
            }
        return count;
    }

    /// <summary>Takes some out, from the last slots first; if there aren't that many it takes none, and returns false.</summary>
    public bool Take(GameItem item, int count = 1)
    {
        if (count <= 0) return true;
        if (Count(item) < count) return false;
        var slots = Now;
        for (var i = slots.Length - 1; i >= 0 && count > 0; i--)
        {
            if (slots[i].Item != item) continue;
            var some = Math.Min(count, slots[i].Count);
            slots[i] = slots[i].Count == some ? default : slots[i] with { Count = slots[i].Count - some };
            count -= some;
        }
        Touched();
        return true;
    }

    /// <summary>Takes some things and puts others in their place, all or nothing: false if any is missing, or there is no room for all that comes.</summary>
    public bool Exchange(IEnumerable<(GameItem Item, int Count)> take, IEnumerable<(GameItem Item, int Count)> give)
    {
        var slots = (ItemSlot[])Now.Clone();
        foreach (var (item, count) in take)
        {
            var left = count;
            for (var i = slots.Length - 1; i >= 0 && left > 0; i--)
            {
                if (slots[i].Item != item) continue;
                var some = Math.Min(left, slots[i].Count);
                slots[i] = slots[i].Count == some ? default : slots[i] with { Count = slots[i].Count - some };
                left -= some;
            }
            if (left > 0) return false;
        }
        foreach (var (item, count) in give) if (count > 0 && (!Accepts(item) || Put(slots, item, count) > 0)) return false;
        _slots = slots;
        Touched();
        return true;
    }

    /// <summary>Takes some out of one slot (all, by default) and says what came out.</summary>
    public ItemSlot TakeFrom(int slot, int count = int.MaxValue)
    {
        var there = At(slot);
        if (there.IsEmpty || count <= 0) return default;
        var some = Math.Min(count, there.Count);
        Now[slot] = some == there.Count ? default : there with { Count = there.Count - some };
        Touched();
        return there with { Count = some };
    }

    /// <summary>
    /// Moves what is in a slot to a slot here or in another inventory: into an empty one, onto the same item (as many as fit), or changing places with another. With a
    /// <paramref name="count"/>, only that many. False if nothing could move.
    /// </summary>
    public bool Move(int from, Inventory to, int slot, int count = int.MaxValue)
    {
        var (mine, theirs) = (Now, to.Now);
        if (from < 0 || from >= mine.Length || slot < 0 || slot >= theirs.Length || count <= 0) return false;
        // (Two that are kept under one name are the same place.)
        var same = ReferenceEquals(this, to) || IsKept && to.IsKept && Key == to.Key;
        if (same) theirs = mine;
        if (same && from == slot) return false;
        var (moving, there) = (mine[from], theirs[slot]);
        if (moving.IsEmpty || !to.Accepts(moving.Item!)) return false;
        count = Math.Min(count, moving.Count);
        if (there.IsEmpty || there.Item == moving.Item)
        {
            var some = Math.Min(count, StackOf(moving.Item!) - (there.IsEmpty ? 0 : there.Count));
            if (some <= 0) return false;
            theirs[slot] = new(moving.Item, (there.IsEmpty ? 0 : there.Count) + some);
            mine[from] = some == moving.Count ? default : moving with { Count = moving.Count - some };
        }
        else
        {
            if (count < moving.Count || !Accepts(there.Item!)) return false;
            (mine[from], theirs[slot]) = (there, moving);
        }
        Touched();
        if (!same) to.Touched();
        return true;
    }

    /// <summary>Moves a slot's items to wherever there is room in another inventory; true if any went.</summary>
    public bool Send(int from, Inventory to)
    {
        var moving = At(from);
        if (moving.IsEmpty || ReferenceEquals(this, to) || IsKept && to.IsKept && Key == to.Key) return false;
        var left = to.Add(moving.Item!, moving.Count);
        if (left == moving.Count) return false;
        TakeFrom(from, moving.Count - left);
        return true;
    }

    /// <summary>Uses what is in a slot: scripts are told (<see cref="Used"/>, <c>OnItemUsed</c>), and one is gone if it gets used up.</summary>
    public bool Use(int slot)
    {
        if (At(slot) is not { IsEmpty: false, Item: { } item }) return false;
        if (item.UsedUp) TakeFrom(slot, 1);
        try { Used?.Invoke(this, item); }
        catch (Exception e) { Core.Log.Error($"A script's inventory handler threw: {e}"); }
        if (Entity is { } entity) ScriptRunner.Send(entity, "OnItemUsed", item);
        return true;
    }

    /// <summary>Stacks what can be stacked and puts it in order: by kind, then title.</summary>
    public void Sort()
    {
        var slots = Now;
        var all = slots.Where(s => !s.IsEmpty).GroupBy(s => s.Item!).Select(g => (Item: g.Key, Count: g.Sum(s => s.Count)))
            .OrderBy(s => s.Item.Kind, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Item.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        Array.Clear(slots);
        foreach (var (item, count) in all) Put(slots, item, count);
        Touched();
    }

    public void Clear()
    {
        Array.Clear(Now);
        Touched();
    }

    internal static void Reset() => Used = null;
}

/// <summary>The project's items, by name.</summary>
public static class Items
{
    [ThreadStatic] static (string? Root, int Version, IReadOnlyList<GameItem> All)? _all;

    public static IReadOnlyList<GameItem> All
    {
        get
        {
            if (_all is { } known && known.Root == DataAssets.ProjectRoot && known.Version == DataAssets.Version) return known.All;
            var items = DataAssets.All<GameItem>();
            _all = (DataAssets.ProjectRoot, DataAssets.Version, items);
            return items;
        }
    }

    /// <summary>An item by its file's name, or its title.</summary>
    public static GameItem? Find(string name) =>
        All.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All.FirstOrDefault(i => i.Title.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The player's inventory: the first one in the scene on an object tagged Player, else the first with a <see cref="CharacterController"/> beside it, else the first kept by a name.</summary>
    public static Inventory? OfPlayer(Scene scene)
    {
        var all = scene.Active<Inventory>().Where(i => i.Enabled).ToList();
        return all.FirstOrDefault(i => i.Entity?.HasTag("Player") == true) ?? all.FirstOrDefault(i => i.Entity?.Get<CharacterController>() is not null) ?? all.FirstOrDefault(i => i.KeptAs.Trim().Length > 0);
    }

    internal static void Forget() => _all = null;
}

/// <summary>An item lying in the world: whoever comes into its trigger and has an <see cref="Inventory"/> gets it.</summary>
public sealed class ItemPickup : Component
{
    public GameItem? Item { get; set; }
    [Min(1)] public int Count { get; set; } = 1;

    /// <summary>Picked up by walking into it. Off: a script calls <see cref="PickUp"/>, for "press E".</summary>
    public bool OnTouch { get; set; } = true;

    /// <summary>A note on the screen says what was picked up.</summary>
    public bool Note { get; set; } = true;

    /// <summary>Also says this word to the player's quests (see <see cref="Quests.Tell"/>), once for each.</summary>
    public string TellsQuests { get; set; } = "";

    /// <summary>Gives it to someone; what they have no room for stays. True if they got any.</summary>
    public bool PickUp(Inventory by)
    {
        if (Item is not { } item || Count <= 0) return false;
        var left = by.Add(item, Count);
        var got = Count - left;
        if (got == 0) return false;
        Count = left;
        if (Note) Toasts.Show(got > 1 ? $"{item.Title} ×{got}" : item.Title, "");
        if (TellsQuests.Trim().Length > 0) Quests.Tell(TellsQuests, got);
        if (Entity is { } entity)
        {
            entity.Get<Feedback>()?.Play();
            ScriptRunner.Send(entity, "OnPickedUp", by.Entity);
            if (left == 0 && entity.Scene is not null) ScriptRunner.QueueDestroy(entity);
        }
        return true;
    }

    internal static void Entered(Entity trigger, Entity? other)
    {
        if (trigger.Get<ItemPickup>() is not { Enabled: true, OnTouch: true } pickup) return;
        for (var who = other; who is not null; who = who.Parent)
            if (who.Get<Inventory>() is { Enabled: true } bag) { pickup.PickUp(bag); return; }
    }
}
