using System.Numerics;
using System.Reflection;
using Geewiz.Core;

namespace Geewiz.Editor.Tests;

/// <summary>Dialogue files (.dialogue, in Yarn Spinner's style): reading them, running conversations, commands, and the DialogueBox script.</summary>
[Collection("Input")] // the DialogueBox test presses keys, and Input is shared
public sealed class DialogueTests
{
    const string Town = """
        title: Start
        tags: intro
        ---
        // Gregg's greeting
        Gregg: They got pancakes now! :) #mood:happy #line:g1
        <<walk Angus OffLeft>>
        Angus: fine.
        <<set $met to true>>
        <<set $gold to 3>>
        <<set $gold += 2>>
        Narration with no speaker, and {$gold} coins.
        -> Ask about pancakes
            Gregg: So many pancakes.
            <<set $asked to true>>
        -> Buy one <<if $gold >= 10>>
            Gregg: Sold!
        -> Leave
            <<jump Goodbye>>
        Mae: Back to it.
        <<if $asked and visited("Start")>>
            Mae: I asked.
        <<elseif $gold > 100>>
            Mae: Rich.
        <<else>>
            Mae: Didn't ask.
        <<endif>>
        <<jump Goodbye>>
        ===
        title: Goodbye
        ---
        Gregg: Bye{", " + $name}!
        <<stop>>
        Gregg: never said.
        ===
        """;

    static Conversation Run(string text, string? node = null, Scene? scene = null, DialogueVariables? variables = null)
    {
        var file = Dialogue.Parse(text, "Test.dialogue");
        Assert.Empty(file.Diagnostics);
        var conversation = new Conversation(file, scene, variables ?? new DialogueVariables());
        conversation.UnhandledCommand += (_, _) => { };
        conversation.Start(node);
        return conversation;
    }

    [Fact]
    public void AFile_HasNodes_HeadersAndLines()
    {
        var file = Dialogue.Parse(Town, "Town.dialogue");
        Assert.Empty(file.Diagnostics);
        Assert.Equal(["Start", "Goodbye"], file.Nodes.Keys);
        Assert.Equal("Start", file.FirstNode);
        Assert.Equal(["intro"], file.Nodes["Start"].Tags);
        var first = Assert.IsType<DialogueLineStatement>(file.Nodes["Start"].Body[0]);
        Assert.Equal("Gregg", first.Speaker);
        Assert.Equal("They got pancakes now! :)", first.Text.Source);
        Assert.Equal(["mood:happy", "line:g1"], first.Tags);
        Assert.Equal(5, first.Line);
    }

    [Fact]
    public void Mistakes_AreReportedWithTheirLine_AndTheRestStillWorks()
    {
        var file = Dialogue.Parse("""
            title: Start
            ---
            A line.
            <<jump Nowhere>>
            <<if $x >>>
            <<endif>>
            <<else>>
            Total: {$a +}
            ===
            title: Open
            ---
            Never closed.
            """, "Bad.dialogue");
        var messages = file.Diagnostics.Select(d => (d.Line, d.Message)).ToList();
        Assert.Contains(messages, m => m.Line == 4 && m.Message.Contains("Nowhere"));
        Assert.Contains(messages, m => m.Line == 5);
        Assert.Contains(messages, m => m.Line == 7 && m.Message.Contains("without an <<if>>"));
        Assert.Contains(messages, m => m.Line == 8);
        Assert.Contains(messages, m => m.Message.Contains("isn't closed with ==="));
        Assert.Equal("Bad.dialogue line 4: jump to \"Nowhere\", which isn't a node in this file", file.Diagnostics.First(d => d.Line == 4).ToString());
        Assert.True(file.Nodes.ContainsKey("Start"));
    }

