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

    /// <summary>The open project is a built game's (a build writes down its name), not one being worked on.</summary>
    static bool IsBuiltGame => ProjectRoot is { } root && BuildSettings.Load(root).Name is not null;

    /// <summary>Ends the program (tests put something else here).</summary>
    internal static Action Exit { get; set; } = () => Environment.Exit(0);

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
        var steam = new SteamPlatform(library, settings);
        // A built game started by itself goes again from Steam, if the settings ask for that. (Before anything else: starting Steam's API here would look like Steam started it.)
        if (settings.MustStartFromSteam && IsBuiltGame && steam.StartsAgainFromSteam(settings.SteamAppId))
        {
            Log.Info("Platform: starting the game again from Steam.");
            Exit();
            steam._library = 0;
            return Fail("the game is starting again from Steam");
        }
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
    nint _stats, _friends, _user, _utils, _apps, _storage;
    readonly PlatformSettings _settings;
    int _pipe;
    bool _manual;
    // Steam keeps no progress towards an achievement (only stats): that is kept on this computer, for each Steam account by itself.
    LocalPlatform _here;

    nint F(string name) =>
        NativeLibrary.TryGetExport(_library, name, out var f) ? f : throw new EntryPointNotFoundException($"steam_api has no {name} (an older Steamworks SDK?)");

    nint Optional(string name) => NativeLibrary.TryGetExport(_library, name, out var f) ? f : 0;

    /// <summary>An interface by its accessor's name without the version: a library has only its own version of each, which its flat functions take.</summary>
    unsafe nint Interface(string name)
    {
        for (var version = 40; version > 0; version--)
            if (Optional($"SteamAPI_{name}_v{version:000}") is var f and not 0) return ((delegate* unmanaged[Cdecl]<nint>)f)();
        return 0;
    }

    SteamPlatform(nint library, PlatformSettings settings) => (_library, _settings, _here) = (library, settings, null!);

    unsafe bool StartsAgainFromSteam(int appId) => Optional("SteamAPI_RestartAppIfNecessary") is var f and not 0 && ((delegate* unmanaged[Cdecl]<uint, byte>)f)((uint)appId) != 0;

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
        _appId = appId;
        (_stats, _friends, _user, _utils) = (Interface("SteamUserStats"), Interface("SteamFriends"), Interface("SteamUser"), Interface("SteamUtils"));
        (_apps, _storage) = (Interface("SteamApps"), Interface("SteamRemoteStorage"));
        if (_stats == 0 || _friends == 0 || _user == 0 || _utils == 0)
        {
            why = "this steam_api is a version Geewiz doesn't know (use the Steamworks SDK 1.53 or newer)";
            ((delegate* unmanaged[Cdecl]<void>)F("SteamAPI_Shutdown"))();
            return false;
        }
        // Callbacks are taken one by one, so that the overlay opening is heard; a library that can't do that runs them itself.
        if (Optional("SteamAPI_ManualDispatch_Init") is var manual and not 0 && Optional("SteamAPI_GetHSteamPipe") is var pipe and not 0)
        {
            ((delegate* unmanaged[Cdecl]<void>)manual)();
            (_pipe, _manual) = (((delegate* unmanaged[Cdecl]<int>)pipe)(), true);
        }
        // Older SDKs need the stats asked for (newer ones fetch them by themselves).
        if (Optional("SteamAPI_ISteamUserStats_RequestCurrentStats") is var request and not 0) ((delegate* unmanaged[Cdecl]<nint, byte>)request)(_stats);
        _playerName = Utf8(((delegate* unmanaged[Cdecl]<nint, nint>)F("SteamAPI_ISteamFriends_GetPersonaName"))(_friends));
        _playerId = ((delegate* unmanaged[Cdecl]<nint, ulong>)F("SteamAPI_ISteamUser_GetSteamID"))(_user);
        _here = new LocalPlatform(_settings, Path.Combine(Saves.Root, "Platform", "Steam", PlayerId));
        return true;
    }

    static string Utf8(nint text) => Marshal.PtrToStringUTF8(text) ?? "";

    /// <summary>Text as Steam takes it: NUL-terminated UTF-8 (pin it with fixed for the call).</summary>
    static byte[] U(string text) => Encoding.UTF8.GetBytes(text + "\0");

    unsafe void StoreStats() => ((delegate* unmanaged[Cdecl]<nint, byte>)F("SteamAPI_ISteamUserStats_StoreStats"))(_stats);

    // ---------------------------------------------------------------- IPlatformBackend

    string _playerName = "";
    ulong _playerId;
    int _appId;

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

    public float Progress(string id) => _here.Progress(id);

    public unsafe void SetProgress(string id, float value, float goal)
    {
        _here.SetProgress(id, value, goal);
        // Steam's "x / y" note; the achievement itself is unlocked by Achievements at the goal.
        if (value < goal)
            fixed (byte* name = U(id)) ((delegate* unmanaged[Cdecl]<nint, byte*, uint, uint, byte>)F("SteamAPI_ISteamUserStats_IndicateAchievementProgress"))(_stats, name, (uint)value, (uint)goal);
    }

    public unsafe void Reset(string? id)
    {
        if (id is null) ((delegate* unmanaged[Cdecl]<nint, byte, byte>)F("SteamAPI_ISteamUserStats_ResetAllStats"))(_stats, 1);
        else fixed (byte* name = U(id)) ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)F("SteamAPI_ISteamUserStats_ClearAchievement"))(_stats, name);
        _here.Reset(id);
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

    // ---------------------------------------------------------------- the cloud, the overlay, what else is owned

    unsafe bool Ask(nint on, string function) => on != 0 && Optional(function) is var f and not 0 && ((delegate* unmanaged[Cdecl]<nint, byte>)f)(on) != 0;

    public bool HasCloud => Ask(_storage, "SteamAPI_ISteamRemoteStorage_IsCloudEnabledForAccount") && Ask(_storage, "SteamAPI_ISteamRemoteStorage_IsCloudEnabledForApp");

    public unsafe IReadOnlyList<string> CloudFiles
    {
        get
        {
            if (_storage == 0) return [];
            var count = ((delegate* unmanaged[Cdecl]<nint, int>)F("SteamAPI_ISteamRemoteStorage_GetFileCount"))(_storage);
            var name = (delegate* unmanaged[Cdecl]<nint, int, int*, nint>)F("SteamAPI_ISteamRemoteStorage_GetFileNameAndSize");
            var names = new List<string>();
            int size = 0;
            for (var i = 0; i < count; i++) if (Utf8(name(_storage, i, &size)) is { Length: > 0 } file) names.Add(file);
            return names;
        }
    }

    public unsafe byte[]? ReadCloud(string name)
    {
        if (_storage == 0) return null;
        fixed (byte* file = U(name))
        {
            var size = ((delegate* unmanaged[Cdecl]<nint, byte*, int>)F("SteamAPI_ISteamRemoteStorage_GetFileSize"))(_storage, file);
            if (size <= 0) return null;
            var content = new byte[size];
            fixed (byte* to = content)
                return ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, int>)F("SteamAPI_ISteamRemoteStorage_FileRead"))(_storage, file, to, size) == size ? content : null;
        }
    }

    public unsafe bool WriteCloud(string name, byte[] content)
    {
        if (_storage == 0 || content.Length == 0) return false;
        fixed (byte* file = U(name)) fixed (byte* from = content)
            return ((delegate* unmanaged[Cdecl]<nint, byte*, byte*, int, byte>)F("SteamAPI_ISteamRemoteStorage_FileWrite"))(_storage, file, from, content.Length) != 0;
    }

    public unsafe bool DeleteCloud(string name)
    {
        if (_storage == 0) return false;
        fixed (byte* file = U(name)) return ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)F("SteamAPI_ISteamRemoteStorage_FileDelete"))(_storage, file) != 0;
    }

    public bool OverlayOpen { get; private set; }

    public unsafe bool OpenOverlay(OverlayPage page)
    {
        if (!Ask(_utils, "SteamAPI_ISteamUtils_IsOverlayEnabled")) return false;
        if (page == OverlayPage.Store)
        {
            ((delegate* unmanaged[Cdecl]<nint, uint, int, void>)F("SteamAPI_ISteamFriends_ActivateGameOverlayToStore"))(_friends, (uint)_appId, 0);
            return true;
        }
        fixed (byte* dialog = U(page.ToString().ToLowerInvariant())) ((delegate* unmanaged[Cdecl]<nint, byte*, void>)F("SteamAPI_ISteamFriends_ActivateGameOverlay"))(_friends, dialog);
        return true;
    }

    public unsafe bool OpenWebPage(string url)
    {
        if (!Ask(_utils, "SteamAPI_ISteamUtils_IsOverlayEnabled")) return false;
        fixed (byte* page = U(url)) ((delegate* unmanaged[Cdecl]<nint, byte*, int, void>)F("SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage"))(_friends, page, 0);
        return true;
    }

    public unsafe bool? Owns(DlcDefinition dlc) =>
        _apps == 0 || dlc.SteamAppId <= 0 ? null : ((delegate* unmanaged[Cdecl]<nint, uint, byte>)F("SteamAPI_ISteamApps_BIsDlcInstalled"))(_apps, (uint)dlc.SteamAppId) != 0;

    public unsafe string? Language => _apps == 0 ? null : CodeOf(Utf8(((delegate* unmanaged[Cdecl]<nint, nint>)F("SteamAPI_ISteamApps_GetCurrentGameLanguage"))(_apps)));

    /// <summary>Steam's own names of languages, as the codes everything else uses.</summary>
    internal static string? CodeOf(string steam) => steam switch
    {
        "" => null, "english" => "en", "french" => "fr", "german" => "de", "spanish" => "es", "latam" => "es-419", "italian" => "it", "portuguese" => "pt", "brazilian" => "pt-BR", "russian" => "ru",
        "ukrainian" => "uk", "polish" => "pl", "czech" => "cs", "hungarian" => "hu", "romanian" => "ro", "bulgarian" => "bg", "greek" => "el", "turkish" => "tr", "arabic" => "ar", "dutch" => "nl",
        "danish" => "da", "swedish" => "sv", "norwegian" => "no", "finnish" => "fi", "japanese" => "ja", "koreana" => "ko", "schinese" => "zh-Hans", "tchinese" => "zh-Hant", "thai" => "th",
        "vietnamese" => "vi", "indonesian" => "id", _ => steam,
    };

    public unsafe IReadOnlyList<string>? KnownAchievements
    {
        get
        {
            var count = ((delegate* unmanaged[Cdecl]<nint, uint>)F("SteamAPI_ISteamUserStats_GetNumAchievements"))(_stats);
            var name = (delegate* unmanaged[Cdecl]<nint, uint, nint>)F("SteamAPI_ISteamUserStats_GetAchievementName");
            var names = new List<string>();
            for (var i = 0u; i < count; i++) names.Add(Utf8(name(_stats, i)));
            return names;
        }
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
        if (_manual) { Dispatch(); return; }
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

    const int CallCompleted = 703, OverlayActivated = 331;

    /// <summary>Takes what Steam has to say since the last frame, one thing after another.</summary>
    unsafe void Dispatch()
    {
        ((delegate* unmanaged[Cdecl]<int, void>)F("SteamAPI_ManualDispatch_RunFrame"))(_pipe);
        var next = (delegate* unmanaged[Cdecl]<int, byte*, byte>)F("SteamAPI_ManualDispatch_GetNextCallback");
        var free = (delegate* unmanaged[Cdecl]<int, void>)F("SteamAPI_ManualDispatch_FreeLastCallback");
        var result = (delegate* unmanaged[Cdecl]<int, ulong, byte*, int, int, byte*, byte>)F("SteamAPI_ManualDispatch_GetAPICallResult");
        // CallbackMsg_t: the user (4 bytes), which callback (4), its data (a pointer), how much of it (4).
        var message = stackalloc byte[32];
        var done = new List<(Action<byte[]?> Done, byte[]? Bytes)>();
        while (next(_pipe, message) != 0)
        {
            try
            {
                var kind = *(int*)(message + 4);
                var data = *(byte**)(message + 8);
                var size = *(int*)(message + 8 + sizeof(nint));
                if (kind == OverlayActivated && size >= 1) OverlayOpen = data[0] != 0;
                if (kind != CallCompleted || size < 16) continue;
                var call = *(ulong*)data;
                var at = _pending.FindIndex(p => p.Call == call);
                if (at < 0) continue;
                var waiting = _pending[at];
                _pending.RemoveAt(at);
                var bytes = new byte[waiting.Size];
                byte failed = 0;
                fixed (byte* to = bytes)
                    done.Add((waiting.Done, result(_pipe, call, to, waiting.Size, waiting.Kind, &failed) != 0 && failed == 0 ? bytes : null));
            }
            finally { free(_pipe); }
        }
        // (Once Steam's queue is let go of: what waited may ask for more.)
        foreach (var (tell, bytes) in done) tell(bytes);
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
