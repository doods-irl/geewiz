using Geewiz.Editor.Text;
namespace Geewiz.Editor.Tests;
public class CodeCursorTests
{
    [Fact]
    public void RoslynFormatterHandlesClassFreeScripts()
    {
        var formatted=Geewiz.Scripting.ScriptFormatter.Format("void Start(){\nint value=2;\n}\n");
        Assert.Contains("    int value = 2;",formatted);
    }

    [Fact]
    public void FormattingSkipsUnfinishedScriptsAndPreservesStrings()
    {
        const string broken = "void Start(){int a=3;";
        Assert.Equal(broken,Geewiz.Scripting.ScriptFormatter.Format(broken));
        var source = "class A { string s=\"a    b\"; }";
        var formatted = Geewiz.Scripting.ScriptFormatter.Format(source);
        Assert.Contains("s = \"a    b\"",formatted);
        Assert.Equal(formatted,Geewiz.Scripting.ScriptFormatter.Format(formatted));
    }

    [Fact]
    public void FoldMapsNestedBracesAndRevealsErrorLines()
    {
        string[] lines=["void Tick() {","// }","if (x) {","Print(\"}\");","}","}","Next();"];
        var f=new CodeFolds();
        f.Update(lines,SyntaxHighlighter.Highlight(CodeLanguage.CSharp,lines));
        f.Toggle(2);
        f.Toggle(0);
        Assert.Equal(2,f.Count);
        Assert.Equal(6,f.Line(1));
        f.Toggle(0);
        Assert.True(f.Closed(2));
        Assert.Equal(-1,f.Row(3));
        f.Reveal(3);
        Assert.Equal(7,f.Count);
        Assert.Equal(3,f.Line(f.Row(3)));
    }

    [Fact]
    public void SelectionTypingAndUndoAreGrouped()
    {
        var d=new CodeDocument("cat cat\ncat");
        d.AddNextOccurrence();
        d.AddNextOccurrence();
        d.AddNextOccurrence();
        d.TypeCharacter('x');
        d.TypeCharacter('y');
        Assert.Equal("xy xy\nxy",d.Text);
        d.Backspace();
        Assert.Equal("x x\nx",d.Text);
        d.Undo();
        Assert.Equal("xy xy\nxy",d.Text);
        d.Undo();
        d.Undo();
        Assert.Equal("cat cat\ncat",d.Text);
    }
    [Fact]
    public void VerticalAndMouseCaretsHandleMultilinePaste()
    {
        var d=new CodeDocument("a\nb\nc");
        d.AddVerticalCursor(1);
        d.AddCursor(new(2,0));
        d.Paste("x\n");
        Assert.Equal("x\na\nx\nb\nx\nc",d.Text);
        d.Undo();
        Assert.Equal("a\nb\nc",d.Text);
    }
    [Theory]
    [InlineData("start","void Start()")]
    [InlineData("update","void Update()")]
    [InlineData("for","for (int")]
    public void SnippetKeepsIndentAndPlacesCaret(string word,string header)
    {
        var d=new CodeDocument("  "+word){Language=CodeLanguage.CSharp};
        d.GoTo(1,100);
        Assert.True(d.ExpandSnippet());
        Assert.StartsWith("  "+header,d.Text);
        Assert.Equal(new TextPosition(2,6),d.Cursor);
        d.Undo();
        Assert.Equal("  "+word,d.Text);
    }
}
