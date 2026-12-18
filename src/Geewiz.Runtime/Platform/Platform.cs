using System.Numerics;
using System.Text.Json;
using Geewiz.Core;

namespace Geewiz;

/// <summary>An achievement with where the player is with it.</summary>
public sealed record AchievementState(AchievementDefinition Definition, bool Unlocked, float Progress, DateTime? UnlockedUtc)
{
    public string Id => Definition.Id;
    /// <summary>The name to show: "Hidden achievement" while a hidden one is locked.</summary>
    public string ShownName => Definition.Hidden && !Unlocked ? "Hidden achievement" : Definition.Name;
    public string ShownDescription => Definition.Hidden && !Unlocked ? "" : Definition.Description;
}

/// <summary>One row of a leaderboard.</summary>
public sealed record LeaderboardEntry(int Rank, string Player, double Score, bool IsYou);

/// <summary>
/// What a store provides, for <see cref="Platform"/> to call. <see cref="LocalPlatform"/> keeps everything on this computer; a store's backend (Steam's,
/// say) talks to the store. Called on the game's thread.
/// </summary>
public interface IPlatformBackend : IDisposable
{
    string Name { get; }
    string PlayerName { get; }
    string PlayerId { get; }
    bool IsUnlocked(string id);
    DateTime? UnlockedAt(string id);
    /// <summary>Unlocks it; true if it wasn't already.</summary>
    bool Unlock(string id);
    float Progress(string id);
    void SetProgress(string id, float value, float goal);
    void Reset(string? id);
    float Stat(string name);
    void SetStat(string name, float value);
    Task<bool> SubmitScore(LeaderboardDefinition board, double score);
    Task<IReadOnlyList<LeaderboardEntry>> Scores(LeaderboardDefinition board, int from, int count, bool aroundPlayer);
    void SetPresence(string? text);
    /// <summary>Once a frame (a store's callbacks run here).</summary>
    void Update();
}

/// <summary>
/// The store the game runs under (or this computer, with no store): the player's name, and the backend <see cref="Achievements"/>, <see cref="PlayerStats"/> and
/// <see cref="Leaderboards"/> go through. Chosen in Project Settings &gt; Platform; the same code works with any of them.
/// </summary>
public static class Platform
{
    static IPlatformBackend? _backend;

    /// <summary>Makes the backend for <see cref="PlatformSettings.Backend"/>; a store's backend is registered here (see <see cref="Register"/>).</summary>
    static readonly Dictionary<PlatformBackend, Func<PlatformSettings, IPlatformBackend?>> Makers = new()
    {
        [PlatformBackend.Local] = settings => new LocalPlatform(settings),
    };

    /// <summary>Adds a store's backend (a Steam plugin calls this), made when a game's settings ask for it.</summary>
    public static void Register(PlatformBackend kind, Func<PlatformSettings, IPlatformBackend?> make) => Makers[kind] = make;

    public static IPlatformBackend Backend
    {
        get
        {
            if (_backend is not null) return _backend;
            var settings = PlatformSettings.Current;
            if (Makers.TryGetValue(settings.Backend, out var make) && make(settings) is { } made) return _backend = made;
            if (settings.Backend != PlatformBackend.Local)
                Log.Warning($"Platform: there's no {settings.Backend} backend in this build (or it couldn't start); keeping progress on this computer instead.");
            return _backend = new LocalPlatform(settings);
        }
    }

    /// <summary>Uses <paramref name="backend"/> from now on (tests, tools), or null to make one from the settings again.</summary>
    public static void Use(IPlatformBackend? backend)
    {
        if (!ReferenceEquals(backend, _backend)) _backend?.Dispose();
        _backend = backend;
    }

    /// <summary>"Local", "Steam"...</summary>
    public static string Name => Backend.Name;
    /// <summary>The player's name on the store (on this computer: the user's name).</summary>
    public static string PlayerName => Backend.PlayerName;
    public static string PlayerId => Backend.PlayerId;

