using System.Reflection;
using Geewiz.Core;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class CompileCacheTests : IDisposable
{
    readonly TempDir _dir = new();
    string Cache => Path.Combine(_dir.Path, "Library", "ScriptCache");

    public void Dispose() => _dir.Dispose();

    static ScriptCompiler Game() => new([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game) { Debuggable = true };

    [Fact]
    public void AnUnchangedBuild_IsLoadedNotCompiled_WithItsDebugPointsAndLayouts()
    {
        var mover = _dir.Write("Assets/Scripts/Mover.cs", "float speed = 3;\n\nlayout { \"Speed\" speed }\n\nvoid Update() { var x = speed * 2; }\n");
        var first = Game().Compile("Game", [mover], cacheFolder: Cache);
        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.False(first.FromCache);

        var second = Game().Compile("Game", [mover], cacheFolder: Cache);
        Assert.True(second.FromCache);
        Assert.True(second.Success);
        Assert.Equal(first.Image, second.Image);
        Assert.Equal(first.DebugPoints, second.DebugPoints);
        Assert.Equal(first.Layouts, second.Layouts);
        Assert.NotNull(Assembly.Load(second.Image!, second.Pdb).GetType("Mover"));
    }

    [Fact]
    public void ChangingAFile_OrTheDebugOption_CompilesAgain()
    {
        var mover = _dir.Write("Assets/Scripts/Mover.cs", "float speed = 3;\n");
        Game().Compile("Game", [mover], cacheFolder: Cache);
        File.WriteAllText(mover, "float speed = 4;\n");
        Assert.False(Game().Compile("Game", [mover], cacheFolder: Cache).FromCache);
        Assert.True(Game().Compile("Game", [mover], cacheFolder: Cache).FromCache);

        var plain = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game);
        Assert.False(plain.Compile("Game", [mover], cacheFolder: Cache).FromCache);
    }

    [Fact]
    public void FailedBuilds_AreNotKept()
    {
        var broken = _dir.Write("Assets/Scripts/Broken.cs", "void Update() { nope(); }\n");
        Assert.False(Game().Compile("Game", [broken], cacheFolder: Cache).Success);
        var again = Game().Compile("Game", [broken], cacheFolder: Cache);
        Assert.False(again.FromCache);
        Assert.Contains(again.Diagnostics, d => d.Severity == ScriptSeverity.Error);
    }

    [Fact]
    public void AHalfWrittenEntry_IsIgnored()
    {
        var mover = _dir.Write("Assets/Scripts/Mover.cs", "float speed = 3;\n");
        Game().Compile("Game", [mover], cacheFolder: Cache);
        File.WriteAllBytes(Path.Combine(Cache, "Game.dll"), [1, 2, 3]); // as if the power went mid-write...
        File.Delete(Path.Combine(Cache, "Game.key"));                     // ...before the key was written
        var result = Game().Compile("Game", [mover], cacheFolder: Cache);
        Assert.False(result.FromCache);
        Assert.True(result.Success);
    }
}
