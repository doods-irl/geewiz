namespace Geewiz;

/// <summary>One thing to do in a <see cref="Quest"/>: "Pick 5 herbs".</summary>
[Serializable]
public sealed class QuestStep
{
    /// <summary>What the player reads.</summary>
    public string Text = "";

    /// <summary>The word that moves it on (<see cref="Quests.Tell"/>): "Herb". Any object with a Quest Action, any conversation and any script can say it.</summary>
    public string ListensFor = "";

    /// <summary>How many times.</summary>
    [Min(1)] public int Count = 1;

    /// <summary>The quest finishes without it.</summary>
    public bool Optional;
}

/// <summary>
/// Something for the player to do, in a file of its own (Project panel > New Data Asset > Quest): what it is called, what it is about, and its steps. How far the player is belongs to the game,
/// not to this file (see <see cref="Quests"/>).
/// </summary>
public sealed class Quest : DataAsset
{
    public string Title = "New Quest";
    [Multiline(3)] public string About = "";
    public List<QuestStep> Steps = [];

    /// <summary>A step only counts once those before it are done; otherwise they can be done in any order.</summary>
    public bool InOrder = true;

    /// <summary>It can't be started before these are done.</summary>
    public List<Quest> After = [];

    /// <summary>Starts by itself, as soon as those before it are done (or with the game).</summary>
    public bool StartsByItself;

    /// <summary>Can be done again.</summary>
    public bool Again;

    /// <summary>A note on the screen when it starts, is done or fails.</summary>
    public bool Notes = true;
}

public enum QuestState { NotStarted, Active, Done, Failed }

/// <summary>
/// How far the player is with every <see cref="Quest"/>. It is part of the game: kept through scene changes, saved with <see cref="SavedGame"/>, and new for a new game.
/// <code>
/// Quests.Start("Herbs for Mira");
/// Quests.Tell("Herb");                       // one more, for every quest that waits for it
/// if (Quests.State("Herbs for Mira") == QuestState.Done) Pay();
/// </code>
/// </summary>
public static class Quests
{
    // (Per thread, like the game: the scripts that listen are on the game's.)
    [field: ThreadStatic] public static event Action<Quest>? Started, Finished, Failed;
    /// <summary>A step moved on: the quest, the step's number from 0, and its count now.</summary>
    [field: ThreadStatic] public static event Action<Quest, int, int>? Moved;

    /// <summary>The titles of the notes on the screen.</summary>
    public static string StartedNote { get; set; } = "New quest";
    public static string FinishedNote { get; set; } = "Quest done";
    public static string FailedNote { get; set; } = "Quest failed";

    // Kept with what conversations remember, which is saved with the game.
    static DialogueVariables Kept => Dialogue.Variables;
    static string Key(Quest quest) => $"quest {quest.Name}";
    static string Key(Quest quest, int step) => $"quest {quest.Name}/{step}";

    [ThreadStatic] static (string? Root, int Version, IReadOnlyList<Quest> Quests)? _all;

    /// <summary>Every quest in the project.</summary>
    public static IReadOnlyList<Quest> All
    {
        get
        {
            if (_all is { } known && known.Root == DataAssets.ProjectRoot && known.Version == DataAssets.Version) return known.Quests;
            var quests = DataAssets.All<Quest>();
            _all = (DataAssets.ProjectRoot, DataAssets.Version, quests);
            return quests;
        }
    }

    /// <summary>Looks at the project's files again (a new game, which may have more of them).</summary>
    internal static void Forget() => _all = null;

    /// <summary>A quest by its file's name, or its title.</summary>
    public static Quest? Find(string name) =>
        All.FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? All.FirstOrDefault(q => q.Title.Equals(name, StringComparison.OrdinalIgnoreCase));

    static Quest? Known(string name)
    {
        if (Find(name) is { } quest) return quest;
        Core.Log.Warning($"There's no quest called \"{name}\".");
        return null;
    }

    public static QuestState State(Quest quest) => (QuestState)Math.Clamp((int)Kept.GetNumber(Key(quest)), 0, 3);
    public static QuestState State(string name) => Known(name) is { } quest ? State(quest) : QuestState.NotStarted;

    /// <summary>The quests in a state, in the project's order.</summary>
    public static IEnumerable<Quest> In(QuestState state) => All.Where(q => State(q) == state);