    /// <summary>What friends see the player doing ("Exploring the Woods"); null clears it.</summary>
    public static void SetPresence(string? text) => Backend.SetPresence(text);

    internal static void Update() => _backend?.Update();
}

/// <summary>
/// The game's achievements (defined in Project Settings &gt; Platform):
/// <code>
/// Achievements.Unlock("FIRST_STEPS");
/// Achievements.SetProgress("COLLECTOR", shells);   // unlocks at its goal
/// Achievements.Unlocked += a => Log($"Unlocked {a.Definition.Name}");
/// </code>
/// </summary>
public static class Achievements
{
    static PlatformSettings Settings => PlatformSettings.Current;

    /// <summary>Raised on the game's thread when one is unlocked.</summary>
    public static event Action<AchievementState>? Unlocked;

    /// <summary>Every achievement, in the order the settings list them, with the player's progress.</summary>
    public static IReadOnlyList<AchievementState> All => [.. Settings.Achievements.Select(State)];

    public static AchievementState? Get(string id) => Settings.Achievement(id) is { } d ? State(d) : null;

    static AchievementState State(AchievementDefinition d) =>
        new(d, Platform.Backend.IsUnlocked(d.Id), Platform.Backend.Progress(d.Id), Platform.Backend.UnlockedAt(d.Id));

    public static bool IsUnlocked(string id) => Platform.Backend.IsUnlocked(Known(id));

    /// <summary>Unlocks it (once; again does nothing). True if it was newly unlocked.</summary>
    public static bool Unlock(string id)
    {
        id = Known(id);
        if (!Platform.Backend.Unlock(id)) return false;
        if (Get(id) is { } state)
        {
            Unlocked?.Invoke(state);
            if (Settings.ShowUnlockToasts && Platform.Backend is LocalPlatform) Toasts.Show("Achievement unlocked", state.Definition.Name);
        }
        return true;
    }

    /// <summary>For one with a <see cref="AchievementDefinition.Goal"/>: how far along it is (never goes back), unlocking it at the goal.</summary>
    public static void SetProgress(string id, float value)
    {
        id = Known(id);
        var goal = Settings.Achievement(id)?.Goal ?? 0;
        if (goal <= 0)
        {
            Log.Warning($"Achievement \"{id}\" has no goal to make progress towards (set one in Project Settings > Platform).");
            return;
        }
        if (Platform.Backend.IsUnlocked(id) || value <= Platform.Backend.Progress(id)) return;
        Platform.Backend.SetProgress(id, MathF.Min(value, goal), goal);
        if (value >= goal) Unlock(id);
    }

    public static float Progress(string id) => Platform.Backend.Progress(Known(id));

    /// <summary>Locks one again (or all, with null): for testing. Stores usually only allow it for developers.</summary>
    public static void Reset(string? id = null) => Platform.Backend.Reset(id is null ? null : Known(id));

    static string Known(string id)
    {
        if (Settings.Achievement(id) is { } d) return d.Id;
        WarnOnce($"There's no achievement \"{id}\" (add it in Project Settings > Platform; the store must have it too).");
        return id;
    }

    static readonly HashSet<string> Warned = [];
    internal static void WarnOnce(string message)
    {
        lock (Warned) if (!Warned.Add(message)) return;
        Log.Warning(message);
    }
}

/// <summary>Numbers kept for the player (kills, distance walked), on the store or this computer: <c>PlayerStats.Add("Shells", 1)</c>.</summary>
public static class PlayerStats
{
    public static float Get(string name) => Platform.Backend.Stat(name);
    public static void Set(string name, float value) => Platform.Backend.SetStat(name, value);
    public static float Add(string name, float amount)
    {
        var value = Get(name) + amount;
        Set(name, value);
        return value;
    }
}

