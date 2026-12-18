using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Geewiz.Core;

namespace Geewiz.Editor.Host.Platforms;

/// <summary>
/// The Steam backend for <see cref="Platform"/>: achievements, stats, leaderboards and rich presence through Valve's steam_api library, called through
/// its flat C API (so the same code runs on Windows, Linux and macOS). The library comes from the Steamworks SDK: put <c>steam_api64.dll</c>,
/// <c>libsteam_api.so</c> and/or <c>libsteam_api.dylib</c> in the project's <c>Steam/</c> folder (builds take it along). Steam must be running and own the
/// game (or the app id be Valve's test app, 480). If any of that is missing, the game keeps progress locally and says why.
/// </summary>
public sealed class SteamPlatform : IPlatformBackend
{
    /// <summary>The open project's folder (its Steam/ folder is searched for the library). Set by the host.</summary>
    public static string? ProjectRoot { get; set; }

    /// <summary>Why Steam couldn't start, the last time it was tried (null if it did, or wasn't tried).</summary>
    public static string? Problem { get; private set; }

    static string LibraryName => OperatingSystem.IsWindows() ? "steam_api64.dll" : OperatingSystem.IsMacOS() ? "libsteam_api.dylib" : "libsteam_api.so";

    /// <summary>Where the library is looked for: the project's Steam/ folder (and a per-platform folder in it), then beside the program.</summary>
    public static IEnumerable<string> SearchPaths()
    {
        var platform = OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osx" : "linux64";
        if (ProjectRoot is { } root)
        {
            yield return Path.Combine(root, "Steam", LibraryName);
            yield return Path.Combine(root, "Steam", platform, LibraryName);
        }
        yield return Path.Combine(AppContext.BaseDirectory, LibraryName);
    }

    /// <summary>Starts Steam for these settings, or explains in <see cref="Problem"/> and returns null (the game then keeps progress locally).</summary>
    public static IPlatformBackend? TryStart(PlatformSettings settings)
    {
        Problem = null;
        if (settings.SteamAppId <= 0) return Fail("set the game's Steam App Id in Project Settings > Platform (480 is Valve's test app)");
        var path = SearchPaths().FirstOrDefault(File.Exists);
        if (path is null)
            return Fail($"there's no {LibraryName} (from the Steamworks SDK's redistributable_bin) in the project's Steam/ folder");
        nint library;
        try { library = NativeLibrary.Load(path); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) { return Fail($"{path} couldn't be loaded ({e.Message})"); }
        var steam = new SteamPlatform(library);
        if (!steam.Start(settings.SteamAppId, out var why))
        {
            steam._library = 0;
            NativeLibrary.Free(library);
            return Fail(why);
        }
        Log.Info($"Platform: Steam, as {steam.PlayerName} (app {settings.SteamAppId}).");
        return steam;

        static IPlatformBackend? Fail(string why)
        {
            Problem = why;
            Log.Warning($"Platform: Steam isn't available: {why}.");
            return null;
        }
    }

    // ---------------------------------------------------------------- the library's functions

    nint _library;
    nint _stats, _friends, _user, _utils;

    nint F(string name) =>
        NativeLibrary.TryGetExport(_library, name, out var f) ? f : throw new EntryPointNotFoundException($"steam_api has no {name} (an older Steamworks SDK?)");

    nint Optional(string name) => NativeLibrary.TryGetExport(_library, name, out var f) ? f : 0;

    /// <summary>The newest of these interface accessors the library has, called.</summary>
    unsafe nint Interface(params string[] names)
    {
        foreach (var name in names)
            if (Optional(name) is var f and not 0) return ((delegate* unmanaged[Cdecl]<nint>)f)();
        return 0;
    }

    SteamPlatform(nint library) => _library = library;

