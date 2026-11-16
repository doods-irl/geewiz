using System.Diagnostics;

namespace Geewiz.Editor.Tests;

public class HtnExpressionTests
{
    static object Eval(string text, params (string Name, object Value)[] facts)
    {
        var names = facts.Select(f => f.Name).ToList();
        var expression = HtnExpr.Parse(text, name => names.IndexOf(name) is var i and >= 0 ? (false, i) : null);
        return expression.Eval(new HtnScope([.. facts.Select(f => f.Value)], []));
    }

    [Fact]
    public void Arithmetic_FollowsPrecedence_AndBrackets()
    {
        Assert.Equal(14.0, Eval("2 + 3 * 4"));
        Assert.Equal(20.0, Eval("(2 + 3) * 4"));
        Assert.Equal(1.0, Eval("7 % 3"));
        Assert.Equal(-3.0, Eval("-3"));
        Assert.Equal(7.0, Eval("10 - 4 + 1"));
        Assert.Equal(2.5, Eval("5 / 2"));
        Assert.Equal(4.0, Eval("max(2, 4, 3)"));
        Assert.Equal(2.0, Eval("min(2, 4, 3)"));
        Assert.Equal(5.0, Eval("abs(-5)"));
    }

    [Fact]
    public void Comparisons_AndLogic_WorkOnFactsAndText()
    {
        Assert.Equal(true, Eval("ammo > 0 and sees", ("ammo", 3.0), ("sees", true)));
        Assert.Equal(false, Eval("ammo > 0 and sees", ("ammo", 3.0), ("sees", false)));
        Assert.Equal(true, Eval("ammo <= 0 or not sees", ("ammo", 3.0), ("sees", false)));
        Assert.Equal(true, Eval("mood == \"angry\"", ("mood", "angry")));
        Assert.Equal(false, Eval("mood != \"angry\"", ("mood", "angry")));
        Assert.Equal(true, Eval("\"a\" < \"b\""));
        Assert.Equal("score 3", Eval("\"score \" + n", ("n", 3.0)));
        Assert.Equal(false, Eval("1 == \"1\"")); // different kinds are never equal
    }

    [Fact]
    public void Mistakes_AreReported_WithTheirMeaning()
    {
        var unknown = Assert.Throws<HtnExpr.ParseException>(() => Eval("ammo > 0", ("sees", true)));
        Assert.Contains("Unknown name \"ammo\"", unknown.Message);
        Assert.Throws<HtnExpr.ParseException>(() => Eval("1 +"));
        Assert.Throws<HtnExpr.ParseException>(() => Eval("(1 + 2"));
        Assert.Throws<HtnExpr.ParseException>(() => Eval("\"never ends"));
        Assert.Throws<HtnEvalException>(() => Eval("1 < \"x\""));
        Assert.Throws<HtnEvalException>(() => Eval("1 / 0"));
        Assert.Throws<HtnEvalException>(() => HtnExpr.Parse("1 + 1", _ => null).Test(new HtnScope([], []))); // a condition has to be true or false
    }
}

public class HtnDomainTests
{
    public const string Guard = """
        # A guard.
        domain Guard
        fact sees = false
        fact ammo = 3
        fact mood = "calm"
        sense sees = CanSee
        goal BeGuard

        task BeGuard
          method Fight when sees
            Engage
          method Rest
            Patrol

        task Engage
          method Shoot when ammo > 0     // comments can sit after a line
            Aim
            Fire
          method Reload
            Reload
            Engage

        action Aim
          when sees
        action Fire
          when ammo > 0
          effect ammo -= 1
        action Reload
          effect ammo = 3
        action Patrol
        """;

