using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host.Platforms;

namespace Geewiz.Editor.Tests;

/// <summary>Achievements without a script, the player's list of them, saved games in a store's cloud, and the Steam backend against a stand-in library.</summary>
[Collection("Platform")]
public sealed class SteamAndAchievementTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly PlatformSettings _previous = PlatformSettings.Current;
    readonly string _root = Saves.Root;

    public SteamAndAchievementTests()
    {
        PlatformSettings.Current = new PlatformSettings
        {
            GameId = "Test Game",
            Achievements =
            [
                new() { Id = "FIRST_STEPS", Name = "First Steps", Description = "Walk a bit" },
                new() { Id = "COLLECTOR", Name = "Collector", Description = "Find five shells", Goal = 5, Stat = "Shells" },
                new() { Id = "SECRET", Name = "The Secret", Description = "Found it", Hidden = true },
            ],
            Dlc = [new() { Name = "Winter Pack", SteamAppId = 1001 }, new() { Name = "Summer Pack", SteamAppId = 1002, HaveWhenLocal = false }],
        };
        Platform.Use(new LocalPlatform(PlatformSettings.Current, Path.Combine(_dir.Path, "Progress")));
        Saves.Root = Path.Combine(_dir.Path, "Root");       // (nothing of the tests' goes among the player's own files)
        SavedGame.Folder = Path.Combine(_dir.Path, "Saves");
        Toasts.Clear();
    }

    public void Dispose()
    {
        Platform.Use(null);
        PlatformSettings.Current = _previous;
        SavedGame.DefaultFolder();
        Saves.Root = _root;
        _dir.Dispose();
    }

    [Fact]
    public void AnAchievementThatCountsAStat_MovesOnWithIt()
    {
        PlayerStats.Add("Shells", 3);
        Assert.Equal(3, Achievements.Get("COLLECTOR")!.Progress);
        Assert.False(Achievements.IsUnlocked("COLLECTOR"));
        PlayerStats.Add("shells", 0);
        PlayerStats.Add("Shells", 2);
        Assert.True(Achievements.IsUnlocked("COLLECTOR"));
        Achievements.Reset("COLLECTOR");
        PlayerStats.Add("Shells", 1);
        Assert.Equal((1, false), (Achievements.Progress("COLLECTOR"), Achievements.IsUnlocked("COLLECTOR")));
    }

    [Fact]
    public void AnAchievementAction_Works_OnEnter_OnClick_OnStart_AndOnGone()
    {
        var scene = new Scene();
        var gate = scene.Create("Gate");
        var reach = new AchievementAction { Achievement = "FIRST_STEPS" };
        gate.Add(reach);
        var (crate, player) = (scene.Create("Crate"), scene.Create("Player"));
        player.Tags.Add("Player");
        AchievementAction.Entered(gate, crate);
        Assert.False(Achievements.IsUnlocked("FIRST_STEPS"));       // not the player
        AchievementAction.Entered(gate, player);
        Assert.True(Achievements.IsUnlocked("FIRST_STEPS"));

        var button = scene.Create("Button");
        button.Add(new AchievementAction { Does = AchievementDoes.AddToStat, Stat = "Shells", When = AchievementWhen.OnClick, OnlyOnce = false });
        AchievementAction.ButtonClicked(button);
        AchievementAction.ButtonClicked(button);
        var there = scene.Create("There");
        there.Add(new AchievementAction { Does = AchievementDoes.AddToStat, Stat = "Shells", When = AchievementWhen.OnStart });
        AchievementAction.UpdateAll(scene);
        AchievementAction.UpdateAll(scene);
        Assert.Equal(3, PlayerStats.Get("Shells"));

        var foe = scene.Create("Foe");
        var health = new Health { Most = 10 };
        foe.Add(health);
        foe.Add(new AchievementAction { Achievement = "SECRET", When = AchievementWhen.OnGone });
        health.Hurt(500);
        Assert.True(Achievements.IsUnlocked("SECRET"));
    }

    [Fact]
    public void ThePlayersList_ShowsProgress_AndKeepsSecrets()
    {
        var scene = new Scene();
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        var list = scene.Create("List", canvas);
        list.Add(new UIAchievements());
        PlayerStats.Set("Shells", 2);
        Achievements.Unlock("FIRST_STEPS");
        Toasts.Clear();
        var painter = new PlacingPainter();
        UISystem.Draw(scene, new Vector2(1920, 1080), painter);
        var texts = painter.Texts.Select(t => t.Text).ToList();
        Assert.Contains("1 of 3", texts);
        Assert.Contains("2 / 5", texts);
        Assert.Contains("Hidden achievement", texts);
        Assert.DoesNotContain("The Secret", texts);
    }

    [Fact]
    public void Dlc_WithoutAStore_IsAsTheSettingsSay()
    {
        Assert.True(Dlc.Has("winter pack"));
        Assert.False(Dlc.Has("Summer Pack"));
        Assert.False(Dlc.Has("Never made"));
        Assert.False(Platform.OpenOverlay());
        Assert.False(Platform.OpenWebPage("https://example.com"));
    }

    [Fact]
    public void WhatIsWrongWithThePlatformPage_IsSaid()
    {
        var settings = new PlatformSettings { Achievements = [new() { Id = "A" }, new() { Id = "a" }, new() { Id = "B C" }, new() { Id = "D", Name = "Dee", Stat = "Shells" }] };
        var problems = ProjectSettingsPanel.PlatformProblems(settings).ToList();
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("no Goal", StringComparison.Ordinal));
    }

    [Fact]
    public void TheUploadScript_NamesTheDepot_AndRefusesWhatSteamWould()
    {
        var build = Path.Combine(_dir.Path, "Builds", "My Game");
        var settings = new PlatformSettings { SteamAppId = 1234, SteamUpload = new() { WindowsDepot = 1235, LinuxDepot = 1235, MacDepot = 1235, Branch = "beta" } };
        Assert.Contains("Build the game", SteamUpload.Problem(settings, build));
        Directory.CreateDirectory(build);
        Assert.Null(SteamUpload.Problem(settings, build));
        var (script, command) = SteamUpload.Write(settings, build, Path.Combine(_dir.Path, "Builds", "Steam"), "A \"first\" try");
        var text = File.ReadAllText(script);
        Assert.Contains("\"AppID\" \"1234\"", text);
        Assert.Contains("\"SetLive\" \"beta\"", text);
        Assert.Contains("\"1235\"", text);
        Assert.Contains("\"Desc\" \"A 'first' try\"", text);
        Assert.Equal(text.Count(c => c == '{'), text.Count(c => c == '}'));
        Assert.Contains(script, command);
        settings.SteamUpload.Branch = "default";
        Assert.Contains("default branch", SteamUpload.Problem(settings, build));
        settings.SteamAppId = 480;
        Assert.Contains("480", SteamUpload.Problem(settings, build));
    }

    static byte[] Save(string title, DateTime at) => JsonSerializer.SerializeToUtf8Bytes(new SavedData { Title = title, Scene = "Here", SavedUtc = at, Version = SavedData.Current }, SceneFile.Options);

    /// <summary>The stand-in, compiled into a project's Steam/ folder. Null where there is no C compiler to make it with.</summary>
    string? FakeLibrary()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/cc")) return null;
        var source = Path.Combine(Repo(), "tests", "Geewiz.Editor.Tests", "FakeSteam.c");
        var to = Path.Combine(_dir.Path, "Steam", "libsteam_api.so");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var cc = Process.Start(new ProcessStartInfo("/usr/bin/cc", ["-shared", "-fPIC", "-O1", "-w", "-o", to, source]) { RedirectStandardError = true })!;
        var said = cc.StandardError.ReadToEnd();
        cc.WaitForExit();
        Assert.True(cc.ExitCode == 0, said);
        return to;
    }

    static string Repo()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "tests", "Geewiz.Editor.Tests", "FakeSteam.c"))) return at.FullName;
        throw new DirectoryNotFoundException("the tests' folder");
    }

    [Fact]
    public unsafe void Steam_AgainstAStandIn_UnlocksCounts_KeepsSaves_AndHearsTheOverlay()
    {
        if (FakeLibrary() is not { } path) return;
        var (root, exit) = (SteamPlatform.ProjectRoot, SteamPlatform.Exit);
        var library = NativeLibrary.Load(path);     // (the same one the backend gets)
        nint F(string name) => NativeLibrary.GetExport(library, name);
        var exits = 0;
        try
        {
            SteamPlatform.ProjectRoot = _dir.Path;
            SteamPlatform.Exit = () => exits++;
            var settings = PlatformSettings.Current;
            (settings.Backend, settings.SteamAppId, settings.MustStartFromSteam) = (PlatformBackend.Steam, 1000, true);

            // Being worked on, the game isn't sent back to Steam; a built one is, before Steam's API starts.
            ((delegate* unmanaged[Cdecl]<int, void>)F("Fake_Restart"))(1);
            new Host.BuildSettings { Name = "Test Game" }.Save(_dir.Path);
            Assert.Null(SteamPlatform.TryStart(settings));
            Assert.Equal(1, exits);
            Assert.Equal(0, ((delegate* unmanaged[Cdecl]<int>)F("Fake_Initialised"))());
            File.Delete(Path.Combine(_dir.Path, Host.BuildSettings.File));

            var steam = SteamPlatform.TryStart(settings);
            Assert.NotNull(steam);
            Assert.Equal(1, exits);
            Platform.Use(steam);
            Assert.Equal("Tester", Platform.PlayerName);
            Assert.Equal("pt-BR", Platform.Language);
            Assert.True(Dlc.Has("Winter Pack"));
            Assert.False(Dlc.Has("Summer Pack"));
            Assert.Equal(["FIRST_STEPS", "COLLECTOR", "ONLY_ON_STEAM"], steam!.KnownAchievements!);

            Assert.True(Achievements.Unlock("FIRST_STEPS"));
            Assert.NotNull(Achievements.Get("FIRST_STEPS")!.UnlockedUtc);
            PlayerStats.Add("Shells", 4);
            Assert.False(Achievements.IsUnlocked("COLLECTOR"));
            PlayerStats.Add("Shells", 1);
            Assert.True(Achievements.IsUnlocked("COLLECTOR"));
            // Steam has it locked again, with the count still full here: the next shell unlocks it.
            fixed (byte* id = "COLLECTOR\0"u8) ((delegate* unmanaged[Cdecl]<nint, byte*, byte>)F("SteamAPI_ISteamUserStats_ClearAchievement"))(0, id);
            Assert.False(Achievements.IsUnlocked("COLLECTOR"));
            PlayerStats.Add("Shells", 1);
            Assert.True(Achievements.IsUnlocked("COLLECTOR"));
            Assert.Empty(Toasts.Showing);       // Steam shows its own

            // The overlay.
            Assert.True(Platform.OpenOverlay(OverlayPage.Achievements));
            Assert.Equal("achievements", Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint>)F("Fake_Dialog"))()));
            Assert.False(Platform.OpenWebPage("file:///etc/passwd"));
            var overlay = (delegate* unmanaged[Cdecl]<int, void>)F("Fake_Overlay");
            overlay(1);
            Platform.Update();
            Assert.True(Platform.OverlayOpen);
            overlay(0);
            Platform.Update();
            Assert.False(Platform.OverlayOpen);

            // An answer comes through the same queue. (This one says there is no such board.)
            settings.Leaderboards.Add(new() { Name = "Score" });
            var asked = Leaderboards.Top("Score");
            for (var i = 0; i < 5 && !asked.IsCompleted; i++) Platform.Update();
            Assert.True(asked.IsCompleted);

            // Saved games: the newer of two wins, either way; what only one side has goes to the other.
            Assert.True(steam.HasCloud);
            var day = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
            Directory.CreateDirectory(SavedGame.Folder);
            File.WriteAllBytes(Path.Combine(SavedGame.Folder, "Mine.save"), Save("only here", day));
            File.WriteAllBytes(Path.Combine(SavedGame.Folder, "Both.save"), Save("old", day));
            steam.WriteCloud("Both.save", Save("new", day.AddHours(1)));
            steam.WriteCloud("Theirs.save", Save("only there", day));
            steam.WriteCloud("../Escape.save", Save("bad", day));
            steam.WriteCloud("Broken.save", Encoding.UTF8.GetBytes("{ no"));
            Assert.Equal((2, 1), CloudSaves.Sync());
            Assert.Equal("new", SavedGame.Open("Both")!.Title);
            Assert.Equal("only there", SavedGame.Open("Theirs")!.Title);
            Assert.Contains("Mine.save", steam.CloudFiles);
            Assert.False(File.Exists(Path.Combine(_dir.Path, "Escape.save")));
            Assert.False(File.Exists(Path.Combine(SavedGame.Folder, "Broken.save")));
            Assert.True(File.Exists(Path.Combine(SavedGame.Folder, "Both.save.bak")));
            Assert.Equal((0, 0), CloudSaves.Sync());

            // Deleted here: gone there. Deleted on another computer: not sent up again.
            SavedGame.Delete("Mine");
            Assert.DoesNotContain("Mine.save", steam.CloudFiles);
            steam.DeleteCloud("Theirs.save");
            Assert.Equal((0, 0), CloudSaves.Sync());
            Assert.DoesNotContain("Theirs.save", steam.CloudFiles);
        }
        finally
        {
            Platform.Use(null);
            (SteamPlatform.ProjectRoot, SteamPlatform.Exit) = (root, exit);
            NativeLibrary.Free(library);
        }
    }
}