/// <summary>
/// Leaderboards (defined in Project Settings &gt; Platform). They may take a moment on a store, so they return tasks; in a routine, <c>await Wait.For(task)</c>:
/// <code>
/// await Wait.For(Leaderboards.Submit("Fastest Lap", seconds));
/// var top = Leaderboards.Top("Fastest Lap", 10);
/// await Wait.For(top);
/// foreach (var row in top.Result) Log($"{row.Rank}. {row.Player}: {row.Score}");
/// </code>
/// </summary>
public static class Leaderboards
{
    static LeaderboardDefinition Board(string name)
    {
        if (PlatformSettings.Current.Leaderboard(name) is { } board) return board;
        Achievements.WarnOnce($"There's no leaderboard \"{name}\" (add it in Project Settings > Platform). Treating it as higher-is-better.");
        return new LeaderboardDefinition { Name = name };
    }

    /// <summary>Records the player's score (kept only if better, if the board keeps the best). True if it went in.</summary>
    public static Task<bool> Submit(string board, double score) => Platform.Backend.SubmitScore(Board(board), score);

    /// <summary>The best <paramref name="count"/> rows.</summary>
    public static Task<IReadOnlyList<LeaderboardEntry>> Top(string board, int count = 10) => Platform.Backend.Scores(Board(board), 0, count, aroundPlayer: false);

    /// <summary>The player's row with up to <paramref name="range"/> on either side.</summary>
    public static Task<IReadOnlyList<LeaderboardEntry>> AroundPlayer(string board, int range = 4) => Platform.Backend.Scores(Board(board), -range, range, aroundPlayer: true);
}

/// <summary>
/// The Local backend: progress, stats and the player's own leaderboard scores in a file beside the saves (Saves.Root/Platform/GameId.json), written as
/// they change. Leaderboards hold this computer's scores only (one per player name).
/// </summary>
public sealed class LocalPlatform : IPlatformBackend
{
    sealed class Stored
    {
        public Dictionary<string, DateTime> Unlocked { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> Progress { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> Stats { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, double>> Boards { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly string _path;
    Stored _data;
    string? _presence;

    public LocalPlatform(PlatformSettings settings, string? folder = null)
    {
        var name = string.Concat((settings.GameId.Length > 0 ? settings.GameId : "Game").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        _path = Path.Combine(folder ?? Path.Combine(Saves.Root, "Platform"), name + ".json");
        _data = Read();
    }

    public string Name => "Local";
    public string PlayerName { get; set; } = Environment.UserName is { Length: > 0 } user ? user : "Player";
    public string PlayerId => "local:" + PlayerName;
    /// <summary>The presence text set last (nothing shows it on this computer).</summary>
    public string? Presence => _presence;

    Stored Read()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Warning($"Platform: couldn't read local progress ({e.Message}); starting afresh.");
            return new();
        }
    }

    void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warning($"Platform: couldn't save local progress ({e.Message})."); }
    }

    public bool IsUnlocked(string id) => _data.Unlocked.ContainsKey(id);
    public DateTime? UnlockedAt(string id) => _data.Unlocked.TryGetValue(id, out var when) ? when : null;

    public bool Unlock(string id)
    {
        if (!_data.Unlocked.TryAdd(id, DateTime.UtcNow)) return false;
        Write();
        return true;
    }

    public float Progress(string id) => _data.Progress.GetValueOrDefault(id);

    public void SetProgress(string id, float value, float goal)
    {
        _data.Progress[id] = value;
        Write();
    }

    public void Reset(string? id)
    {
        if (id is null) { _data.Unlocked.Clear(); _data.Progress.Clear(); }
        else { _data.Unlocked.Remove(id); _data.Progress.Remove(id); }
        Write();
    }

    public float Stat(string name) => _data.Stats.GetValueOrDefault(name);

    public void SetStat(string name, float value)
    {
        _data.Stats[name] = value;
        Write();
    }

    public Task<bool> SubmitScore(LeaderboardDefinition board, double score)
    {
        if (!_data.Boards.TryGetValue(board.Name, out var rows)) _data.Boards[board.Name] = rows = [];
        var better = !rows.TryGetValue(PlayerName, out var old) || !board.KeepBest || (board.HigherIsBetter ? score > old : score < old);
        if (better)
        {
            rows[PlayerName] = score;
            Write();
        }
        return Task.FromResult(better);
    }

    public Task<IReadOnlyList<LeaderboardEntry>> Scores(LeaderboardDefinition board, int from, int count, bool aroundPlayer)
    {
        var rows = _data.Boards.GetValueOrDefault(board.Name) ?? [];
        var ranked = (board.HigherIsBetter ? rows.OrderByDescending(r => r.Value) : rows.OrderBy(r => r.Value)).ThenBy(r => r.Key, StringComparer.Ordinal)
            .Select((r, i) => new LeaderboardEntry(i + 1, r.Key, r.Value, r.Key == PlayerName)).ToList();
        IReadOnlyList<LeaderboardEntry> result;
        if (aroundPlayer)
        {
            var me = ranked.FindIndex(r => r.IsYou);
            result = me < 0 ? [] : ranked.Skip(Math.Max(0, me + from)).Take(count - from + 1).ToList();
        }
        else result = ranked.Skip(from).Take(count).ToList();
        return Task.FromResult(result);
    }

    public void SetPresence(string? text) => _presence = text;
    public void Update() { }
    public void Dispose() { }
}

/// <summary>Small notes in the top-right corner of the game ("Achievement unlocked"), drawn over the UI for a few seconds each.</summary>
public static class Toasts
{
    readonly record struct Note(string Title, string Text, double Since);
    // Per thread, like the UI: the game unlocks and draws on its own thread (and tests on theirs don't see each other's notes).
    [ThreadStatic] static List<Note>? _notes;
    static List<Note> Notes => _notes ??= [];
    const double Seconds = 4;