    unsafe bool Start(int appId, out string why)
    {
        // Steam reads the app id from the environment (as steam_appid.txt would give it) when the game isn't launched by Steam.
        Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());
        why = "";
        bool started;
        if (Optional("SteamAPI_InitFlat") is var initFlat and not 0)
        {
            var message = stackalloc byte[1024];
            var result = ((delegate* unmanaged[Cdecl]<byte*, int>)initFlat)(message);
            started = result == 0;
            if (!started) why = $"Steam said: {Marshal.PtrToStringUTF8((nint)message)} (is the Steam client running, and does this account own app {appId}?)";
        }
        else if (Optional("SteamAPI_Init") is var init and not 0)
        {
            started = ((delegate* unmanaged[Cdecl]<byte>)init)() != 0;
            if (!started) why = $"SteamAPI_Init failed (is the Steam client running, and does this account own app {appId}?)";
        }
        else
        {
            why = "the library has neither SteamAPI_InitFlat nor SteamAPI_Init";
            return false;
        }
        if (!started) return false;
        _stats = Interface("SteamAPI_SteamUserStats_v013", "SteamAPI_SteamUserStats_v012", "SteamAPI_SteamUserStats_v011");
        _friends = Interface("SteamAPI_SteamFriends_v018", "SteamAPI_SteamFriends_v017");
        _user = Interface("SteamAPI_SteamUser_v023", "SteamAPI_SteamUser_v022", "SteamAPI_SteamUser_v021");
        _utils = Interface("SteamAPI_SteamUtils_v010", "SteamAPI_SteamUtils_v009");
        if (_stats == 0 || _friends == 0 || _user == 0 || _utils == 0)
        {
            why = "this steam_api is a version Geewiz doesn't know (use the Steamworks SDK 1.53 or newer)";
            ((delegate* unmanaged[Cdecl]<void>)F("SteamAPI_Shutdown"))();
            return false;
        }
        // Older SDKs need the stats asked for (newer ones fetch them by themselves).
        if (Optional("SteamAPI_ISteamUserStats_RequestCurrentStats") is var request and not 0) ((delegate* unmanaged[Cdecl]<nint, byte>)request)(_stats);
        _playerName = Utf8(((delegate* unmanaged[Cdecl]<nint, nint>)F("SteamAPI_ISteamFriends_GetPersonaName"))(_friends));
        _playerId = ((delegate* unmanaged[Cdecl]<nint, ulong>)F("SteamAPI_ISteamUser_GetSteamID"))(_user);
        return true;
    }

    static string Utf8(nint text) => Marshal.PtrToStringUTF8(text) ?? "";

    /// <summary>Text as Steam takes it: NUL-terminated UTF-8 (pin it with fixed for the call).</summary>
    static byte[] U(string text) => Encoding.UTF8.GetBytes(text + "\0");

    unsafe void StoreStats() => ((delegate* unmanaged[Cdecl]<nint, byte>)F("SteamAPI_ISteamUserStats_StoreStats"))(_stats);

    // ---------------------------------------------------------------- IPlatformBackend

    string _playerName = "";
    ulong _playerId;
    readonly Dictionary<string, float> _progress = new(StringComparer.OrdinalIgnoreCase);

    public string Name => "Steam";
    public string PlayerName => _playerName;
    public string PlayerId => _playerId.ToString();

    public unsafe bool IsUnlocked(string id)
    {
        byte achieved = 0;
        fixed (byte* name = U(id))
            return ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)F("SteamAPI_ISteamUserStats_GetAchievement"))(_stats, name, &achieved) != 0 && achieved != 0;
    }

    public unsafe DateTime? UnlockedAt(string id)
    {
        byte achieved = 0;
        uint time = 0;
        byte known;
        fixed (byte* name = U(id))
            known = ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, uint*, byte>)F("SteamAPI_ISteamUserStats_GetAchievementAndUnlockTime"))(_stats, name, &achieved, &time);
        return known != 0 && achieved != 0 && time != 0 ? DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime : null;
    }

    public unsafe bool Unlock(string id)
    {
        if (IsUnlocked(id)) return false;
        byte done;
        fixed (byte* name = U(id)) done = ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)F("SteamAPI_ISteamUserStats_SetAchievement"))(_stats, name);
        if (done == 0)
        {
            Log.Warning($"Steam: there's no achievement \"{id}\" in this app's Steamworks settings (or its stats haven't arrived yet).");
            return false;
        }
        StoreStats();
        return true;
    }

    public float Progress(string id) => _progress.GetValueOrDefault(id);

    public unsafe void SetProgress(string id, float value, float goal)
    {
        _progress[id] = value;
        // Steam's "x / y" note; the achievement itself is unlocked by Achievements at the goal.
        if (value < goal)
            fixed (byte* name = U(id)) ((delegate* unmanaged[Cdecl]<nint, byte*, uint, uint, byte>)F("SteamAPI_ISteamUserStats_IndicateAchievementProgress"))(_stats, name, (uint)value, (uint)goal);
    }

    public unsafe void Reset(string? id)
    {
        if (id is null) ((delegate* unmanaged[Cdecl]<nint, byte, byte>)F("SteamAPI_ISteamUserStats_ResetAllStats"))(_stats, 1);
        else fixed (byte* name = U(id)) ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)F("SteamAPI_ISteamUserStats_ClearAchievement"))(_stats, name);
        if (id is null) _progress.Clear(); else _progress.Remove(id);
        StoreStats();
    }

    // A stat is a float or an int in the app's Steamworks settings; try float, then int.
    public unsafe float Stat(string name)
    {
        float f = 0;
        int i = 0;
        fixed (byte* n = U(name))
        {
            if (((delegate* unmanaged[Cdecl]<nint, byte*, float*, byte>)F("SteamAPI_ISteamUserStats_GetStatFloat"))(_stats, n, &f) != 0) return f;
            if (((delegate* unmanaged[Cdecl]<nint, byte*, int*, byte>)F("SteamAPI_ISteamUserStats_GetStatInt32"))(_stats, n, &i) != 0) return i;
        }
        return 0;
    }

    public unsafe void SetStat(string name, float value)
    {
        bool done;
        fixed (byte* n = U(name))
            done = ((delegate* unmanaged[Cdecl]<nint, byte*, float, byte>)F("SteamAPI_ISteamUserStats_SetStatFloat"))(_stats, n, value) != 0
                   || ((delegate* unmanaged[Cdecl]<nint, byte*, int, byte>)F("SteamAPI_ISteamUserStats_SetStatInt32"))(_stats, n, (int)MathF.Round(value)) != 0;
        if (!done) Log.Warning($"Steam: there's no stat \"{name}\" in this app's Steamworks settings.");
        else StoreStats();
    }

    public unsafe void SetPresence(string? text)
    {
        fixed (byte* key = U("status")) fixed (byte* value = U(text ?? ""))
            ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)F("SteamAPI_ISteamFriends_SetRichPresence"))(_friends, key, value);
    }

    // ---------------------------------------------------------------- leaderboards (Steam answers later: polled in Update)

    /// <summary>Steam packs its callback structs to 8 bytes on Windows and 4 elsewhere.</summary>
    static bool Large => OperatingSystem.IsWindows();

    const int FindResult = 1104, ScoresDownloaded = 1105, ScoreUploaded = 1106;

    readonly List<(ulong Call, int Kind, int Size, Action<byte[]?> Done)> _pending = [];
    readonly Dictionary<string, Task<ulong>> _boards = new(StringComparer.OrdinalIgnoreCase);

    Task<T> Await<T>(ulong call, int kind, int size, Func<byte[], T> read, T failed)
    {
        var done = new TaskCompletionSource<T>();
        if (call == 0) done.SetResult(failed);
        else _pending.Add((call, kind, size, bytes => done.SetResult(bytes is null ? failed : read(bytes))));
        return done.Task;
    }

    unsafe Task<ulong> BoardOf(LeaderboardDefinition board)
    {
        if (_boards.TryGetValue(board.Name, out var known) && !(known.IsCompleted && known.Result == 0)) return known;
        // Sort: 1 ascending (lower is better), 2 descending. Display: 1 numeric.
        ulong call;
        fixed (byte* name = U(board.Name))
            call = ((delegate* unmanaged[Cdecl]<nint, byte*, int, int, ulong>)F("SteamAPI_ISteamUserStats_FindOrCreateLeaderboard"))(_stats, name, board.HigherIsBetter ? 2 : 1, 1);
        return _boards[board.Name] = Await(call, FindResult, Large ? 16 : 12, b => b[8] != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(b) : 0ul, 0ul);
    }

    /// <summary>Steam keeps whole numbers: a score is rounded (keep times in milliseconds, say).</summary>
    public async Task<bool> SubmitScore(LeaderboardDefinition board, double score)
    {
        var handle = await BoardOf(board);
        if (handle == 0) return false;
        var call = Upload(handle, board.KeepBest, (int)Math.Round(score));
        var changedAt = Large ? 20 : 16;
        return await Await(call, ScoreUploaded, Large ? 32 : 28, b => b[0] != 0 && b[changedAt] != 0, false);
    }

    // Upload method: 1 keep best, 2 force update.
    unsafe ulong Upload(ulong handle, bool keepBest, int score) =>
        ((delegate* unmanaged[Cdecl]<nint, ulong, int, int, int*, int, ulong>)F("SteamAPI_ISteamUserStats_UploadLeaderboardScore"))(_stats, handle, keepBest ? 1 : 2, score, null, 0);

    public async Task<IReadOnlyList<LeaderboardEntry>> Scores(LeaderboardDefinition board, int from, int count, bool aroundPlayer)
    {
        var handle = await BoardOf(board);
        if (handle == 0) return [];
        // Request: 0 global (ranks start..end, 1-based), 1 around the user (offsets).
        var (start, end) = aroundPlayer ? (from, count) : (from + 1, from + count);
        var call = Download(handle, aroundPlayer ? 1 : 0, start, end);
        return await Await<IReadOnlyList<LeaderboardEntry>>(call, ScoresDownloaded, Large ? 24 : 20, ReadEntries, []);
    }

    unsafe ulong Download(ulong handle, int request, int start, int end) =>
        ((delegate* unmanaged[Cdecl]<nint, ulong, int, int, int, ulong>)F("SteamAPI_ISteamUserStats_DownloadLeaderboardEntries"))(_stats, handle, request, start, end);

    unsafe IReadOnlyList<LeaderboardEntry> ReadEntries(byte[] result)
    {
        var entries = BinaryPrimitives.ReadUInt64LittleEndian(result.AsSpan(8));
        var count = BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(16));
        var rows = new List<LeaderboardEntry>(count);
        var entry = stackalloc byte[32];   // LeaderboardEntry_t: CSteamID, global rank, score, details count, UGC handle
        var get = ((delegate* unmanaged[Cdecl]<nint, ulong, int, byte*, int*, int, byte>)F("SteamAPI_ISteamUserStats_GetDownloadedLeaderboardEntry"));
        var nameOf = ((delegate* unmanaged[Cdecl]<nint, ulong, nint>)F("SteamAPI_ISteamFriends_GetFriendPersonaName"));
        for (int i = 0; i < count; i++)
        {
            if (get(_stats, entries, i, entry, null, 0) == 0) continue;
            var span = new ReadOnlySpan<byte>(entry, 32);
            var user = BinaryPrimitives.ReadUInt64LittleEndian(span);
            rows.Add(new LeaderboardEntry(BinaryPrimitives.ReadInt32LittleEndian(span[8..]), Utf8(nameOf(_friends, user)), BinaryPrimitives.ReadInt32LittleEndian(span[12..]), user == _playerId));
        }
        return rows;
    }

    public unsafe void Update()
    {
        if (_library == 0) return;
        ((delegate* unmanaged[Cdecl]<void>)F("SteamAPI_RunCallbacks"))();
        if (_pending.Count == 0) return;
        var completed = ((delegate* unmanaged[Cdecl]<nint, ulong, byte*, byte>)F("SteamAPI_ISteamUtils_IsAPICallCompleted"));
        var result = ((delegate* unmanaged[Cdecl]<nint, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ISteamUtils_GetAPICallResult"));
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (call, kind, size, done) = _pending[i];
            byte failed = 0;
            if (completed(_utils, call, &failed) == 0) continue;
            _pending.RemoveAt(i);
            var bytes = new byte[size];
            fixed (byte* b = bytes)
                done(failed == 0 && result(_utils, call, b, size, kind, &failed) != 0 && failed == 0 ? bytes : null);
        }
    }

    public unsafe void Dispose()
    {
        if (_library == 0) return;
        ((delegate* unmanaged[Cdecl]<void>)F("SteamAPI_Shutdown"))();
        foreach (var (_, _, _, done) in _pending) done(null);
        _pending.Clear();
        NativeLibrary.Free(_library);
        _library = 0;
    }
}
