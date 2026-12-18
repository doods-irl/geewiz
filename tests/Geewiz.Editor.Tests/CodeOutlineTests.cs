using Geewiz.Editor.Text;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public class CodeOutlineTests
{
    [Fact]
    public void AClassFreeScript_ListsItsFieldsAndFunctions()
    {
        var symbols = ScriptOutline.Of("""
            float speed = 3, turn = 1;
            Color tint = Color.Hex("#fff");

            void Update()
            {
                var local = 1; // not a field
            }

            int Twice(int x) => x * 2;
            """);
        Assert.Equal(["speed", "turn", "tint", "Update", "Twice"], symbols.Select(s => s.Name));
        Assert.Equal(OutlineKind.Field, symbols[0].Kind);
        var twice = symbols.Single(s => s.Name == "Twice");
        Assert.Equal((OutlineKind.Method, 8, 4), (twice.Kind, twice.Line, twice.Column));
        Assert.Equal("int Twice(int x)", twice.Detail);
    }

    [Fact]
    public void Classes_ListTheirMembers_Nested()
    {
        var symbols = ScriptOutline.Of("""
            namespace Game;
            public class Door : Script
            {
                public float Speed { get; set; }
                event Action? Opened;
                public Door() { }
                enum State { Shut, Open }
                void Open() { }
            }
            """);
        Assert.Equal(["Door", "Speed", "Opened", "Door", "State", "Shut", "Open", "Open"], symbols.Select(s => s.Name));
        Assert.Equal(0, symbols[0].Depth);
        Assert.Equal(1, symbols[1].Depth);
        Assert.Equal(2, symbols.Single(s => s.Name == "Shut").Depth);
        Assert.Equal("class Door", symbols[0].Detail);
        Assert.Equal(OutlineKind.Constructor, symbols[3].Kind);
    }

    [Fact]
    public void BrokenCode_StillGivesWhatItCan()
    {
        var symbols = ScriptOutline.Of("void Start() {\n  if (x \nvoid Update() { }\nlayout { \"Title\" title }\n");
        Assert.Contains(symbols, s => s.Name == "Start");
    }
}