    /// <summary>Takes every note down now.</summary>
    public static void Clear() => Notes.Clear();

    public static void Show(string title, string text)
    {
        lock (Notes) Notes.Add(new Note(title, text, RichText.Now));
    }

    internal static IReadOnlyList<(string Title, string Text)> Showing
    {
        get
        {
            lock (Notes)
            {
                Notes.RemoveAll(n => RichText.Now - n.Since > Seconds);
                return [.. Notes.Select(n => (n.Title, n.Text))];
            }
        }
    }

    internal static void Draw(IUIPainter painter, Vector2 screen)
    {
        List<Note> notes;
        lock (Notes)
        {
            Notes.RemoveAll(n => RichText.Now - n.Since > Seconds);
            notes = [.. Notes];
        }
        var scale = screen.Y / 1080f;
        var size = new Vector2(420, 84) * scale;
        var y = 24 * scale;
        foreach (var note in notes)
        {
            var age = RichText.Now - note.Since;
            // Slides in, waits, fades.
            var shown = (float)Math.Clamp(Math.Min(age / 0.25, (Seconds - age) / 0.5), 0, 1);
            if (shown <= 0) continue;
            var x = screen.X - (size.X + 24 * scale) * shown;
            var min = new Vector2(x, y);
            painter.Rect(min, min + size, new Vector4(0.07f, 0.08f, 0.11f, 0.92f * shown), 12 * scale);
            painter.Rect(min, min + new Vector2(6 * scale, size.Y), new Vector4(1f, 0.78f, 0.3f, shown), 3 * scale);
            painter.Text(min + new Vector2(22, 14) * scale, note.Title, 22 * scale, new Vector4(1f, 0.82f, 0.4f, shown));
            painter.Text(min + new Vector2(22, 44) * scale, note.Text, 28 * scale, new Vector4(1, 1, 1, shown));
            y += size.Y + 12 * scale;
        }
    }
}