    [Fact]
    public void AConversation_StopsAtLines_RunsSetsAndIfs_AndOffersChoices()
    {
        var c = Run(Town);
        Assert.Equal("Gregg", c.Line!.Speaker);
        Assert.Equal("happy", c.Line.Tag("mood"));
        Assert.True(c.Line.HasTag("line"));
        c.Continue();
        Assert.Equal("Angus: fine.", c.Line!.FullText);
        c.Continue();
        Assert.Null(c.Line!.Speaker);
        Assert.Equal("Narration with no speaker, and 5 coins.", c.Line.Text);
        c.Continue();

        var options = c.Options!;
        Assert.Equal(["Ask about pancakes", "Buy one", "Leave"], options.Select(o => o.Text));
        Assert.False(options[1].IsAvailable);   // only 5 gold
        c.Choose(1);                            // can't
        Assert.NotNull(c.Options);
        c.Choose(0);
        Assert.Equal("So many pancakes.", c.Line!.Text);
        c.Continue();
        Assert.Equal("Back to it.", c.Line!.Text);   // after the choice, on with the node
        c.Continue();
        Assert.Equal("I asked.", c.Line!.Text);
        c.Continue();
        Assert.Equal("Goodbye", c.Node);
        Assert.Equal("Bye, 0!", c.Line!.Text);       // $name never set: 0
        c.Continue();
        Assert.True(c.IsDone);                       // <<stop>>
        Assert.True(c.Variables.GetBool("asked"));
        Assert.Equal(5, c.Variables.GetNumber("$gold"));
        Assert.Equal(1, c.Variables.Visits("Goodbye"));
    }

    [Fact]
    public void Leaving_JumpsToAnotherNode_WithItsVariablesInTheLine()
    {
        var variables = new DialogueVariables();
        variables.Set("name", "Mae");
        var c = Run(Town, variables: variables);
        while (c.Options is null) c.Continue();
        c.Choose(2);
        Assert.Equal("Goodbye", c.Node);
        Assert.Equal("Bye, Mae!", c.Line!.Text);
    }

    [Fact]
    public void IfBranches_PickTheFirstThatHolds_OrElse()
    {
        const string text = """
            title: Start
            ---
            <<declare $mood = "calm">>
            <<if $mood == "angry">>
                Angry.
            <<elseif $count > 2>>
                Many.
            <<else>>
                Else.
            <<endif>>
            ===
            """;
        Assert.Equal("Else.", Run(text).Line!.Text);
        var many = new DialogueVariables();
        many.Set("count", 3);
        Assert.Equal("Many.", Run(text, variables: many).Line!.Text);
        var angry = new DialogueVariables();
        angry.Set("mood", "angry");          // declare doesn't replace a value already there
        Assert.Equal("Angry.", Run(text, variables: angry).Line!.Text);
    }

    [Fact]
    public void Expressions_DoArithmetic_Comparisons_Text_AndFunctions()
    {
        var v = new DialogueVariables();
        v.Set("a", 7);
        v.Set("name", "Bea");
        object E(string text) => DialogueExpression.Parse(text).Evaluate(v);
        Assert.Equal(17d, E("$a * 2 + 3"));
        Assert.Equal(1d, E("$a % 3"));
        Assert.Equal(true, E("$a > 5 and not ($a == 8)"));
        Assert.Equal(true, E("$a gte 7 && $name is \"Bea\""));
        Assert.Equal("Hi Bea7", E("\"Hi \" + $name + $a"));
        Assert.Equal(-7d, E("-$a"));
        Assert.Equal(4d, E("round(3.5)"));
        Assert.Equal(false, E("visited(\"Start\")"));
        Dialogue.AddFunction("double_it", args => DialogueExpression.Number(args[0]) * 2);
        Assert.Equal(14d, E("double_it($a)"));
        Assert.Throws<FormatException>(() => DialogueExpression.Parse("$a +"));
        Assert.Throws<FormatException>(() => DialogueExpression.Parse("bare words"));
    }