    /// <summary>How many of a step's count are done.</summary>
    public static int Count(Quest quest, int step) => (int)Kept.GetNumber(Key(quest, step));

    public static bool IsDone(Quest quest, int step) => step >= 0 && step < quest.Steps.Count && (State(quest) == QuestState.Done && !quest.Steps[step].Optional || Count(quest, step) >= Math.Max(1, quest.Steps[step].Count));

    /// <summary>The player can work on it now: the quest is going, the step isn't done, and (in order) those before it are.</summary>
    public static bool IsOpen(Quest quest, int step)
    {
        if (State(quest) != QuestState.Active || step < 0 || step >= quest.Steps.Count || IsDone(quest, step)) return false;
        if (quest.InOrder) for (var i = 0; i < step; i++) if (!quest.Steps[i].Optional && !IsDone(quest, i)) return false;
        return true;
    }

    /// <summary>Whether it could be started now.</summary>
    public static bool CanStart(Quest quest) => State(quest) is var state && (state is QuestState.NotStarted or QuestState.Failed || state == QuestState.Done && quest.Again) &&
        quest.After.All(q => q is null || State(q) == QuestState.Done);

    public static bool Start(string name) => Known(name) is { } quest && Start(quest);

    /// <summary>Starts it (from the beginning, if it failed or can be done again); false if it can't be yet.</summary>
    public static bool Start(Quest quest)
    {
        if (!CanStart(quest)) return false;
        for (var i = 0; i < quest.Steps.Count; i++) Kept.Remove(Key(quest, i));
        Set(quest, QuestState.Active);
        if (quest.Notes) Toasts.Show(StartedNote, quest.Title);
        Raise(() => Started?.Invoke(quest));
        return true;
    }

    /// <summary>Something happened: every open step that listens for it counts it. True if any did.</summary>
    public static bool Tell(string what, int amount = 1)
    {
        if (string.IsNullOrWhiteSpace(what) || amount == 0) return false;
        // Those open before it: one herb doesn't count for the step it opens as well.
        var steps = In(QuestState.Active).SelectMany(q => Enumerable.Range(0, q.Steps.Count).Select(i => (Quest: q, Step: i)))
            .Where(s => s.Quest.Steps[s.Step].ListensFor.Trim().Equals(what.Trim(), StringComparison.OrdinalIgnoreCase) && IsOpen(s.Quest, s.Step)).ToList();
        foreach (var (quest, step) in steps) SetCount(quest, step, Count(quest, step) + amount);
        return steps.Count > 0;
    }

    /// <summary>Sets how many of a step's count are done, whatever it listens for.</summary>
    public static void SetCount(Quest quest, int step, int count)
    {
        if (State(quest) != QuestState.Active || step < 0 || step >= quest.Steps.Count) return;
        count = Math.Clamp(count, 0, Math.Max(1, quest.Steps[step].Count));
        if (count == Count(quest, step)) return;
        Kept.Set(Key(quest, step), count);
        Raise(() => Moved?.Invoke(quest, step, count));
        if (State(quest) == QuestState.Active && quest.Steps.Count > 0 && Enumerable.Range(0, quest.Steps.Count).All(i => quest.Steps[i].Optional || IsDone(quest, i))) Finish(quest);
    }

    /// <summary>Done, whatever is left of it.</summary>
    public static void Finish(Quest quest)
    {
        if (State(quest) != QuestState.Active) return;
        Set(quest, QuestState.Done);
        if (quest.Notes) Toasts.Show(FinishedNote, quest.Title);
        Raise(() => Finished?.Invoke(quest));
        Update();
    }

    public static void Finish(string name) { if (Known(name) is { } quest) Finish(quest); }

    public static void Fail(Quest quest)
    {
        if (State(quest) != QuestState.Active) return;
        Set(quest, QuestState.Failed);
        if (quest.Notes) Toasts.Show(FailedNote, quest.Title);
        Raise(() => Failed?.Invoke(quest));
    }

    public static void Fail(string name) { if (Known(name) is { } quest) Fail(quest); }

    /// <summary>Starts those that start by themselves.</summary>
    internal static void Update()
    {
        foreach (var quest in All) if (quest.StartsByItself && State(quest) == QuestState.NotStarted) Start(quest);
    }

    static void Set(Quest quest, QuestState state) => Kept.Set(Key(quest), (int)state);

    static void Raise(Action what)
    {
        try { what(); }
        catch (Exception e) { Core.Log.Error($"A script's quest handler threw: {e}"); }
    }

