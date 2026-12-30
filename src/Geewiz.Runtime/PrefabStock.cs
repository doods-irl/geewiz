using System.Collections.Concurrent;

namespace Geewiz;

// Copies of prefabs made ahead of time while a game runs. Making one means building every component from the file's values, which for bullets, sparks and coins is most of what they cost. So
// the first copy of a prefab is made on the spot, and from then on a few more are kept ready, made in the background. Each is new and used once: nothing of an earlier copy's life is left in
// it, which is what goes wrong with pools of reused objects.
public static partial class Prefabs
{
    sealed class Stock
    {
        public readonly ConcurrentQueue<(int Version, Entity Entity, List<Action<Scene>>? References)> Ready = new();
        public int Wanted = 2, Making;
        public long Asked;
    }

    const int MostReady = 64;
    static readonly ConcurrentDictionary<string, Stock> Stocks = new(StringComparer.Ordinal);
    static int _stockAge;           // goes up when what was made is no longer right: scripts compiled again, the game ended

    /// <summary>Gets copies of a prefab ready ahead of time, so that even the first ones cost nothing: for a loading screen, or a script's Start.</summary>
    public static void Prepare(string prefab, int copies = 8)
    {
        if (GameSession.Current is null) return;
        if ((prefab.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? prefab : FindByName(prefab)) is not { } reference) { Core.Log.Warning($"There's no prefab called \"{prefab}\" to prepare."); return; }
        var stock = Stocks.GetOrAdd(reference, _ => new Stock());
        stock.Wanted = Math.Clamp(Math.Max(stock.Wanted, copies), 1, MostReady);
        stock.Asked = Environment.TickCount64;
        Fill(reference, stock);
    }

    /// <summary>How many copies are ready now.</summary>
    public static int Prepared(string prefab) =>
        (prefab.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? prefab : FindByName(prefab)) is { } reference && Stocks.TryGetValue(reference, out var stock) ? stock.Ready.Count : 0;

    /// <summary>Forgets everything that was made ahead.</summary>
    internal static void EmptyStocks()
    {
        Interlocked.Increment(ref _stockAge);
        Stocks.Clear();
    }

    /// <summary>One made earlier, or null when there is none (or this isn't a running game).</summary>
    static Entity? FromStock(string reference)
    {
        if (GameSession.Current is null || VersionOf(reference) is not { } version) return null;
        var stock = Stocks.GetOrAdd(reference, _ => new Stock());
        var now = Environment.TickCount64;
        Entity? found = null;
        while (stock.Ready.TryDequeue(out var ready))
            if (ready.Version == version)
            {
                if (ready.References is { } references) ValueJson.Adopt(references);
                found = ready.Entity;
                break;
            }
        // Run out while they are being asked for quickly: keep more next time. A prefab placed only now and then keeps its two.
        if (found is null && now - stock.Asked < 1000) stock.Wanted = Math.Min(stock.Wanted * 2, MostReady);
        stock.Asked = now;
        Fill(reference, stock);
        return found;
    }

    static void Fill(string reference, Stock stock)
    {
        if (stock.Ready.Count >= stock.Wanted || Interlocked.CompareExchange(ref stock.Making, 1, 0) != 0) return;
        var age = Volatile.Read(ref _stockAge);
        Task.Run(() =>
        {
            try
            {
                while (stock.Ready.Count < stock.Wanted && age == Volatile.Read(ref _stockAge))
                {
                    ValueJson.TakePending();                    // (nothing of an earlier job's on this thread)
                    if (VersionOf(reference) is not { } version || Make(reference, null) is not { } entity) return;
                    stock.Ready.Enqueue((version, entity, ValueJson.TakePending()));
                }
            }
            catch (Exception e) { Core.Log.Warning($"Couldn't make copies of {reference} ahead of time: {e.Message}"); }
            finally { Volatile.Write(ref stock.Making, 0); }
        });
    }

    /// <summary>The number <see cref="Load(string)"/> would give, without copying the prefab.</summary>
    static int? VersionOf(string reference)
    {
        if (ProjectRoot is not { } root) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        lock (Files) if (Files.TryGetValue(path, out var cached) && Environment.TickCount64 - cached.CheckedAt < 500) return cached.Version;
        return Load(reference)?.Version;
    }

    // ---------------------------------------------------------------- finding by name

    static readonly ConcurrentDictionary<(string Root, string Name), (string Reference, long At)> Names = new();

    /// <summary>
    /// A prefab found by its name before. Looking through the project's folders for every bullet would take longer than making it, so what was found is used for as long as the file is there,
    /// and looked for again in the background now and then (another of the same name may come first by now).
    /// </summary>
    static string? KnownByName(string root, string name)
    {
        if (!Names.TryGetValue((root, name), out var known)) return null;
        if (!File.Exists(Path.Combine(root, known.Reference))) { Names.TryRemove((root, name), out _); return null; }
        if (Environment.TickCount64 - known.At > 5000)
        {
            Names[(root, name)] = known with { At = Environment.TickCount64 };
            Task.Run(() => { try { Search(root, name); } catch (IOException) { } });
        }
        return known.Reference;
    }
}