    [Fact]
    public void AGoodFile_IsRead_IntoFactsTasksAndActions()
    {
        var domain = HtnDomain.Parse(Guard, "Guard.htn");
        Assert.True(domain.IsValid, string.Join("\n", domain.Diagnostics));
        Assert.Equal("Guard", domain.Name);
        Assert.Equal(["sees", "ammo", "mood"], domain.Facts.Select(f => f.Name));
        Assert.Equal([false, 3.0, "calm"], domain.NewState());
        Assert.Equal("BeGuard", domain.Goal);
        Assert.Equal(["Fight", "Rest"], ((HtnCompound)domain.Find("BeGuard")!).Methods.Select(m => m.Label));
        Assert.Equal("sees", domain.Senses.Single().Method == "CanSee" ? domain.Facts[domain.Senses[0].Fact].Name : "");
        var fire = (HtnAction)domain.Find("Fire")!;
        Assert.Equal("ammo > 0", fire.When!.Text);
        Assert.Equal("ammo -= 1", fire.Effects.Single().Text);
        Assert.Equal("Fire", fire.Operator);
        Assert.NotNull(domain.Find("Wait")); // comes with every domain
        Assert.DoesNotContain(domain.Outline(), line => line.StartsWith("action Wait"));
    }

    [Fact]
    public void Mistakes_AreFoundWithTheirLines()
    {
        var domain = HtnDomain.Parse("""
            fact hungry = true
            goal Live
            task Live
              method Eat when thirsty
                Eat
              method Nap
                Sleep(1, 2)
                Dance
            action Eat
              effect full = true
            task Empty
            """, "Bad.htn");

        Assert.False(domain.IsValid);
        string Has(string part) => domain.Diagnostics.Single(d => d.IsError && d.Message.Contains(part)).ToString();
        Assert.StartsWith("line 4:", Has("Unknown name \"thirsty\""));
        Assert.StartsWith("line 8:", Has("Unknown task \"Dance\""));
        Assert.StartsWith("line 7:", Has("Unknown task \"Sleep\""));
        Assert.StartsWith("line 10:", Has("Unknown fact \"full\""));
        Assert.StartsWith("line 11:", Has("Empty has no methods"));
    }

    [Fact]
    public void ArgumentCounts_AreChecked_AndParametersAreUsable()
    {
        var domain = HtnDomain.Parse("""
            fact at = "home"
            goal Trip
            task Trip
              method Go
                GoTo("shop")
                GoTo("a", "b")
            action GoTo(place)
              effect at = place
            """);
        var error = Assert.Single(domain.Diagnostics, d => d.IsError);
        Assert.Equal(6, error.Line);
        Assert.Contains("takes 1 argument", error.Message);
    }

    [Fact]
    public void DuplicatesAndStrayLines_AreErrors_AndAMissingGoalIsAWarning()
    {
        var domain = HtnDomain.Parse("""
            fact a = 1
            fact a = 2
            task T
              Do
            action Do
            action Do
            nonsense here
            """);
        Assert.Contains(domain.Diagnostics, d => d.IsError && d.Message.Contains("already a fact called a"));
        Assert.Contains(domain.Diagnostics, d => d.IsError && d.Message.Contains("already a task called Do"));
        Assert.Contains(domain.Diagnostics, d => d.IsError && d.Message.Contains("Subtasks go inside a method"));
        Assert.Contains(domain.Diagnostics, d => d.IsError && d.Message.Contains("Unexpected \"nonsense\""));
        Assert.Contains(domain.Diagnostics, d => !d.IsError && d.Message.Contains("No goal"));
    }

    [Fact]
    public void TheTemplate_IsAValidDomain()
    {
        var domain = HtnDomain.Parse(HtnDomain.Template, "New");
        Assert.True(domain.IsValid, string.Join("\n", domain.Diagnostics));
        Assert.True(HtnPlanner.Plan(domain, domain.NewState()).IsComplete);
    }
}

public class HtnPlanningTests
{
    static HtnResult PlanFor(string text, params (string Fact, object Value)[] set)
    {
        var domain = HtnDomain.Parse(text);
        Assert.True(domain.IsValid, string.Join("\n", domain.Diagnostics));
        var state = domain.NewState();
        foreach (var (fact, value) in set) state[domain.FactIndex(fact)] = value;
        return HtnPlanner.Plan(domain, state);
    }

