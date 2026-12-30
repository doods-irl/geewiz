using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Quests: their steps, what moves them on, saving them, and conversations about them.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class QuestTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _before = DataAssets.ProjectRoot, _saves = SavedGame.Folder;

    public QuestTests()
    {
        ScriptTypes.Set([]);
        DataAssets.ProjectRoot = _dir.Path;
        SavedGame.Folder = Path.Combine(_dir.Path, "saves");
        Make("Herbs", new Quest { Title = "Herbs for Mira", Steps = [new() { Text = "Pick herbs", ListensFor = "Herb", Count = 3 }, new() { Text = "Find the cat", ListensFor = "Cat", Optional = true }, new() { Text = "Go back", ListensFor = "Mira" }] });
        Make("Tower", new Quest { Title = "The Tower", InOrder = false, StartsByItself = true, After = [Quests.Find("Herbs")!], Steps = [new() { Text = "Climb", ListensFor = "Top" }, new() { Text = "Ring", ListensFor = "Bell" }] });
    }

    void Make(string name, Quest quest) => Assert.True(DataAssets.Save(quest, $"Assets/Quests/{name}.asset", out _));

    public void Dispose()
    {
        (DataAssets.ProjectRoot, SavedGame.Folder) = (_before, _saves!);
        DataAssets.Clear();
        Toasts.Clear();
        _dir.Dispose();
    }

    static readonly Func<string, Quest> Q = name => Quests.Find(name)!;

    [Fact]
    public void Steps_CountInOrder_AndTheQuestFinishes_WhichStartsTheNext()
    {
        using var session = new GameSession(new Scene { Name = "S" });
        session.Tick(.1f);
        Assert.Empty(Quests.In(QuestState.Active));
        Assert.False(Quests.Tell("Herb"));                          // nobody has asked
        Assert.True(Quests.Start("Herbs for Mira"));                // by its title as well
        Assert.False(Quests.Start("Herbs"));                        // once
        var moved = new List<(string, int, int)>();
        var finished = 0;
        Quests.Moved += (q, step, count) => moved.Add((q.Name, step, count));
        Quests.Finished += _ => finished++;
        Assert.False(Quests.Tell("Mira"));                          // not yet: in order
        Assert.True(Quests.Tell("herb", 2));
        Assert.False(Quests.IsOpen(Q("Herbs"), 1));
        Assert.True(Quests.Tell("Herb", 5));                        // no more than it asks for
        Assert.True(Quests.IsOpen(Q("Herbs"), 1) && Quests.IsOpen(Q("Herbs"), 2));   // the cat may be left out
        Assert.False(Quests.Tell("Herb"));
        Assert.Equal(QuestState.NotStarted, Quests.State("Tower"));
        Assert.True(Quests.Tell("Mira"));
        Assert.Equal((1, QuestState.Done, QuestState.Active), (finished, Quests.State("Herbs"), Quests.State("Tower")));
        Assert.Equal([("Herbs", 0, 2), ("Herbs", 0, 3), ("Herbs", 2, 1)], moved);
        Quests.Tell("Bell");                                        // in any order
        Quests.Fail("Tower");
        Assert.Equal(QuestState.Failed, Quests.State("Tower"));
        Assert.True(Quests.Start("Tower"));                         // from the beginning
        Assert.Equal(0, Quests.Count(Q("Tower"), 1));
    }

    [Fact]
    public void AStepThatOpensAnother_DoesNotCountTwice()
    {
        Make("Twice", new Quest { Steps = [new() { ListensFor = "Knock" }, new() { ListensFor = "Knock" }] });
        using var session = new GameSession(new Scene { Name = "S" });
        Quests.Start("Twice");
        Quests.Tell("Knock");
        Assert.Equal(QuestState.Active, Quests.State("Twice"));
        Quests.Tell("Knock");
        Assert.Equal(QuestState.Done, Quests.State("Twice"));
    }

    [Fact]
    public void ProgressIsSavedWithTheGame()
    {
        var scene = new Scene { Name = "S" };
        using (var session = new GameSession(SceneFile.Copy(scene), again: () => SceneFile.Copy(scene)))
        {
            session.Tick(.1f);
            Quests.Start("Herbs");
            Quests.Tell("Herb", 2);
            Assert.True(SavedGame.Save("A"));
            for (var i = 0; i < 5; i++) session.Tick(.1f);
        }
        using var later = new GameSession(SceneFile.Copy(scene), again: () => SceneFile.Copy(scene));
        Assert.Equal(QuestState.NotStarted, Quests.State("Herbs"));
        Assert.True(SavedGame.Load("A"));
        for (var i = 0; i < 200 && Quests.State("Herbs") != QuestState.Active; i++) { later.Tick(.05f); Thread.Sleep(2); }
        Assert.Equal((QuestState.Active, 2), (Quests.State("Herbs"), Quests.Count(Q("Herbs"), 0)));
    }

    [Fact]
    public void ActionsOnObjects_NeedNoScript_AndMarkersFollowTheSteps()
    {
        var scene = new Scene { Name = "S" };
        scene.Create("Giver").Add(new QuestAction { Does = QuestActionKind.Start, Quest = Q("Herbs"), When = QuestActionTrigger.OnStart });
        var herb = scene.Create("Herb");
        herb.Add(new QuestAction { What = "Herb", Amount = 3, When = QuestActionTrigger.Manual, Vanishes = true });
        var wolf = scene.Create("Wolf");
        wolf.Add(new QuestAction { What = "Mira", When = QuestActionTrigger.OnDestroyed });
        var marker = (Marker)scene.Create("Goal").Add(new Marker { Quest = Q("Herbs"), Step = 3 });
        var copy = SceneFile.Copy(scene);       // the quest is kept as its file
        using var session = new GameSession(copy);
        Entity Find(string name) => copy.All().Single(e => e.Name == name);
        Assert.Same(Q("Herbs"), Find("Goal").Get<Marker>()!.Quest);
        Assert.False(Find("Herb").Get<QuestAction>()!.Go());
        session.Tick(.1f);
        Assert.Equal(QuestState.Active, Quests.State("Herbs"));
        Assert.Contains(copy.All(), e => e.Name == "Herb");     // not picked while nobody wanted it
        Assert.False(Find("Goal").Get<Marker>()!.Wanted);
        Assert.True(Find("Herb").Get<QuestAction>()!.Go());
        session.Tick(.1f);
        Assert.DoesNotContain(copy.All(), e => e.Name == "Herb");
        Assert.True(Find("Goal").Get<Marker>()!.Wanted);
        ScriptRunner.QueueDestroy(Find("Wolf"));
        session.Tick(.1f);
        Assert.Equal(QuestState.Done, Quests.State("Herbs"));
        Assert.False(Find("Goal").Get<Marker>()!.Wanted);
    }

    [Fact]
    public void StandingThereWhenTheStepOpens_Counts_ButNotAfterLeaving()
    {
        var scene = new Scene { Name = "S" };
        var (place, player) = (scene.Create("Place"), scene.Create("Player"));
        place.Add(new QuestAction { What = "Herb", Amount = 3 });
        using var session = new GameSession(scene);
        session.Tick(.1f);
        QuestAction.Entered(place, player);
        QuestAction.Left(place, player);
        Quests.Start("Herbs");
        session.Tick(.1f);
        Assert.Equal(0, Quests.Count(Q("Herbs"), 0));
        Quests.Fail("Herbs");
        QuestAction.Entered(place, player);
        session.Tick(.1f);
        Quests.Start("Herbs");
        session.Tick(.1f);
        Assert.Equal(3, Quests.Count(Q("Herbs"), 0));
    }

    [Fact]
    public void Conversations_StartQuestsAndAskAboutThem()
    {
        using var session = new GameSession(new Scene { Name = "S" });
        var file = Dialogue.Parse("""
            title: Start
            ---
            <<if quest_done("Herbs")>>
            Mira: Thank you!
            <<elseif quest_step("Herbs", 3)>>
            Mira: All {quest_count("Herbs", 1)} of them!
            <<tell_quests Mira>>
            <<else>>
            Mira: Bring me herbs.
            <<start_quest "Herbs">>
            <<endif>>
            ===
            """);
        string Say()
        {
            var talk = new Conversation(file);
            talk.Start("Start");
            var said = talk.Line!.Text;
            talk.Continue();
            Assert.True(talk.IsDone);
            return said;
        }
        Assert.Equal("Bring me herbs.", Say());
        Assert.Equal(QuestState.Active, Quests.State("Herbs"));
        Quests.Tell("Herb", 3);
        Assert.Equal("All 3 of them!", Say());
        Assert.Equal("Thank you!", Say());
    }

    sealed class Writes : IUIPainter
    {
        public readonly List<string> Texts = [];
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) { }
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) { }
        public void Text(Vector2 position, string text, float size, Vector4 color) => Texts.Add(text);
        public Vector2 Measure(string text, float size) => new(text.Length * size * .5f, size);
        public void Text(Vector2 position, string text, float size, Vector4 color, in TextLook look) => Texts.Add(text);
    }

    [Fact]
    public void TheList_ShowsWhatIsOpenAndDone()
    {
        var scene = new Scene { Name = "S" };
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        var list = (UIQuests)scene.Create("List", canvas).Add(new UIQuests { Size = new(600, 500) });
        using var session = new GameSession(scene);
        string[] Shown() { Toasts.Clear(); var p = new Writes(); UISystem.Draw(scene, new(1920, 1080), p); return [.. p.Texts]; }
        Assert.Empty(Shown());
        Quests.Start("Herbs");
        Quests.Tell("Herb");
        Assert.Equal(["Herbs for Mira", "Pick herbs 1/3"], Shown().Select(t => t.Replace("  ", " ")));
        Quests.Tell("Herb", 2);
        Assert.Equal(["Herbs for Mira", "Pick herbs", "Find the cat", "Go back"], Shown());
        list.ShowDoneSteps = false;
        Assert.Equal(["Herbs for Mira", "Find the cat", "Go back"], Shown());
    }
}
