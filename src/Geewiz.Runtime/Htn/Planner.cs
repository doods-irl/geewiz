using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What an action's method says while it works, if it isn't a routine: called every frame until it stops saying <see cref="Running"/>.</summary>
public enum PlanStatus { Running, Success, Failed }

/// <summary>What a Planner is up to.</summary>
public enum PlannerState
{
    /// <summary>It has no domain file, or the file isn't in the project.</summary>
    NoDomain,
    /// <summary>The domain file has mistakes, so nothing can be planned.</summary>
    DomainErrors,
    /// <summary>Nothing to do: the goal needs no actions right now.</summary>
    Idle,
    /// <summary>Carrying out a plan.</summary>
    Running,
    /// <summary>No plan reaches the goal in the world as it is; it looks again soon.</summary>
    NoPlan,
}

/// <summary>
/// The facts a Planner knows about the world: true/false, numbers and text by name. Scripts keep them up to date
/// (<c>planner.Set("enemyVisible", true)</c>), or the domain's <c>sense</c> lines do. Numbers are kept as doubles; <c>Get&lt;int&gt;</c> converts.
/// </summary>
public sealed class Blackboard
{
    readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public bool Has(string name) => _values.ContainsKey(name);

    public object? Get(string name) => _values.GetValueOrDefault(name);

    /// <summary>The fact converted to a type (a missing fact gives <paramref name="fallback"/>).</summary>
    public T Get<T>(string name, T fallback = default!)
    {
        if (!_values.TryGetValue(name, out var value)) return fallback;
        try { return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { return fallback; }
    }

    /// <summary>Sets a fact. Booleans, numbers and text are kept; an object is kept as its name; anything else as its text.</summary>
    public void Set(string name, object? value) => _values[name] = Normalize(value);

    public IEnumerable<KeyValuePair<string, object>> All => _values;

    internal static object Normalize(object? value) => value switch
    {
        null => "",
        bool or double or string => value,
        float f => (double)f,
        int or long or short or byte or uint or ulong or ushort or sbyte or decimal => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        Entity e => e.Name,
        Enum e => e.ToString(),
        _ => value.ToString() ?? "",
    };
}

/// <summary>Finds domain files in the open project, re-reading them when they change (checked at most twice a second).</summary>
public static class HtnDomains
{
    public const string Extension = ".htn";

    /// <summary>The open project's folder, for resolving domain paths. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    sealed record Cached(HtnDomain Domain, DateTime WrittenUtc, long CheckedAt);

    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal);

    public static bool IsDomain(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static void Clear()
    {
        lock (Files) Files.Clear();
    }

    /// <summary>The domain for a project path ("Assets/AI/Guard.htn"), or null when there is no such file.</summary>
    public static HtnDomain? Find(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || ProjectRoot is not { } root || !IsDomain(reference)) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(reference, out var cached) && now - cached.CheckedAt < 500) return cached.Domain;
            if (!File.Exists(path))
            {
                Files.Remove(reference);
                return null;
            }
            var written = File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.WrittenUtc == written)
            {
                Files[reference] = cached with { CheckedAt = now };
                return cached.Domain;
            }
            HtnDomain domain;
            try { domain = HtnDomain.Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), reference); }
            catch (IOException e)
            {
                domain = HtnDomain.Parse("", Path.GetFileNameWithoutExtension(path), reference);
                domain.Diagnostics.Add(new HtnDiagnostic(1, e.Message));
            }
            Files[reference] = new Cached(domain, written, now);
            return domain;
        }
    }

    /// <summary>Every domain file under Assets/.</summary>
    public static IReadOnlyList<string> Available() =>
        ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets"))
            ? [.. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
}

