using System.Numerics;
using System.Text.Json;
using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Text;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>Whole-number vectors (Vector2Int, Vector3Int) and the game-flavoured members on .NET's vectors (Vector3.Up, v.Normalized, rotation.Forward).</summary>
public sealed class VectorIntTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Arithmetic_IsWholeNumbers_AndTurnsIntoFloatsWhenScaledByOne()
    {
        var a = new Vector2Int(3, 4);
        Assert.Equal(new Vector2Int(4, 6), a + new Vector2Int(1, 2));
        Assert.Equal(new Vector2Int(6, 8), a * 2);
        Assert.Equal(new Vector2(1.5f, 2), a * 0.5f);
        Assert.Equal(new Vector2Int(1, 2), a / 2);
        Assert.Equal(5f, a.Length());
        Assert.Equal(7, a.ManhattanLength());
        Assert.Equal(4, a.ChebyshevLength());
        Vector2 asFloats = a;
        Assert.Equal(new Vector2(3, 4), asFloats);
        var (x, y) = a;
        Assert.Equal((3, 4), (x, y));
        Assert.Equal(new Vector3Int(1, 0, 0), Vector3Int.Cross(Vector3Int.UnitY, Vector3Int.UnitZ));
        Assert.Equal(new Vector3Int(3, 4, 0), (Vector3Int)a);
    }

    [Fact]
    public void Floor_FindsTheCellAPointIsIn_EvenBelowZero()
    {
        Assert.Equal(new Vector2Int(-1, 0), Vector2Int.Floor(new Vector2(-0.5f, 0.5f)));
        Assert.Equal(new Vector3Int(-1, 2, 0), Vector3Int.Floor(new Vector3(-0.1f, 4.5f, 1.9f), cellSize: 2));
        Assert.Equal(new Vector3Int(-1, 2, 0), new Vector3(-0.6f, 2.4f, 0.4f).RoundToInt());
    }

    [Fact]
    public void Range_AndDirections_WalkAGrid()
    {
        var cells = Vector2Int.Range(new(0, 0), new(3, 2)).ToList();
        Assert.Equal(6, cells.Count);
        Assert.Equal(new Vector2Int(2, 1), cells[^1]);
        Assert.Equal(4, Vector2Int.Directions4.Distinct().Count());
        Assert.Equal(8, Vector2Int.Directions8.Distinct().Count());
        Assert.All(Vector3Int.Directions6, d => Assert.Equal(1, d.ManhattanLength()));
        Assert.Equal(27, Vector3Int.Range(-Vector3Int.One, new(2, 2, 2)).Count());
    }

    [Fact]
    public void AsKeys_EqualCellsAreTheSameKey()
    {
        var seen = new HashSet<Vector3Int> { new(1, 2, 3), new(1, 2, 3), new(3, 2, 1) };
        Assert.Equal(2, seen.Count);
        Assert.True(new Vector2Int(1, 2) == new Vector2Int(1, 2));
        Assert.Equal("(1, 2, 3)", new Vector3Int(1, 2, 3).ToString());
    }

    [Fact]
    public void Scenes_SaveThemAsXYZ_AndReadThemBack()
    {
        var options = SceneFile.Options;
        var json = JsonSerializer.Serialize(new Vector3Int(4, -5, 6), options);
        Assert.Contains("\"x\": 4", json);
        Assert.Equal(new Vector3Int(4, -5, 6), JsonSerializer.Deserialize<Vector3Int>(json, options));
        Assert.Equal(new Vector2Int(7, 8), JsonSerializer.Deserialize<Vector2Int>("""{ "x": 7, "y": 8 }""", options));
    }

    sealed class Board { public Vector2Int Size = new(8, 8); public Vector3Int Chunk; }

    [Fact]
    public void TheInspector_EditsThem()
    {
        var members = ReflectionInspector.Members(typeof(Board));
        Assert.All(members, m => Assert.True(ReflectionInspector.CanEdit(m), m.Name));
        var gui = new FakeGui();
        var size = new Vector2Int(8, 8);
        Assert.False(gui.Vector2IntField("Size", ref size));   // (the fake draws without changing anything)
        Assert.Contains("Size", gui.Drawn);
    }

    [Fact]
    public void ExtensionMembers_ReadLikeUnitysButStayDotNetTypes()
    {
        Assert.Equal(-Vector3.UnitZ, Vector3.Forward);
        Assert.Equal(Vector3.UnitY, Vector3.Up);
        Assert.Equal(Vector2.UnitX, Vector2.Right);
        Assert.Equal(Vector3.Zero, Vector3.Zero.Normalized);
        Assert.Equal(1f, new Vector3(3, 4, 0).Normalized.Length(), 5);
        Assert.Equal(new Vector3(1, 0, 3), new Vector3(1, 2, 3).Flat);
        Assert.Equal(new Vector3(1, 9, 3), new Vector3(1, 2, 3).WithY(9));
        Assert.Equal(new Vector2(1, 3), new Vector3(1, 2, 3).XZ);
        Assert.Equal(new Vector3(1, 0, 2), new Vector2(1, 2).OnGround());
        Assert.Equal(90f, Vector2.Up.Angle, 3);
        var turned = Quaternion.Euler(0, 90, 0);
        Assert.True(Vector3.Distance(turned.Forward, Quaternions.Forward(turned)) < 1e-5f);
        Assert.True(Vector3.Distance(Quaternion.Identity.Forward, Vector3.Forward) < 1e-6f);
        Assert.Equal(1f, Vector3.Distance(Vector3.Zero, Vector3.Zero.DirectionTo(Vector3.Up) * 1), 5);
    }

    static ScriptCompiler GameCompiler() => new([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game);

    [Fact]
    public void GameScripts_UseThemWithoutAnyUsing()
    {
        var file = _dir.Write("Walker.cs", """
            Vector2Int cell = new(2, 3);
            Vector3Int chunk;

            void Update()
            {
                var ahead = Quaternion.Euler(Rotation).Forward.Flat.Normalized * Time.Delta;
                Position += ahead.WithY(0) + Vector3.Up * 0;
                cell += Vector2Int.Right;
                chunk = Position.FloorToInt();
                Vector3 centre = chunk;
                var q = Quaternion.Euler(0, cell.X, 0);
            }
            """);
        var result = GameCompiler().Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void TheScriptEditor_SuggestsTheExtensionMembers()
    {
        var code = """
            void Update()
            {
                var v = Position;
                v.|
            }
            """;
        var caret = code.IndexOf('|');
        code = code.Remove(caret, 1);
        var line = code[..caret].Count(c => c == '\n');
        var column = caret - (code.LastIndexOf('\n', caret - 1) + 1);
        var file = _dir.Write("Mover.cs", code);
        var labels = GameCompiler().Analyze([file]).Complete(file, line, column)?.Items.Select(i => i.Label).ToArray() ?? [];
        Assert.Contains("Normalized", labels);
        Assert.Contains("WithY", labels);
    }
}