    static string[] Steps(HtnResult result) => [.. result.Plan!.Steps.Select(s => s.ToString())];

    [Fact]
    public void FirstApplicableMethod_Wins_AndEffectsCarryIntoLaterConditions()
    {
        var steps = Steps(PlanFor(HtnDomainTests.Guard, ("sees", true)));
        Assert.Equal(["Aim", "Fire"], steps);

        // Out of ammo: reload first, which makes the ammo true again for the shot after it.
        Assert.Equal(["Reload", "Aim", "Fire"], Steps(PlanFor(HtnDomainTests.Guard, ("sees", true), ("ammo", 0.0))));
        Assert.Equal(["Patrol"], Steps(PlanFor(HtnDomainTests.Guard)));
    }

    [Fact]
    public void ASearch_BacksUp_WhenALaterStepCantBeDone()
    {
        var plan = PlanFor("""
            fact key = false
            goal Get
            task Get
              method Door
                Open
              method Window
                Climb
            action Open
              when key
            action Climb
            """);
        Assert.Equal(["Climb"], Steps(plan));
        Assert.Equal([1], plan.Plan!.Choices);

        // The first method looks fine until its second step can't be done: the search goes back and takes the second.
        var late = PlanFor("""
            fact power = 1
            goal Go
            task Go
              method Plugged
                Drain
                Work
              method Battery
                Work
            action Drain
              effect power = 0
            action Work
              when power > 0
            """);
        Assert.Equal(["Work"], Steps(late));
    }

    [Fact]
    public void Arguments_FlowDownTheTasks_AndIntoOperators()
    {
        var plan = PlanFor("""
            fact at = "home"
            fact steps = 0
            goal Errand
            task Errand
              method M
                Visit("shop", 2)
                Visit("bank", 3)
            task Visit(place, n)
              method M
                Walk(place, n * 10)
            action Walk(place, metres)
              effect at = place
              effect steps += metres
            """);
        Assert.Equal(["Walk(shop, 20)", "Walk(bank, 30)"], Steps(plan));
    }

    [Fact]
    public void AGoalThatCantBeReached_SaysWhy()
    {
        var result = PlanFor("""
            fact ammo = 0
            goal Shoot
            task Shoot
              method Fire when ammo > 0
                Bang
            action Bang
            """);
        Assert.False(result.IsComplete);
        Assert.Contains("No method of Shoot applies", result.Reason);

        var needs = PlanFor("""
            fact ammo = 0
            goal Shoot
            task Shoot
              method Fire
                Bang
            action Bang
              when ammo > 0
            """);
        Assert.Contains("Bang needs ammo > 0", needs.Reason);
    }

    [Fact]
    public void ADomainThatLoopsForever_GivesUp_Quickly()
    {
        var watch = Stopwatch.StartNew();
        var result = PlanFor("""
            goal Loop
            task Loop
              method Again
                Loop
            """);
        Assert.False(result.IsComplete);
        Assert.Contains("nest", result.Reason);
        Assert.True(watch.ElapsedMilliseconds < 2000);

        var wide = PlanFor("""
            goal Go
            task Go
              method A
                Go
                Go
              method B
                Go
                Go
                Fail
            action Fail
              when false
            """);
        Assert.False(wide.IsComplete);
        Assert.True(watch.ElapsedMilliseconds < 4000);
    }

    [Fact]
    public void PlansThatChooseEarlierMethods_AreBetter()
    {
        var domain = HtnDomain.Parse(HtnDomainTests.Guard);
        var seeing = domain.NewState();
        seeing[domain.FactIndex("sees")] = true;
        var fight = HtnPlanner.Plan(domain, seeing).Plan!;
        var rest = HtnPlanner.Plan(domain, domain.NewState()).Plan!;
        Assert.True(fight.IsBetterThan(rest));
        Assert.False(rest.IsBetterThan(fight));
        Assert.False(fight.IsBetterThan(fight));
    }