/// <summary>
/// Plans what an object does with a <b>hierarchical task network</b>. Point it at a domain file (<c>.htn</c>) that says how goals break into
/// tasks and actions, keep its facts up to date, and it makes a plan from the facts, carries it out one action at a time (each action is a method
/// of the same name on one of the object's scripts), and plans again when something goes wrong or something more important comes up.
/// <code>
/// // In a script on the same object:
/// Planner ai => Get&lt;Planner&gt;();
/// void Update() => ai.Set("enemyVisible", CanSee(player));
///
/// async Routine Fire() { Shoot(); await Wait.Seconds(0.3f); }   // an action that takes time
/// PlanStatus MoveTo(string target) { ... return arrived ? PlanStatus.Success : PlanStatus.Running; }   // called each frame
/// bool Reload() { ammo = 6; return true; }                      // an action that is done at once
/// </code>
/// </summary>
public sealed class Planner : Component
{
    /// <summary>The domain file in the project, e.g. "Assets/AI/Guard.htn".</summary>
    public string? Domain { get; set; }

    /// <summary>The task to reach. Empty: the domain's own goal.</summary>
    public string? Goal { get; set; }

    /// <summary>How often, in seconds, it checks whether something more important than the current plan has come up.</summary>
    public float ReplanInterval { get; set; } = 0.25f;

    /// <summary>How long it waits after an action fails (or no plan is found) before trying again.</summary>
    public float RetryDelay { get; set; } = 0.5f;

    /// <summary>When an action finishes, make its effects true in the facts (so facts nothing senses still follow the plan).</summary>
    public bool ApplyEffects { get; set; } = true;

    /// <summary>Write each new plan and each interruption to the console.</summary>
    public bool Trace { get; set; }

    // ---------------------------------------------------------------- what scripts and the Inspector can see

    [JsonIgnore, Hide] public Blackboard Facts { get; } = new();

    /// <summary>The domain as read now (null without a file).</summary>
    [JsonIgnore, Hide] public HtnDomain? Loaded { get; private set; }

    [JsonIgnore, Hide] public HtnPlan? Plan { get; private set; }

    /// <summary>Which step of <see cref="Plan"/> is being done.</summary>
    [JsonIgnore, Hide] public int StepIndex { get; private set; }

    [JsonIgnore, Hide] public PlannerState State { get; private set; } = PlannerState.NoDomain;

    /// <summary>One line on what it's doing or why not ("Fire (2 of 5)", "No plan: No method of Engage applies").</summary>
    [JsonIgnore, Hide] public string Status { get; private set; } = "";

    /// <summary>How many plans it has made (including ones that were thrown away).</summary>
    [JsonIgnore, Hide] public int PlansMade { get; private set; }

    /// <summary>The action being done, or null.</summary>
    [JsonIgnore, Hide] public HtnStep? CurrentStep => Plan is { } plan && StepIndex < plan.Steps.Count ? plan.Steps[StepIndex] : null;

    /// <summary>Raised when it settles on a new plan.</summary>
    public event Action<Planner>? PlanChanged;

    public T Get<T>(string fact, T fallback = default!) => Facts.Get(fact, fallback);

    public void Set(string fact, object? value) => Facts.Set(fact, value);

    /// <summary>Forgets the current plan and plans again at the next opportunity.</summary>
    public void Replan() => _replanNow = true;

    // ---------------------------------------------------------------- running

    sealed class Doing(HtnStep step)
    {
        public readonly HtnStep Step = step;
        public Script? Script;
        public MethodInfo? Method;
        public object?[] Arguments = [];
        public Routine Routine;
        public bool UsesRoutine;
        public bool Ticks;
        public bool Fresh;
        public float Until = -1;
    }

    Doing? _doing;
    bool _replanNow;
    float _nextPlanAt, _nextCheckAt;
    readonly HashSet<string> _reported = [];