    /// <summary>Drops every handler: they belong to a game that has ended.</summary>
    internal static void Reset()
    {
        (Started, Finished, Failed, Moved) = (null, null, null, null);
        Forget();
    }
}

public enum QuestActionKind
{
    Start,
    /// <summary>Says that something happened (<see cref="Quests.Tell"/>).</summary>
    Tell,
    Finish, Fail,
}

public enum QuestActionTrigger
{
    /// <summary>Something comes into this object's trigger collider.</summary>
    OnEnter,
    /// <summary>The button on this object is clicked.</summary>
    OnClick,
    /// <summary>The object is there when the scene starts, or is spawned.</summary>
    OnStart,
    /// <summary>The object is destroyed: an enemy beaten, a crate broken.</summary>
    OnDestroyed,
    /// <summary>A script calls <see cref="QuestAction.Go"/>.</summary>
    Manual,
}

/// <summary>Moves quests on without a script: herbs to pick up, a place to reach, an enemy to beat, a button to accept with.</summary>
public sealed class QuestAction : Component
{
    public QuestActionKind Does { get; set; } = QuestActionKind.Tell;

    /// <summary>Start, Finish and Fail: which quest.</summary>
    public Quest? Quest { get; set; }

    /// <summary>Tell: the word the step listens for, and how many it counts for.</summary>
    public string What { get; set; } = "";
    public int Amount { get; set; } = 1;

    public QuestActionTrigger When { get; set; } = QuestActionTrigger.OnEnter;

    /// <summary>On Enter: only for objects with this tag (empty: anything).</summary>
    public string OnlyTagged { get; set; } = "";

    /// <summary>Only while a quest wants it: herbs stay in the ground until someone asks for them.</summary>
    public bool OnlyWhenWanted { get; set; } = true;

    /// <summary>Picked up: the object goes once it has worked.</summary>
    public bool Vanishes { get; set; }

    bool _started;
    // Those who came in when no quest wanted it: it works once one does, if they are still there.
    readonly List<Entity> _waiting = [];

    /// <summary>Does it now; true if it did anything. A Feedback on the same object plays then.</summary>
    public bool Go()
    {
        var done = Does == QuestActionKind.Tell ? Quests.Tell(What, Amount) : Quest is { } quest && Does switch
        {
            QuestActionKind.Start => Quests.Start(quest),
            QuestActionKind.Finish => End(() => Quests.Finish(quest)),
            _ => End(() => Quests.Fail(quest)),
        };
        if (done || !OnlyWhenWanted)
        {
            Entity?.Get<Feedback>()?.Play();
            if (Vanishes && Entity is { Scene: not null } entity) ScriptRunner.QueueDestroy(entity);
        }
        return done;

        bool End(Action how)
        {
            if (Quests.State(Quest!) != QuestState.Active) return false;
            how();
            return true;
        }
    }

    static IEnumerable<QuestAction> On(Entity entity, QuestActionTrigger when) => entity.Components.OfType<QuestAction>().Where(a => a.Enabled && a.When == when).ToList();

    internal static void UpdateAll(Scene scene)
    {
        foreach (var action in scene.Active<QuestAction>().Where(a => a.Enabled && !a._started).ToList())
        {
            action._started = true;
            if (action.When == QuestActionTrigger.OnStart) action.Go();
        }
        foreach (var action in scene.Active<QuestAction>().Where(a => a.Enabled && a._waiting.Count > 0).ToList())
            if (action.Go()) action._waiting.Clear();
    }

    internal static void ButtonClicked(Entity button) { foreach (var action in On(button, QuestActionTrigger.OnClick)) action.Go(); }
    internal static void Destroyed(Entity entity) { foreach (var action in On(entity, QuestActionTrigger.OnDestroyed)) action.Go(); }

    internal static void Entered(Entity trigger, Entity? other)
    {
        foreach (var action in On(trigger, QuestActionTrigger.OnEnter))
            if (string.IsNullOrWhiteSpace(action.OnlyTagged) || other?.HasTag(action.OnlyTagged) == true)
                if (!action.Go() && action.OnlyWhenWanted && other is not null) action._waiting.Add(other);
    }

    internal static void Left(Entity trigger, Entity? other)
    {
        if (other is not null) foreach (var action in trigger.Components.OfType<QuestAction>()) action._waiting.Remove(other);
    }
}