    [Fact]
    public void Waits_AndCommands_HoldTheConversation()
    {
        var calls = new List<string>();
        var file = Dialogue.Parse("""
            title: Start
            ---
            <<shout "very loud" 3>>
            <<wait 0.5>>
            Done.
            ===
            """);
        var c = new Conversation(file, null, new DialogueVariables());
        c.AddCommand("shout", args => calls.Add(string.Join("|", args)));
        c.Start();
        Assert.Equal(["very loud|3"], calls);
        Assert.True(c.IsBusy);
        Assert.Null(c.Line);
        c.Tick(0.3f);
        Assert.Null(c.Line);
        c.Tick(0.3f);
        Assert.Equal("Done.", c.Line!.Text);
    }

    public enum Pace { Slow, Fast }

    sealed class Stage : Script
    {
        public readonly List<string> Calls = [];
        [DialogueCommand("walk")] void Walk(Entity who, string where, Pace pace = Pace.Slow) => Calls.Add($"{who.Name} to {where} {pace}");
        [DialogueCommand] void Count(int times, params string[] rest) => Calls.Add($"{times} {string.Join(",", rest)}");
    }

    [Fact]
    public void Commands_CallTheScenesScripts_ConvertingTheirWords()
    {
        var scene = new Scene();
        var director = new Entity { Name = "Director" };
        var stage = new Stage();
        director.Add(stage);
        scene.Attach(director, null);
        scene.Attach(new Entity { Name = "Angus" }, null);
        var c = Run("""
            title: Start
            ---
            <<walk angus OffLeft fast>>
            <<count 3 a b>>
            <<walk Nobody There>>
            End.
            ===
            """, scene: scene);
        Assert.Equal(["Angus to OffLeft Fast", "3 a,b"], stage.Calls);
        Assert.Equal("End.", c.Line!.Text);   // a failing command is logged, and the conversation goes on
    }

    [Fact]
    public void Variables_GoIntoASave_AndComeBack()
    {
        var c = Run(Town);
        while (!c.IsDone) { if (c.Options is not null) c.Choose(0); else c.Continue(); }
        var json = c.Variables.ToJson();
        var restored = new DialogueVariables();
        restored.FromJson(json);
        Assert.Equal(5, restored.GetNumber("gold"));
        Assert.True(restored.GetBool("met"));
        Assert.Equal(1, restored.Visits("Start"));
    }

    [Fact]
    public void ALoopWithNothingToShow_EndsInsteadOfHanging()
    {
        var file = Dialogue.Parse("title: Start\n---\n<<jump Start>>\n===\n");
        var c = new Conversation(file, null, new DialogueVariables());
        c.Start();
        Assert.True(c.IsDone);
    }

