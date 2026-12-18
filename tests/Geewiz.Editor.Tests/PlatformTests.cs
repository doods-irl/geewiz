using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Platform services: achievements, stats and leaderboards, on the Local backend (kept in a file), and how a store's backend plugs in.</summary>
[Collection("Platform")]   // PlatformSettings.Current and the backend are shared
public sealed class PlatformTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly PlatformSettings _previous = PlatformSettings.Current;

    public PlatformTests()
    {
        PlatformSettings.Current = new PlatformSettings
        {
            GameId = "Test Game",
            Achievements =
            [
                new() { Id = "FIRST_STEPS", Name = "First Steps", Description = "Walk a bit" },
                new() { Id = "COLLECTOR", Name = "Collector", Goal = 100 },
                new() { Id = "SECRET", Name = "The Secret", Description = "Found it", Hidden = true },
            ],
            Leaderboards = [new() { Name = "Score" }, new() { Name = "Fastest Lap", HigherIsBetter = false }],
        };
        Platform.Use(Fresh());
        Toasts.Clear();
    }

    LocalPlatform Fresh() => new(PlatformSettings.Current, _dir.Path);

    public void Dispose()
    {
        Platform.Use(null);
        PlatformSettings.Current = _previous;
        _dir.Dispose();
    }

    [Fact]
    public void Unlocking_HappensOnce_IsHeard_AndIsKeptForNextTime()
    {
        var heard = new List<string>();
        void Listen(AchievementState a) => heard.Add(a.Id);
        Achievements.Unlocked += Listen;
        try
        {
            Assert.True(Achievements.Unlock("first_steps"));   // ids aren't case-sensitive
            Assert.False(Achievements.Unlock("FIRST_STEPS"));
            Assert.Equal(["FIRST_STEPS"], heard);
        }
        finally { Achievements.Unlocked -= Listen; }
        Assert.True(Achievements.IsUnlocked("FIRST_STEPS"));
        Assert.NotNull(Achievements.Get("FIRST_STEPS")!.UnlockedUtc);
        Assert.True(File.Exists(Path.Combine(_dir.Path, "Test Game.json")));

        Platform.Use(Fresh());   // the game starts again
        Assert.True(Achievements.IsUnlocked("FIRST_STEPS"));
        Assert.False(Achievements.IsUnlocked("COLLECTOR"));
    }

    [Fact]
    public void HiddenOnes_StaySecret_UntilUnlocked()
    {
        var secret = Achievements.Get("SECRET")!;
        Assert.Equal("Hidden achievement", secret.ShownName);
        Assert.Equal("", secret.ShownDescription);
        Achievements.Unlock("SECRET");
        Assert.Equal("The Secret", Achievements.Get("SECRET")!.ShownName);
        Assert.Equal(["FIRST_STEPS", "COLLECTOR", "SECRET"], Achievements.All.Select(a => a.Id));
    }

    [Fact]
    public void Progress_OnlyGoesForward_AndUnlocksAtTheGoal()
    {
        Achievements.SetProgress("COLLECTOR", 40);
        Achievements.SetProgress("COLLECTOR", 10);
        Assert.Equal(40, Achievements.Progress("COLLECTOR"));
        Assert.False(Achievements.IsUnlocked("COLLECTOR"));
        Achievements.SetProgress("COLLECTOR", 130);
        Assert.True(Achievements.IsUnlocked("COLLECTOR"));
        Assert.Equal(100, Achievements.Progress("COLLECTOR"));

        Achievements.Reset("COLLECTOR");
        Assert.False(Achievements.IsUnlocked("COLLECTOR"));
        Assert.Equal(0, Achievements.Progress("COLLECTOR"));
    }

    [Fact]
    public void StatsAddUp_AndAreKept()
    {
        PlayerStats.Add("Shells", 3);
        Assert.Equal(5, PlayerStats.Add("Shells", 2));
        PlayerStats.Set("Distance", 12.5f);
        Platform.Use(Fresh());
        Assert.Equal(5, PlayerStats.Get("Shells"));
        Assert.Equal(12.5f, PlayerStats.Get("Distance"));
        Assert.Equal(0, PlayerStats.Get("Never"));
    }

    [Fact]
    public void Leaderboards_RankByTheirOrder_KeepingEachPlayersBest()
    {
        var local = Fresh();
        Platform.Use(local);
        foreach (var (who, lap) in new[] { ("Ana", 62.0), ("Ben", 58.5), ("Cal", 70.0), ("Dee", 59.0) })
        {
            local.PlayerName = who;
            Assert.True(Leaderboards.Submit("Fastest Lap", lap).Result);
        }
        local.PlayerName = "Ana";
        Assert.False(Leaderboards.Submit("Fastest Lap", 65).Result);   // slower: not kept
        Assert.True(Leaderboards.Submit("Fastest Lap", 57).Result);    // a best

        var top = Leaderboards.Top("Fastest Lap", 3).Result;
        Assert.Equal(["Ana", "Ben", "Dee"], top.Select(r => r.Player));
        Assert.Equal([1, 2, 3], top.Select(r => r.Rank));
        Assert.True(top[0].IsYou);

        local.PlayerName = "Dee";
        var around = Leaderboards.AroundPlayer("Fastest Lap", 1).Result;
        Assert.Equal(["Ben", "Dee", "Cal"], around.Select(r => r.Player));

        Leaderboards.Submit("Score", 10).Wait();
        Leaderboards.Submit("Score", 30).Wait();
        Assert.Equal(30, Leaderboards.Top("Score").Result.Single().Score);   // higher is better there
    }

    [Fact]
    public void ALocalUnlock_ShowsAToast_OverTheGame()
    {
        RichText.SetTestTime(1000);
        try
        {
            Achievements.Unlock("FIRST_STEPS");
            Assert.Contains(("Achievement unlocked", "First Steps"), Toasts.Showing);
            RichText.SetTestTime(1000.5);   // (it slides in)
            var painter = new PlacingPainter();
            UISystem.Draw(new Scene(), new Vector2(1920, 1080), painter);
            Assert.Contains(painter.Texts, t => t.Text == "First Steps");
            RichText.SetTestTime(1010);
            Assert.DoesNotContain(("Achievement unlocked", "First Steps"), Toasts.Showing);   // gone after a few seconds
        }
        finally { RichText.SetTestTime(null); }
    }

    sealed class FakeStore(PlatformSettings settings, string folder) : IPlatformBackend
    {
        readonly LocalPlatform _inner = new(settings, folder);
        public string Name => "Steam";
        public string PlayerName => "SteamUser";
        public string PlayerId => "7656";
        public bool IsUnlocked(string id) => _inner.IsUnlocked(id);
        public DateTime? UnlockedAt(string id) => _inner.UnlockedAt(id);
        public bool Unlock(string id) => _inner.Unlock(id);
        public float Progress(string id) => _inner.Progress(id);
        public void SetProgress(string id, float value, float goal) => _inner.SetProgress(id, value, goal);
        public void Reset(string? id) => _inner.Reset(id);
        public float Stat(string name) => _inner.Stat(name);
        public void SetStat(string name, float value) => _inner.SetStat(name, value);
        public Task<bool> SubmitScore(LeaderboardDefinition board, double score) => _inner.SubmitScore(board, score);
        public Task<IReadOnlyList<LeaderboardEntry>> Scores(LeaderboardDefinition board, int from, int count, bool aroundPlayer) => _inner.Scores(board, from, count, aroundPlayer);
        public void SetPresence(string? text) { }
        public int Updates;
        public void Update() => Updates++;
        public void Dispose() { }
    }

    [Fact]
    public void AStoresBackend_PlugsIn_AndWithoutOne_ProgressStaysLocal()
    {
        PlatformSettings.Current.Backend = PlatformBackend.Steam;
        Platform.Use(null);
        Assert.Equal("Local", Platform.Name);   // no Steam backend registered in this build

        FakeStore? store = null;
        Platform.Register(PlatformBackend.Steam, s => store = new FakeStore(s, _dir.Path));
        try
        {
            Platform.Use(null);
            Assert.Equal("Steam", Platform.Name);
            Assert.Equal("SteamUser", Platform.PlayerName);
            Achievements.Unlock("FIRST_STEPS");
            Assert.DoesNotContain(("Achievement unlocked", "First Steps"), Toasts.Showing);   // stores show their own
            Platform.Update();
            Assert.Equal(1, store!.Updates);
        }
        finally { Platform.Register(PlatformBackend.Steam, _ => null); }
    }

    [Fact]
    public void Steam_ExplainsWhyItCantStart_AndTheGameKeepsProgressLocally()
    {
        var steam = Geewiz.Editor.Host.Platforms.SteamPlatform.TryStart;
        var previousRoot = Geewiz.Editor.Host.Platforms.SteamPlatform.ProjectRoot;
        Geewiz.Editor.Host.Platforms.SteamPlatform.ProjectRoot = _dir.Path;
        Platform.Register(PlatformBackend.Steam, steam);
        try
        {
            var settings = new PlatformSettings { Backend = PlatformBackend.Steam };
            Assert.Null(steam(settings));
            Assert.Contains("App Id", Geewiz.Editor.Host.Platforms.SteamPlatform.Problem);

            settings.SteamAppId = 480;
            Assert.Null(steam(settings));
            Assert.Contains("Steam/ folder", Geewiz.Editor.Host.Platforms.SteamPlatform.Problem);
            Assert.Contains(Geewiz.Editor.Host.Platforms.SteamPlatform.SearchPaths(), p => p.StartsWith(Path.Combine(_dir.Path, "Steam"), StringComparison.Ordinal));

            // Not really a library: it fails to load, and says so.
            var bogus = Geewiz.Editor.Host.Platforms.SteamPlatform.SearchPaths().First();
            Directory.CreateDirectory(Path.GetDirectoryName(bogus)!);
            File.WriteAllBytes(bogus, [1, 2, 3, 4]);
            Assert.Null(steam(settings));
            Assert.Contains("couldn't be loaded", Geewiz.Editor.Host.Platforms.SteamPlatform.Problem);

            PlatformSettings.Current.Backend = PlatformBackend.Steam;
            PlatformSettings.Current.SteamAppId = 480;
            Platform.Use(null);
            Assert.Equal("Local", Platform.Name);   // (made from the settings: nothing unlocked here, so the player's real saves aren't touched)
            Assert.IsType<LocalPlatform>(Platform.Backend);
        }
        finally
        {
            Platform.Register(PlatformBackend.Steam, _ => null);
            Geewiz.Editor.Host.Platforms.SteamPlatform.ProjectRoot = previousRoot;
        }
    }

    [Fact]
    public void Settings_AreSaved_AndAProjectsNameIsItsDefaultGameId()
    {
        var root = Path.Combine(_dir.Path, "My Game");
        Directory.CreateDirectory(root);
        Assert.Equal("My Game", PlatformSettings.Load(root).GameId);
        PlatformSettings.Current.Save(root);
        var loaded = PlatformSettings.Load(root);
        Assert.Equal("Test Game", loaded.GameId);
        Assert.Equal(3, loaded.Achievements.Count);
        Assert.Equal(100, loaded.Achievement("collector")!.Goal);
        Assert.False(loaded.Leaderboard("Fastest Lap")!.HigherIsBetter);
        Assert.Contains("\"backend\": \"Local\"", File.ReadAllText(Path.Combine(root, PlatformSettings.File)));
    }
}