    [Fact]
    public void StepsRemember_WhichMethodsLedToThem()
    {
        var plan = PlanFor(HtnDomainTests.Guard, ("sees", true)).Plan!;
        Assert.Equal("BeGuard.Fight › Engage.Shoot", plan.Steps[0].Via);
    }
}

/// <summary>Operators for the Planner tests: one method per kind of action.</summary>
public sealed class GuardOps : Script
{
    public bool Sees;
    public readonly List<string> Done = [];
    public int PatrolCalls;
    public bool FireWorks = true;
    public string? MovedTo;

    bool CanSee() => Sees;

    void Aim() => Done.Add("aim");

    bool Fire()
    {
        Done.Add("fire");
        return FireWorks;
    }

    async Routine Reload()
    {
        Done.Add("reload start");
        await Wait.Seconds(0.2f);
        Done.Add("reload end");
    }

    PlanStatus Patrol()
    {
        PatrolCalls++;
        return PatrolCalls % 3 == 0 ? PlanStatus.Success : PlanStatus.Running;
    }

    PlanStatus MoveTo(string target)
    {
        MovedTo = target;
        return PlanStatus.Success;
    }
}

[Collection("Prefabs")] // HtnDomains.ProjectRoot is shared
public class PlannerComponentTests : IDisposable
{
    readonly TempDir _dir = new();

    public PlannerComponentTests()
    {
        HtnDomains.ProjectRoot = _dir.Path;
        HtnDomains.Clear();
    }

    public void Dispose()
    {
        HtnDomains.ProjectRoot = null;
        HtnDomains.Clear();
        _dir.Dispose();
    }