    static string Sample => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));

    [Fact]
    public void TheStarterFile_AndTheSampleDemo_ReadWithoutMistakes_AndRunToTheEnd()
    {
        Assert.Empty(Dialogue.Parse(Geewiz.Editor.Builtins.ProjectFiles.DialogueTemplate).Diagnostics);
        var file = Dialogue.Parse(File.ReadAllText(Path.Combine(Sample, "Assets/Dialogue/Welcome.dialogue")), "Welcome.dialogue");
        Assert.Empty(file.Diagnostics);
        var hops = 0;
        var c = new Conversation(file, null, new DialogueVariables());
        c.AddCommand("hop", _ => hops++);
        c.Start();
        // Ask everything once (the shiny one appears after "remember"), then leave.
        var asked = new[] { "How does this work?", "Can it remember things?", "Show me something <rainbow>shiny</rainbow>.", "Goodbye." };
        var next = 0;
        for (var steps = 0; !c.IsDone && steps < 200; steps++)
        {
            if (c.IsBusy) c.Tick(1);
            else if (c.Options is { } options)
            {
                var wanted = asked[next++];
                c.Choose(options.First(o => o.Text == wanted).Index);
            }
            else c.Continue();
        }
        Assert.True(c.IsDone);
        Assert.Equal(4, next);
        Assert.Equal(3, hops);
        Assert.Equal(3, c.Variables.GetNumber("asked"));

        var scene = SceneFile.Load(Path.Combine(Sample, "Assets/Scenes/Dialogue Demo.scene"));
        var box = scene.All().SelectMany(e => e.Components).OfType<Script>().Single(s => s.GetType() == typeof(DialogueBox));
        Assert.NotNull(box.GetType().GetField("lineText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(box));
    }

    // ---------------------------------------------------------------- the DialogueBox script, with UI and keys

    static void Set(Script script, string field, object? value) =>
        script.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(script, value);

    [Fact]
    public void ADialogueBox_TypesLinesOut_SkipsTheTypingOnAPress_AndChoosesWithButtons()
    {
        using var dir = new TempDir();
        dir.Write("Assets/Talk.dialogue", """
            title: Start
            ---
            Gregg: Hey Mae!
            Pick one.
            -> Pancakes
                Gregg: Pancakes it is.
            -> Waffles
                Gregg: No waffles.
            ===
            """);
        var previousRoot = Dialogue.ProjectRoot;
        Dialogue.ProjectRoot = dir.Path;
        RichText.SetTestTime(10);
        try
        {
            var scene = new Scene();
            var canvas = new Entity { Name = "Canvas" };
            canvas.Add(new Canvas());
            scene.Attach(canvas, null);
            Entity Child(string name, Component c, Entity parent)
            {
                var e = new Entity { Name = name };
                e.Add(c);
                scene.Attach(e, parent);
                return e;
            }
            var panel = Child("Panel", new UIPanel(), canvas);
            var line = Child("Line", new UIText(), panel);
            var speaker = Child("Speaker", new UIText(), panel);
            var choices = Child("Choices", new UILayoutGroup(), panel);
            var first = Child("A", new UIButton(), choices).Get<UIButton>()!;
            Child("B", new UIButton(), choices);
            Child("C", new UIButton(), choices);
            var box = new DialogueBox();
            Set(box, "file", "Assets/Talk.dialogue");
            Set(box, "lineText", line);
            Set(box, "speakerText", speaker);
            Set(box, "choices", choices);
            Set(box, "panel", panel);
            Child("Talk", box, scene.Roots[0]);

            using var runner = new ScriptRunner(scene);
            void Frame(params Key[] keys)
            {
                Input.Update(keys, Vector2.Zero, false, false, false);
                runner.Tick(1 / 60f);
            }
            Frame();
            Assert.True(box.IsTalking);
            Assert.True(panel.Active);
            Assert.Equal("Gregg", speaker.Get<UIText>()!.Text);
            Assert.Equal("Hey Mae!", line.Get<UIText>()!.Text);
            Assert.True(line.Get<UIText>()!.IsRevealing);
            Assert.False(choices.Active);

            Frame(Key.Space);   // still typing: finish it
            Assert.False(line.Get<UIText>()!.IsRevealing);
            Assert.Equal("Hey Mae!", line.Get<UIText>()!.Text);
            Frame();
            Frame(Key.Space);   // on to the next line (narration: no name)
            Assert.Equal("Pick one.", line.Get<UIText>()!.Text);
            Assert.False(speaker.Active);
            Frame();
            Frame(Key.Space);
            Frame();
            Frame(Key.Space);
            Assert.True(choices.Active);
            Assert.Equal("Pancakes", first.Text);
            Assert.False(choices.Children[2].Active);   // two choices, three buttons

            first.Clicked = true;
            Frame();
            first.Clicked = false;
            Assert.Equal("Pancakes it is.", line.Get<UIText>()!.Text);
            Assert.False(choices.Active);
            Frame();
            Frame(Key.Space); Frame(); Frame(Key.Space); Frame();
            Assert.False(box.IsTalking);
            Assert.False(panel.Active);
        }
        finally
        {
            Dialogue.ProjectRoot = previousRoot;
            Dialogue.Clear();
            RichText.SetTestTime(null);
            Input.Reset();
        }
    }
}
