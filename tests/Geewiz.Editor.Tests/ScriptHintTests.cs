using Geewiz;
using Geewiz.Core;
using Geewiz.Scripting;
using Xunit;

namespace Geewiz.Editor.Tests;

public class ScriptHintTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    IReadOnlyList<ScriptDiagnostic> Errors(string code)
    {
        var file = Path.Combine(_dir.Path, "Mover.cs");
        File.WriteAllText(file, code);
        var compiler = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game);
        return [.. compiler.Compile("Game", [file]).Diagnostics.Where(d => d.Severity == ScriptSeverity.Error)];
    }

    [Fact]
    public void AMisspeltName_SuggestsTheOneInScope()
    {
        var error = Errors("float speed = 2;\nvoid Update() { var x = sped * 2; }").Single();
        Assert.Equal("CS0103", error.Id);
        Assert.EndsWith("Did you mean speed?", error.Message);
    }

    [Fact]
    public void AMisspeltMember_SuggestsTheTypesOwn()
    {
        var error = Errors("void Update() { var p = Entity.Transform.Postion; }").Single();
        Assert.Equal("CS1061", error.Id);
        Assert.EndsWith("Did you mean Position?", error.Message);
    }

    [Fact]
    public void ADoubleWhereAFloatGoes_SaysToWriteF()
    {
        var error = Errors("float speed = 1.5;").Single();
        Assert.Contains("write 1.5f for a float", error.Message);
    }

    [Fact]
    public void Closest_KeepsToNearMisses()
    {
        Assert.Equal("Position", ScriptHints.Closest("Postion", ["Position", "Rotation", "Scale"]));
        Assert.Equal("Speed", ScriptHints.Closest("speed", ["Speed", "Spin"]));
        Assert.Null(ScriptHints.Closest("Banana", ["Position", "Rotation"]));
    }
}