    (Scene Scene, Entity Guard, Planner Planner, GuardOps Ops) Setup(string domain = HtnDomainTests.Guard, string path = "Assets/AI/Guard.htn")
    {
        _dir.Write(path, domain);
        var scene = new Scene { Name = "AI" };
        var guard = new Entity { Name = "Guard" };
        var planner = new Planner { Domain = path };
        var ops = new GuardOps();
        guard.Add(planner);
        guard.Add(ops);
        scene.Attach(guard, null);
        return (scene, guard, planner, ops);
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    [Fact]
    public void ItPatrols_WithAnOperatorThatTakesSeveralFrames_AndThenPlansAgain()
    {
        var (scene, _, planner, ops) = Setup();
        using var runner = new ScriptRunner(scene);

        Run(runner, 1 / 60f);
        Assert.Equal(PlannerState.Running, planner.State);
        Assert.Equal("Patrol", planner.CurrentStep!.Action.Name);
        Assert.Equal(1, ops.PatrolCalls);

        Run(runner, 0.5f);
        Assert.True(ops.PatrolCalls > 3); // it finished at 3, planned again, and kept patrolling
        Assert.True(planner.PlansMade >= 2);
    }

    [Fact]
    public void WhenSomethingMoreImportantComesUp_ItChangesItsMind()
    {
        var (scene, _, planner, ops) = Setup();
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        Assert.Equal("Patrol", planner.CurrentStep?.Action.Name);

        ops.Sees = true; // read each frame by the domain's "sense sees = CanSee"
        Run(runner, 0.6f);
        Assert.Contains("aim", ops.Done);
        Assert.Contains("fire", ops.Done);
        Assert.NotEqual("Patrol", planner.CurrentStep?.Action.Name); // it left the patrol for the fight

        var patrols = ops.PatrolCalls;
        Run(runner, 0.3f);
        Assert.Equal(patrols, ops.PatrolCalls); // and doesn't go back while it sees something
    }

    [Fact]
    public void FinishedActions_ChangeTheFacts_AndRunningOutLeadsToAReload()
    {
        var (scene, _, planner, ops) = Setup();
        ops.Sees = true;
        using var runner = new ScriptRunner(scene);

        Run(runner, 2.5f);
        Assert.Contains("reload start", ops.Done);
        Assert.Contains("reload end", ops.Done); // a Routine, finished after its wait
        Assert.True(ops.Done.Count(d => d == "fire") >= 4); // 3 shots, a reload, then more
        Assert.InRange(planner.Get<int>("ammo"), 0, 3);
    }

    [Fact]
    public void AnActionThatFails_DropsThePlan_AndTriesAgainAfterTheDelay()
    {
        var (scene, _, planner, ops) = Setup();
        ops.Sees = true;
        ops.FireWorks = false;
        planner.RetryDelay = 1f;
        using var runner = new ScriptRunner(scene);

        Run(runner, 0.3f);
        Assert.Equal(PlannerState.NoPlan, planner.State);
        Assert.Contains("Fire failed", planner.Status);
        var fires = ops.Done.Count(d => d == "fire");
        Run(runner, 0.5f);
        Assert.Equal(fires, ops.Done.Count(d => d == "fire")); // still waiting

        Run(runner, 1f);
        Assert.True(ops.Done.Count(d => d == "fire") > fires);
    }

    [Fact]
    public void AMissingOperator_IsReported_NotSilentlySkipped()
    {
        var (scene, _, planner, _) = Setup("""
            goal Go
            task Go
              method M
                Dance
            action Dance
            """);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Equal(PlannerState.NoPlan, planner.State);
        Assert.Contains("has a method Dance", planner.Status);
    }

    [Fact]
    public void BuiltInWait_AndArguments_ReachTheScript()
    {
        var (scene, _, planner, ops) = Setup("""
            goal Go
            task Go
              method M
                Wait(0.2)
                MoveTo("player")
            action MoveTo(target)
            """);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Null(ops.MovedTo); // still waiting
        Assert.Equal("Wait(0.2) (1 of 2)", planner.Status);
        Run(runner, 0.3f);
        Assert.Equal("player", ops.MovedTo);
    }

    [Fact]
    public void ADomainWithMistakes_StopsThePlanner_WithAMessage_ThenRecoversWhenFixed()
    {
        var (scene, _, planner, ops) = Setup("goal Missing\n");
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Equal(PlannerState.DomainErrors, planner.State);
        Assert.Contains("isn't a task", planner.Status);

        _dir.Write("Assets/AI/Guard.htn", HtnDomainTests.Guard);
        File.SetLastWriteTimeUtc(Path.Combine(_dir.Path, "Assets/AI/Guard.htn"), DateTime.UtcNow.AddSeconds(5));
        HtnDomains.Clear();
        Run(runner, 0.1f);
        Assert.Equal(PlannerState.Running, planner.State);
        Assert.True(ops.PatrolCalls > 0);
    }

    [Fact]
    public void AMissingFile_IsSaid_AndSettingsSurviveSaving()
    {
        var scene = new Scene { Name = "AI" };
        var entity = new Entity { Name = "Bot" };
        entity.Add(new Planner { Domain = "Assets/AI/Nope.htn", Goal = "Idle", ReplanInterval = 0.5f, RetryDelay = 2, ApplyEffects = false, Trace = true });
        scene.Attach(entity, null);

        using (var runner = new ScriptRunner(scene)) Run(runner, 0.05f);
        var planner = entity.Get<Planner>()!;
        Assert.Equal(PlannerState.NoDomain, planner.State);
        Assert.Contains("Nope.htn", planner.Status);

        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single(e => e.Name == "Bot").Get<Planner>()!;
        Assert.Equal(("Assets/AI/Nope.htn", "Idle", 0.5f, 2f, false, true), (loaded.Domain, loaded.Goal, loaded.ReplanInterval, loaded.RetryDelay, loaded.ApplyEffects, loaded.Trace));
        Assert.DoesNotContain("facts", SceneFile.Serialize(scene), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Facts_CanBeSetFromScripts_AndReadBack()
    {
        var (scene, _, planner, _) = Setup();
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.05f);
        planner.Set("ammo", 7);
        planner.Set("mood", "angry");
        Assert.Equal(7, planner.Get<int>("ammo"));
        Assert.Equal(7.0, planner.Get<float>("ammo"));
        Assert.Equal("angry", planner.Get<string>("mood"));
        Assert.Equal(42, planner.Get("missing", 42));
    }
}

/// <summary>The sample project's guard (Assets/AI/Guard.htn with the Guard and Intruder scripts), run for real.</summary>
[Collection("Prefabs")] // HtnDomains.ProjectRoot is shared
public class SampleAiDemoTests : IDisposable
{
    static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));

