using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>File > Build Game and the player that runs a built game.</summary>
public class GameBuildTests
{
    [Fact]
    public void StandaloneUsesPrivateHost()
    {
        var (dir,project,engine)=Setup();
        using var cleanup=dir;
        var path=GameBuilder.Build(project,"Test Player","Assets/Scenes/Main.scene",
            Path.Combine(dir.Path,"Out"),engine,selfContained:true);
        var command=GameBuilder.LaunchCommand(path);
        Assert.True(File.Exists(command.File));
        Assert.StartsWith(Path.Combine(path,"Runtime"),command.File);
        Assert.True(Directory.Exists(Path.Combine(path,"Runtime","shared","Microsoft.NETCore.App")));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(path,"Engine"),"glslangValidator*"));
    }

    [Fact]
    public void StandaloneKeepsPackagedCompilers()
    {
        var (dir, project, engine) = Setup();
        using var cleanup = dir;
        var tools = new[] { "glslangValidator", "glslc" }
            .Select(name => OperatingSystem.IsWindows() ? name + ".exe" : name).ToArray();
        foreach (var tool in tools) File.WriteAllText(Path.Combine(engine, tool), "packaged");
        var path = GameBuilder.Build(project, "Player", null, Path.Combine(dir.Path, "Out"), engine, selfContained: true);
        foreach (var tool in tools) Assert.Equal("packaged", File.ReadAllText(Path.Combine(path, "Engine", tool)));
    }

    [Fact]
    public void MissingEnginePreservesPreviousBuild()
    {
        var (dir,project,engine)=Setup();
        using var cleanup=dir;
        var output=Path.Combine(dir.Path,"Output");
        var path=GameBuilder.Build(project,"Player",null,output,engine);
        Assert.Throws<DirectoryNotFoundException>(()=>GameBuilder.Build(project,"Player",null,output,Path.Combine(dir.Path,"missing")));
        Assert.True(File.Exists(Path.Combine(path,"Game","project.json")));
        Assert.Single(Directory.GetDirectories(output));
    }

    static (TempDir Dir, string Project, string Engine) Setup()
    {
        var dir = new TempDir();
        dir.Write("Project/project.json", "{\"format\":1,\"name\":\"My Game\",\"id\":\"00000000000000000000000000000001\"}");
        dir.Write("Project/Assets/Scenes/Main.scene", "scene");
        dir.Write("Project/Assets/Scenes/Level 2.scene", "scene2");
        dir.Write("Project/Assets/Scripts/Player.cs", "void Update() {}");
        dir.Write("Project/Assets/Editor/Tool.cs", "editor only");
        dir.Write("Project/Assets/Textures/Grass.png", "png");
        dir.Write("Project/ProjectSettings/Physics.json", "{}");
        dir.Write("Project/Builds/Old/stale.txt", "an earlier build");
        dir.Write("Project/.git/config", "git");
        dir.Write("Project/Assets/.DS_Store", "junk");
        dir.Write("Engine/Geewiz.Editor.dll", "dll");
        dir.Write("Engine/Geewiz.Editor.pdb", "symbols");
        dir.Write("Engine/runtimes/osx/native/libglfw.dylib", "native");
        dir.Write("Engine/Extensions/Mine/Mine.dll", "an editor add-on");
        return (dir, Path.Combine(dir.Path, "Project"), Path.Combine(dir.Path, "Engine"));
    }

    [Fact]
    public void Build_MakesAnEngineFolder_AGameFolder_AndLaunchers()
    {
        var (dir, project, engine) = Setup();
        using var _ = dir;
        var output = Path.Combine(dir.Path, "Out");
        var folder = GameBuilder.Build(project, "My Game", "Assets/Scenes/Level 2.scene", output, engine);

        Assert.Equal(Path.Combine(output, "My Game"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "Engine/Geewiz.Editor.dll")));
        Assert.True(File.Exists(Path.Combine(folder, "Engine/runtimes/osx/native/libglfw.dylib")));
        Assert.False(File.Exists(Path.Combine(folder, "Engine/Geewiz.Editor.pdb"))); // symbols stay behind
        Assert.False(Directory.Exists(Path.Combine(folder, "Engine/Extensions")));

        Assert.True(File.Exists(Path.Combine(folder, "Game/Assets/Scenes/Main.scene")));
        Assert.True(File.Exists(Path.Combine(folder, "Game/Assets/Scripts/Player.cs")));
        Assert.True(File.Exists(Path.Combine(folder, "Game/Assets/Textures/Grass.png")));
        Assert.True(File.Exists(Path.Combine(folder, "Game/ProjectSettings/Physics.json")));
        Assert.True(File.Exists(Path.Combine(folder, "Game/project.json")));
        Assert.False(Directory.Exists(Path.Combine(folder, "Game/Assets/Editor"))); // editor scripts aren't the game
        Assert.False(Directory.Exists(Path.Combine(folder, "Game/Builds")));
        Assert.False(Directory.Exists(Path.Combine(folder, "Game/.git")));
        Assert.False(File.Exists(Path.Combine(folder, "Game/Assets/.DS_Store")));

        Assert.Equal("Assets/Scenes/Level 2.scene", BuildSettings.Load(Path.Combine(folder, "Game")).StartScene);
        Assert.True(File.Exists(Path.Combine(folder, GameBuilder.Marker)));
        Assert.True(File.Exists(Path.Combine(folder, "README.txt")));
        Assert.True(File.Exists(Path.Combine(project, "Assets/Editor/Tool.cs"))); // the project itself is untouched
    }

    [Fact]
    public void Launchers_RunThePlayerOnTheGame()
    {
        var (dir, project, engine) = Setup();
        using var _ = dir;
        var folder = GameBuilder.Build(project, "My Game", null, Path.Combine(dir.Path, "Out"), engine);

        var mac = File.ReadAllText(Path.Combine(folder, "Play My Game.command"));
        Assert.StartsWith("#!/bin/bash", mac);
        Assert.Contains("--player \"Game\"", mac);
        Assert.Contains("Engine/", mac);
        Assert.Contains(".dll", mac);
        Assert.Contains(".NET", mac); // says what's missing when there's no runtime
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(Path.Combine(folder, "Play My Game.command")).HasFlag(UnixFileMode.UserExecute));

        var windows = File.ReadAllText(Path.Combine(folder, "Play My Game.bat"));
        Assert.Contains("--player", windows);
        Assert.Contains("\r\n", windows);
    }

    [Fact]
    public void TheMacApp_IsADoubleClickableBundle_ThatFindsDotnetAndRunsThePlayer()
    {
        var (dir, project, engine) = Setup();
        using var _ = dir;
        var folder = GameBuilder.Build(project, "My Game", null, Path.Combine(dir.Path, "Out"), engine);

        var plist = File.ReadAllText(Path.Combine(folder, "My Game.app/Contents/Info.plist"));
        Assert.Contains("<key>CFBundleExecutable</key><string>launch</string>", plist);
        Assert.Contains("com.geewiz.game.mygame", plist);
        Assert.Contains("<key>CFBundlePackageType</key><string>APPL</string>", plist);

        var launcher = Path.Combine(folder, "My Game.app/Contents/MacOS/launch");
        var script = File.ReadAllText(launcher);
        Assert.StartsWith("#!/bin/bash", script);
        Assert.Contains("--player \"$BASE/Game\"", script);
        Assert.Contains("$BASE/Engine/", script);
        Assert.Contains("/usr/local/share/dotnet/dotnet", script); // Finder starts apps with almost no PATH
        Assert.Contains("display dialog", script); // and says so when .NET is missing
        Assert.DoesNotContain("\r", script);
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(launcher).HasFlag(UnixFileMode.UserExecute));
        Assert.Contains("My Game.app", File.ReadAllText(Path.Combine(folder, "README.txt")));
    }

    [Fact]
    public void RunningABuild_UsesThePlayerFlagOnItsGameFolder()
    {
        var (file, arguments) = GameBuilder.LaunchCommand("/builds/My Game", dotnet: "/usr/bin/dotnet");
        Assert.Equal("/usr/bin/dotnet", file);
        Assert.EndsWith(".dll", arguments[0]);
        Assert.Contains(Path.Combine("/builds/My Game", "Engine"), arguments[0]);
        Assert.Equal(["--player", Path.Combine("/builds/My Game", "Game")], arguments[1..]);
    }

    [Fact]
    public void BuildingAgain_ReplacesTheOldBuild_ButNeverAFolderItDidNotMake()
    {
        var (dir, project, engine) = Setup();
        using var _ = dir;
        var output = Path.Combine(dir.Path, "Out");
        var folder = GameBuilder.Build(project, "My Game", null, output, engine);
        File.WriteAllText(Path.Combine(folder, "Game/leftover.txt"), "x");
        GameBuilder.Build(project, "My Game", null, output, engine);
        Assert.False(File.Exists(Path.Combine(folder, "Game/leftover.txt")));

        Directory.CreateDirectory(Path.Combine(output, "Mine"));
        File.WriteAllText(Path.Combine(output, "Mine", "precious.txt"), "someone's files");
        var error = Assert.Throws<InvalidOperationException>(() => GameBuilder.Build(project, "Mine", null, output, engine));
        Assert.Contains("isn't a Geewiz build", error.Message);
        Assert.True(File.Exists(Path.Combine(output, "Mine", "precious.txt")));
    }

    [Fact]
    public void ABuildFolder_CannotSwallowTheProject()
    {
        var (dir, project, engine) = Setup();
        using var _ = dir;
        Assert.Throws<InvalidOperationException>(() => GameBuilder.Build(project, "Project", null, dir.Path, engine));
    }

    [Fact]
    public void Names_AreMadeSafeForFolders()
    {
        Assert.Equal("My Game", GameBuilder.SafeName("My Game"));
        Assert.Equal("a b", GameBuilder.SafeName("a/b"));
        Assert.Equal("Game", GameBuilder.SafeName("  "));
    }

    [Fact]
    public void BuildSettings_SaveLoad_AndBrokenFilesStartInMain()
    {
        using var dir = new TempDir();
        new BuildSettings { StartScene = "Assets/Scenes/Title.scene" }.Save(dir.Path);
        Assert.Equal("Assets/Scenes/Title.scene", BuildSettings.Load(dir.Path).StartScene);
        File.WriteAllText(Path.Combine(dir.Path, BuildSettings.File), "{ nope");
        Assert.Null(BuildSettings.Load(dir.Path).StartScene);
        Assert.Null(BuildSettings.Load(Path.Combine(dir.Path, "missing")).StartScene);
    }

    // ---------------------------------------------------------------- the player

    [Fact]
    public void ThePlayerFlag_RunsAGame_WithItsOwnSettings_AndNeverSavesTheWorkspace()
    {
        var player = EditorOptions.Parse(["--player", "Game"]);
        Assert.True(player.Player);
        Assert.Equal(Path.GetFullPath("Game"), player.ProjectPath);
        Assert.EndsWith(Path.Combine("Geewiz", "Player"), player.SettingsDirectory);
        Assert.False(player.SaveWorkspaceOnExit);

        var custom = EditorOptions.Parse(["--player", "--settings-dir", "/tmp/gw-player", "Game"]);
        Assert.Equal(Path.GetFullPath("/tmp/gw-player"), custom.SettingsDirectory);

        var editor = EditorOptions.Parse(["Game"]);
        Assert.False(editor.Player);
        Assert.Equal(EditorOptions.DefaultSettingsDirectory, editor.SettingsDirectory);
    }

    [Fact]
    public void ThePlayer_StartsOnceTheProjectIsOpen_AndItsScriptsAreCompiled()
    {
        Assert.False(PlayerMode.ReadyToStart(projectOpen: false, scriptsKnown: false, scriptsBusy: false));
        Assert.False(PlayerMode.ReadyToStart(projectOpen: true, scriptsKnown: false, scriptsBusy: false));
        Assert.False(PlayerMode.ReadyToStart(projectOpen: true, scriptsKnown: true, scriptsBusy: true));
        Assert.True(PlayerMode.ReadyToStart(projectOpen: true, scriptsKnown: true, scriptsBusy: false));
    }

    [Fact]
    public void TheGameView_HasNoHeader_InAPlayer()
    {
        static List<string> Drawn(bool player)
        {
            var editor = new EditorContext { IsPlayer = player };
            new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
            var gui = new FakeGui();
            editor.Panels.Open("geewiz.game").OnGui(gui);
            return gui.Drawn;
        }
        var normal = Drawn(false);
        Assert.True(normal.Any(d => d.StartsWith("Showing ")), string.Join(" | ", normal));
        Assert.DoesNotContain(Drawn(true), d => d.StartsWith("Showing"));
    }
}