    /// <summary>Every planner in the scene takes its turn (after the scripts' Update, so they've set this frame's facts).</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var entity in scene.All().ToList()) // actions can add and remove objects as they run
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var planner in entity.Components.OfType<Planner>().Where(p => p.Enabled).ToList())
            {
                try { planner.Tick(); }
                catch (Exception e) when (planner._reported.Add("tick:" + e.Message))
                {
                    Log.Error($"The planner on \"{entity.Name}\" threw (shown once): {e}");
                }
            }
        }
    }

    void Tick()
    {
        if (!LoadDomain()) return;
        var domain = Loaded!;
        Sense(domain);
        var now = Time.Elapsed;

        var goal = string.IsNullOrWhiteSpace(Goal) ? null : Goal;
        if (Plan is null)
        {
            if (!_replanNow && now < _nextPlanAt) return;
            MakePlan(domain, goal, now);
            if (Plan is null) return;
        }
        else if (_replanNow || now >= _nextCheckAt)
        {
            _nextCheckAt = now + MathF.Max(0.02f, ReplanInterval);
            _replanNow = false;
            CheckForBetter(domain, goal, now);
            if (Plan is null) return;
        }

        Run(domain, now);
    }

    // ---------------------------------------------------------------- the domain

    bool LoadDomain()
    {
        var domain = HtnDomains.Find(Domain);
        if (!ReferenceEquals(domain, Loaded))
        {
            Cancel();
            Loaded = domain;
            Plan = null;
            StepIndex = 0;
            _nextPlanAt = 0;
            if (domain is not null)
            {
                foreach (var fact in domain.Facts)
                    if (!Facts.Has(fact.Name)) Facts.Set(fact.Name, fact.Default);
                foreach (var problem in domain.Diagnostics)
                    if (problem.IsError || Trace) (problem.IsError ? Log.Error : (Action<string>)Log.Warning)($"{domain.Reference}({problem.Line}): {problem.Message}");
            }
        }
        if (domain is null)
        {
            (State, Status) = (PlannerState.NoDomain, string.IsNullOrEmpty(Domain) ? "No domain file" : $"No domain file at {Domain}");
            return false;
        }
        if (!domain.IsValid)
        {
            (State, Status) = (PlannerState.DomainErrors, $"{domain.Name} has errors: {domain.Diagnostics.First(d => d.IsError)}");
            return false;
        }
        return true;
    }

    object[] State0(HtnDomain domain)
    {
        var state = new object[domain.Facts.Count];
        for (var i = 0; i < state.Length; i++) state[i] = Facts.Get(domain.Facts[i].Name) ?? domain.Facts[i].Default;
        return state;
    }

    // ---------------------------------------------------------------- senses

    void Sense(HtnDomain domain)
    {
        foreach (var sense in domain.Senses)
        {
            if (Entity is not { } entity || OperatorOf(entity, sense.Method, 0) is not { } found)
            {
                if (_reported.Add("sense:" + sense.Method)) Log.Warning($"The planner on \"{Entity?.Name}\" reads {domain.Facts[sense.Fact].Name} from a method {sense.Method}() on one of its scripts, and there isn't one.");
                continue;
            }
            try
            {
                var result = Invoke(found.Script, found.Method, []);
                Facts.Set(domain.Facts[sense.Fact].Name, result);
            }
            catch (Exception e) when (_reported.Add("sense-run:" + sense.Method))
            {
                Log.Error($"{found.Script.GetType().Name}.{sense.Method} on \"{Entity?.Name}\" threw (shown once): {(e.InnerException ?? e)}");
            }
        }
    }

    // ---------------------------------------------------------------- planning

    void MakePlan(HtnDomain domain, string? goal, float now)
    {
        var result = HtnPlanner.Plan(domain, State0(domain), goal);
        PlansMade++;
        _replanNow = false;
        _nextCheckAt = now + MathF.Max(0.02f, ReplanInterval);
        if (result.Plan is not { } plan)
        {
            Plan = null;
            (State, Status) = (PlannerState.NoPlan, $"No plan: {result.Reason}");
            _nextPlanAt = now + MathF.Max(0.02f, RetryDelay);
            if (_reported.Add("noplan:" + result.Reason) || Trace) Log.Warning($"The planner on \"{Entity?.Name}\" found no plan for {goal ?? domain.Goal}: {result.Reason}");
            return;
        }
        Adopt(plan);
    }

    void Adopt(HtnPlan plan)
    {
        Cancel();
        Plan = plan;
        StepIndex = 0;
        if (Trace) Log.Info($"{Entity?.Name} plans: {(plan.Steps.Count == 0 ? "(nothing to do)" : plan)}");
        PlanChanged?.Invoke(this);
    }

    /// <summary>Plans again from the facts as they are: switches if that plan answers something more important, or the current step can no longer be done.</summary>
    void CheckForBetter(HtnDomain domain, string? goal, float now)
    {
        var result = HtnPlanner.Plan(domain, State0(domain), goal);
        PlansMade++;
        var plan = Plan!;
        var stillValid = CurrentStep is not { } step || StepIsPossible(step);
        if (result.Plan is { } fresh)
        {
            if (!stillValid || fresh.IsBetterThan(plan))
            {
                if (Trace) Log.Info($"{Entity?.Name} changes its mind{(stillValid ? "" : " (the current action can't go on)")}");
                Adopt(fresh);
            }
            return;
        }
        if (!stillValid)
        {
            if (Trace) Log.Info($"{Entity?.Name}'s plan no longer works: {result.Reason}");
            Cancel();
            Plan = null;
            (State, Status) = (PlannerState.NoPlan, $"No plan: {result.Reason}");
            _nextPlanAt = now + MathF.Max(0.02f, RetryDelay);
        }
    }

    bool StepIsPossible(HtnStep step)
    {
        if (step.Action.When is not { } needs) return true;
        try { return needs.Test(new HtnScope(State0(Loaded!), step.Args)); }
        catch (HtnEvalException) { return false; }
    }

    // ---------------------------------------------------------------- doing

    void Run(HtnDomain domain, float now, int chained = 0)
    {
        var plan = Plan!;
        if (StepIndex >= plan.Steps.Count)
        {
            // Done. Plan again straight away so it carries on (a plan with nothing in it waits a moment instead).
            var empty = plan.Steps.Count == 0;
            Plan = null;
            State = PlannerState.Idle;
            Status = empty ? "Nothing to do" : "Finished the plan";
            _nextPlanAt = empty ? now + MathF.Max(0.02f, ReplanInterval) : 0;
            if (!empty && chained < 32)
            {
                MakePlan(domain, string.IsNullOrWhiteSpace(Goal) ? null : Goal, now);
                if (Plan is not null) Run(domain, now, chained + 1);
            }
            return;
        }

        var step = plan.Steps[StepIndex];
        if (_doing is null || !ReferenceEquals(_doing.Step, step))
        {
            if (!StepIsPossible(step)) { Fail(step, now, $"{step.Action.Name} can't be done now ({step.Action.When?.Text})"); return; }
            if (!Begin(step, now, out var finishedAtOnce, out var problem)) { Fail(step, now, problem); return; }
            if (finishedAtOnce)
            {
                Finish(step);
                if (chained < 32) Run(domain, now, chained + 1); // what takes no time doesn't take a frame
                return;
            }
        }

        State = PlannerState.Running;
        Status = $"{step} ({StepIndex + 1} of {plan.Steps.Count})";
        switch (Poll(now))
        {
            case PlanStatus.Success:
                Finish(step);
                if (chained < 32) Run(domain, now, chained + 1);
                break;
            case PlanStatus.Failed: Fail(step, now, $"{step} failed"); break;
        }
    }

    void Finish(HtnStep step)
    {
        _doing = null;
        if (ApplyEffects && step.Action.Effects.Count > 0 && Loaded is { } domain)
        {
            var state = State0(domain);
            var scope = new HtnScope(state, step.Args);
            try
            {
                foreach (var effect in step.Action.Effects) state[effect.Fact] = effect.Value.Eval(scope);
                foreach (var effect in step.Action.Effects) Facts.Set(domain.Facts[effect.Fact].Name, state[effect.Fact]);
            }
            catch (HtnEvalException e) { Log.Warning($"The effects of {step} on \"{Entity?.Name}\" couldn't be applied: {e.Message}"); }
        }
        StepIndex++;
    }

    void Fail(HtnStep step, float now, string? why)
    {
        Cancel();
        Plan = null;
        (State, Status) = (PlannerState.NoPlan, why ?? $"{step} failed");
        _nextPlanAt = now + MathF.Max(0.02f, RetryDelay);
        if (Trace || _reported.Add("fail:" + step.Action.Name + why)) Log.Warning($"The planner on \"{Entity?.Name}\": {Status}");
    }

    /// <summary>Stops what is being done (a routine's finally blocks run).</summary>
    void Cancel()
    {
        if (_doing is { UsesRoutine: true } doing) doing.Routine.Stop();
        _doing = null;
    }

    // ---------------------------------------------------------------- operators

    bool Begin(HtnStep step, float now, out bool finishedAtOnce, out string? problem)
    {
        finishedAtOnce = false;
        problem = null;
        var action = step.Action;
        var args = EvaluateOperatorArguments(step);
        if (args is null) { problem = $"The arguments of {action.Name} couldn't be worked out"; return false; }

        var doing = new Doing(step);
        if (Entity is { } entity && OperatorOf(entity, action.Operator, args.Length) is { } found)
        {
            doing.Script = found.Script;
            doing.Method = found.Method;
            if (!ConvertArguments(found.Method, args, entity, out var converted, out problem)) return false;
            doing.Arguments = converted;
            _doing = doing;
            try
            {
                var result = Invoke(found.Script, found.Method, converted);
                switch (result)
                {
                    case Routine routine:
                        doing.UsesRoutine = true;
                        var previous = ScriptRunner.CurrentScript;
                        ScriptRunner.CurrentScript = found.Script;
                        try { doing.Routine = default(Routine).Run(routine); }
                        finally { ScriptRunner.CurrentScript = previous; }
                        break;
                    case PlanStatus status:
                        if (status == PlanStatus.Running) (doing.Ticks, doing.Fresh) = (true, true);
                        else (finishedAtOnce, problem) = (status == PlanStatus.Success, status == PlanStatus.Failed ? $"{step} failed" : null);
                        break;
                    case bool ok:
                        (finishedAtOnce, problem) = (ok, ok ? null : $"{step} failed");
                        break;
                    default:
                        finishedAtOnce = true;
                        break;
                }
            }
            catch (Exception e)
            {
                _doing = null;
                problem = $"{action.Operator} threw: {(e.InnerException ?? e).Message}";
                if (_reported.Add("throw:" + action.Operator)) Log.Error($"{found.Script.GetType().Name}.{action.Operator} on \"{entity.Name}\" threw (shown once): {(e.InnerException ?? e)}");
                return false;
            }
            if (problem is not null) { _doing = null; return false; }
            if (finishedAtOnce) _doing = null;
            return true;
        }

        switch (action.Operator)
        {
            case "Wait":
                doing.Until = now + (args.Length > 0 && args[0] is double seconds ? (float)Math.Max(0, seconds) : 0);
                _doing = doing;
                return true;
            case "Log":
                Log.Info(args.Length > 0 ? HtnExpr.Show(args[0]) : "");
                finishedAtOnce = true;
                return true;
            default:
                problem = $"No script on \"{Entity?.Name}\" has a method {action.Operator}({args.Length} argument{(args.Length == 1 ? "" : "s")}) to do {action.Name}";
                return false;
        }
    }

    object[]? EvaluateOperatorArguments(HtnStep step)
    {
        var args = new object[step.Action.OperatorArgs.Length];
        try
        {
            var scope = new HtnScope(State0(Loaded!), step.Args);
            for (var i = 0; i < args.Length; i++) args[i] = step.Action.OperatorArgs[i].Eval(scope);
            return args;
        }
        catch (HtnEvalException e)
        {
            Log.Warning($"The planner on \"{Entity?.Name}\": {e.Message}");
            return null;
        }
    }

    PlanStatus Poll(float now)
    {
        var doing = _doing!;
        if (doing.Until >= 0) return now >= doing.Until ? PlanStatus.Success : PlanStatus.Running;
        if (doing.UsesRoutine)
            return doing.Routine.Status switch
            {
                RoutineStatus.Done => PlanStatus.Success,
                RoutineStatus.Failed or RoutineStatus.Stopped => PlanStatus.Failed,
                _ => PlanStatus.Running,
            };
        if (!doing.Ticks) return PlanStatus.Success;
        if (doing.Fresh)
        {
            doing.Fresh = false; // it was just called to start it
            return PlanStatus.Running;
        }
        try
        {
            return Invoke(doing.Script!, doing.Method!, doing.Arguments) is PlanStatus status ? status : PlanStatus.Failed;
        }
        catch (Exception e)
        {
            if (_reported.Add("throw:" + doing.Step.Action.Operator)) Log.Error($"{doing.Script!.GetType().Name}.{doing.Step.Action.Operator} on \"{Entity?.Name}\" threw (shown once): {(e.InnerException ?? e)}");
            return PlanStatus.Failed;
        }
    }

    static object? Invoke(Script script, MethodInfo method, object?[] arguments)
    {
        var previous = ScriptRunner.CurrentScript;
        ScriptRunner.CurrentScript = script;
        try { return method.Invoke(script, arguments); }
        finally { ScriptRunner.CurrentScript = previous; }
    }

    // ---------------------------------------------------------------- finding methods

    static readonly ConditionalWeakTable<Type, Dictionary<(string, int), MethodInfo?>> Methods = new();

    /// <summary>The first enabled script on the object with a method of this name taking this many arguments.</summary>
    internal static (Script Script, MethodInfo Method)? OperatorOf(Entity entity, string name, int arguments)
    {
        foreach (var script in entity.Components.OfType<Script>().Where(s => s.Enabled))
        {
            var cache = Methods.GetValue(script.GetType(), static _ => []);
            if (!cache.TryGetValue((name, arguments), out var method))
            {
                method = script.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == arguments && m.DeclaringType != typeof(Script) && m.DeclaringType != typeof(Component)
                        && m.DeclaringType != typeof(object));
                cache[(name, arguments)] = method;
            }
            if (method is not null) return (script, method);
        }
        return null;
    }

    static bool ConvertArguments(MethodInfo method, object[] args, Entity context, out object?[] converted, out string? problem)
    {
        problem = null;
        var parameters = method.GetParameters();
        converted = new object?[args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var type = parameters[i].ParameterType;
            var value = args[i];
            try
            {
                converted[i] = type switch
                {
                    _ when type == typeof(string) => HtnExpr.Show(value),
                    _ when type == typeof(Entity) => context.Scene?.All().FirstOrDefault(e => e.Name == HtnExpr.Show(value)) ?? throw new InvalidCastException($"no object is called \"{HtnExpr.Show(value)}\""),
                    _ when type == typeof(bool) => value is bool b ? b : throw new InvalidCastException("a true/false is needed"),
                    _ when type.IsEnum => Enum.Parse(type, HtnExpr.Show(value), ignoreCase: true),
                    _ => Convert.ChangeType(value, type, CultureInfo.InvariantCulture),
                };
            }
            catch (Exception e) when (e is InvalidCastException or FormatException or ArgumentException or OverflowException)
            {
                problem = $"{method.Name}'s parameter {parameters[i].Name}: {e.Message}";
                return false;
            }
        }
        return true;
    }
}