    public SampleAiDemoTests()
    {
        HtnDomains.ProjectRoot = Root;
        HtnDomains.Clear();
    }

    public void Dispose()
    {
        HtnDomains.ProjectRoot = null;
        HtnDomains.Clear();
    }

    [Fact]
    public void TheSampleDomain_IsValid()
    {
        var domain = HtnDomains.Find("Assets/AI/Guard.htn")!;
        Assert.True(domain.IsValid, string.Join("\n", domain.Diagnostics));
        Assert.Empty(domain.Diagnostics);
        Assert.Equal("Guard", domain.Goal);
    }

    [Fact]
    public void TheGuard_Patrols_ThenApproachesAimsFiresAndReloads_ThenGoesBackToPatrolling()
    {
        var compiled = new Scripting.ScriptCompiler([typeof(Core.Log).Assembly.Location, typeof(Scene).Assembly.Location], Scripting.ScriptKind.Game)
            .Compile("SampleAi", [Path.Combine(Root, "Assets/Scripts/Guard.cs"), Path.Combine(Root, "Assets/Scripts/Intruder.cs")]);
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        var assembly = System.Reflection.Assembly.Load(compiled.Image!);

        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(Root, "Assets/Scenes/AI Demo.scene")));
        foreach (var entity in scene.All())
            foreach (var missing in entity.Components.OfType<MissingScript>().ToList())
            {
                entity.Remove(missing);
                entity.Add((Script)Activator.CreateInstance(assembly.GetTypes().Single(t => t.Name == missing.ScriptName && typeof(Script).IsAssignableFrom(t)))!);
            }

        var guard = scene.All().Single(e => e.Name == "Guard");
        var planner = guard.Get<Planner>()!;
        using var runner = new ScriptRunner(scene);
        var seen = new HashSet<string>();
        var shots = 0;
        for (var frame = 0; frame < 60 * 40; frame++)
        {
            runner.Tick(1 / 60f);
            if (planner.CurrentStep is { } step) seen.Add(step.Action.Name);
            Assert.InRange(planner.Get<int>("ammo"), 0, 6);
            shots = scene.All().Count(e => e.Name == "Bullet") > 0 ? shots + 1 : shots;
        }

        Assert.True(seen.Contains("Approach"), $"Approach never ran; it did: {string.Join(", ", seen)} · {planner.Status}");
        Assert.True(seen.Contains("Aim"), $"Aim never ran; it did: {string.Join(", ", seen)} · {planner.Status}");
        Assert.True(seen.Contains("Fire"), $"Fire never ran; it did: {string.Join(", ", seen)} · {planner.Status}");
        Assert.True(seen.Contains("Reload"), $"Reload never ran; it did: {string.Join(", ", seen)} · {planner.Status}");
        Assert.True(seen.Contains("GoTo"), $"GoTo never ran; it did: {string.Join(", ", seen)} · {planner.Status}");
        Assert.True(shots > 0); // bullets really flew
        Assert.DoesNotContain(scene.All(), e => float.IsNaN(e.Transform.Position.X));
        Assert.Equal(PlannerState.Running, planner.State);
    }
}
