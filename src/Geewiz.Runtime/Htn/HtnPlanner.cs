namespace Geewiz;

/// <summary>One thing a plan does: an action, the arguments it was given, and which methods led to it.</summary>
public sealed class HtnStep(HtnAction action, object[] args, string via)
{
    public HtnAction Action { get; } = action;
    public object[] Args { get; } = args;

    /// <summary>The methods that were chosen on the way here, outermost first ("BeGuard.Engage › Engage.Shoot").</summary>
    public string Via { get; } = via;

    /// <summary>"Fire", or "MoveTo(enemy)".</summary>
    public override string ToString() => Args.Length == 0 ? Action.Name : $"{Action.Name}({string.Join(", ", Args.Select(HtnExpr.Show))})";
}

/// <summary>A list of actions that reaches a goal, and the choices made to get there.</summary>
public sealed class HtnPlan(IReadOnlyList<HtnStep> steps, int[] choices)
{
    public IReadOnlyList<HtnStep> Steps { get; } = steps;

    /// <summary>
    /// The method chosen for each compound task along the way (as its position in the task's list: 0 is the first). A plan whose
    /// choices come out earlier in the lists answers a more important situation, so it is "better".
    /// </summary>
    public int[] Choices { get; } = choices;

    /// <summary>True when this plan made earlier (more important) choices than <paramref name="other"/>, at the first place they differ.</summary>
    public bool IsBetterThan(HtnPlan other)
    {
        var shared = Math.Min(Choices.Length, other.Choices.Length);
        for (var i = 0; i < shared; i++)
            if (Choices[i] != other.Choices[i]) return Choices[i] < other.Choices[i];
        return false;
    }

    public override string ToString() => string.Join(" → ", Steps.Select(s => s.ToString()));
}

/// <summary>What a search came to: a plan, or why not.</summary>
public sealed class HtnResult
{
    public HtnPlan? Plan { get; init; }

    /// <summary>When there's no plan: the most telling reason found ("Fire needs ammo > 0").</summary>
    public string? Reason { get; init; }

    /// <summary>How many steps of the search were taken.</summary>
    public int Nodes { get; init; }

    public bool IsComplete => Plan is not null;
}

/// <summary>
/// Plans by decomposition: the goal task is broken into smaller tasks by the first of its methods whose condition holds, and so on down to
/// actions, tracking how each action changes the facts so later conditions see the world as it will be. If a choice leads nowhere the search
/// backs up and tries the next method. Searching is cheap and finds the first plan in the order the domain is written, so a domain's methods
/// are its priorities.
/// </summary>
public static class HtnPlanner
{
    /// <summary>The most search steps for one plan; past this the search gives up (a domain that recurses forever).</summary>
    public const int MaxNodes = 20_000;

    /// <summary>The deepest nesting of tasks.</summary>
    public const int MaxDepth = 200;

    sealed record Node(HtnTask Task, HtnExpr[] ArgExprs, object[] CallerArgs, Link? Via, Node? Next);

    sealed record Link(HtnCompound Task, HtnMethod Method, Link? Parent);

    sealed class Search
    {
        public int Nodes;
        public readonly List<HtnStep> Steps = [];
        public readonly List<int> Choices = [];
        public string? Reason;
        int _reasonDepth = -1;

        public bool Solve(Node? node, object[] state, int depth)
        {
            if (node is null) return true;
            if (++Nodes > MaxNodes) { Note(depth + 1000, "The search gave up: the domain nests or repeats without end"); return false; }
            if (depth > MaxDepth) { Note(depth, "Tasks nest too deeply (a task that calls itself without changing anything?)"); return false; }

            object[] args;
            try
            {
                args = new object[node.ArgExprs.Length];
                var scope = new HtnScope(state, node.CallerArgs);
                for (var i = 0; i < args.Length; i++) args[i] = node.ArgExprs[i].Eval(scope);
            }
            catch (HtnEvalException e) { Note(depth, e.Message); return false; }

            var here = new HtnScope(state, args);
            if (node.Task is HtnAction action)
            {
                try
                {
                    if (action.When is { } needs && !needs.Test(here)) { Note(depth, $"{action.Name} needs {needs.Text}"); return false; }
                    var next = (object[])state.Clone();
                    var after = new HtnScope(next, args);
                    foreach (var effect in action.Effects) next[effect.Fact] = effect.Value.Eval(after);
                    Steps.Add(new HtnStep(action, args, ViaText(node.Via)));
                    if (Solve(node.Next, next, depth + 1)) return true;
                    Steps.RemoveAt(Steps.Count - 1);
                }
                catch (HtnEvalException e) { Note(depth, e.Message); }
                return false;
            }

            var compound = (HtnCompound)node.Task;
            var anyApplied = false;
            for (var i = 0; i < compound.Methods.Count; i++)
            {
                var method = compound.Methods[i];
                try
                {
                    if (method.When is { } when && !when.Test(here)) continue;
                }
                catch (HtnEvalException e) { Note(depth, e.Message); continue; }
                anyApplied = true;

                var link = new Link(compound, method, node.Via);
                var rest = node.Next;
                for (var j = method.Subtasks.Count - 1; j >= 0; j--)
                    rest = new Node(method.Subtasks[j].Task!, method.Subtasks[j].Args, args, link, rest);
                Choices.Add(i);
                if (Solve(rest, state, depth + 1)) return true;
                Choices.RemoveAt(Choices.Count - 1);
            }
            if (!anyApplied) Note(depth, $"No method of {compound.Name} applies");
            return false;
        }

        void Note(int depth, string reason)
        {
            if (depth <= _reasonDepth) return;
            (_reasonDepth, Reason) = (depth, reason);
        }

        static string ViaText(Link? link)
        {
            var parts = new List<string>();
            for (; link is not null; link = link.Parent) parts.Add($"{link.Task.Name}.{link.Method.Label}");
            parts.Reverse();
            return string.Join(" › ", parts);
        }
    }

    /// <summary>
    /// Plans how to do <paramref name="goal"/> (a task with no parameters) starting from <paramref name="state"/>, which has a value for
    /// each of the domain's facts in order. The state isn't changed.
    /// </summary>
    public static HtnResult Plan(HtnDomain domain, object[] state, string? goal = null)
    {
        goal ??= domain.Goal;
        if (!domain.IsValid) return new HtnResult { Reason = $"The domain has errors ({domain.Diagnostics.First(d => d.IsError)})" };
        if (goal is null) return new HtnResult { Reason = "There's no goal" };
        if (domain.Find(goal) is not { } task) return new HtnResult { Reason = $"There's no task called {goal}" };
        if (task.Parameters.Length > 0) return new HtnResult { Reason = $"{goal} takes arguments, so it can't be a goal" };

        var search = new Search();
        var found = search.Solve(new Node(task, [], [], null, null), state, 0);
        return found
            ? new HtnResult { Plan = new HtnPlan([.. search.Steps], [.. search.Choices]), Nodes = search.Nodes }
            : new HtnResult { Reason = search.Reason ?? $"Nothing reaches {goal}", Nodes = search.Nodes };
    }
}
