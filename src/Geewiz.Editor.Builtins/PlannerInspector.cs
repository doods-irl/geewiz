namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Planner's Inspector: which domain file it plans with and the goal, how it behaves, any mistakes in the file, and, while the game
/// runs, what it is doing: the plan with the current step marked, and the facts it is planning from.
/// </summary>
public static class PlannerInspector
{
    const string DefaultGoal = "The domain's goal";

    [ComponentInspector(typeof(Planner))]
    public static void Draw(Gui gui, IEditorContext editor, Planner planner, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Planner)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, planner, all[name], min: min, max: max);

        DrawDomain(gui, editor, planner);
        var domain = HtnDomains.Find(planner.Domain);
        if (domain is { IsValid: true }) DrawGoal(gui, editor, planner, domain);

        Field(nameof(Planner.ReplanInterval), 0.02f, 5);
        gui.Tooltip("How often, in seconds, it checks whether something more important than the current plan has come up");
        Field(nameof(Planner.RetryDelay), 0.02f, 10);
        gui.Tooltip("How long it waits after an action fails, or no plan is found, before trying again");
        Field(nameof(Planner.ApplyEffects));
        gui.Tooltip("When an action finishes, make its effects true in the facts, so facts that nothing senses still follow the plan");
        Field(nameof(Planner.Trace));
        gui.Tooltip("Write each new plan and each change of mind to the console");

        if (domain is not null) DrawMistakes(gui, editor, planner, domain);
        if (editor.PlayMode.State != PlayState.Editing) DrawRunning(gui, planner);
        else if (domain is { IsValid: true }) DrawDomainOutline(gui, domain);

        gui.Paragraph("Scripts on this object give it facts (Get<Planner>().Set(\"enemyVisible\", true)) and do its actions: each action runs the method of the same name.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- domain and goal

    static void DrawDomain(Gui gui, IEditorContext editor, Planner planner)
    {
        var result = gui.Slot("Domain", planner.Domain is { } path ? Path.GetFileName(path) : null, AssetSlots.Domain(editor, planner.Domain));
        if (result.Chosen is { } file) SetDomain(editor, planner, file);
        else if (result.Cleared) SetDomain(editor, planner, null);
        if (result.Reveal) AssetSlots.Reveal(editor, planner.Domain);

        if (editor.Project.Root is not { } root) return;
        if (planner.Domain is { } current && File.Exists(Path.Combine(root, current)))
        {
            if (gui.Button("Edit Domain##planner")) editor.Project.OpenInCodeEditor(Path.Combine(root, current));
            gui.Tooltip("Opens the .htn file: tasks, methods and actions are plain text");
        }
        else if (planner.Domain is null && gui.Button("New Domain##planner"))
        {
            var created = Path.GetRelativePath(root, ProjectFiles.NewDomain(Path.Combine(root, "Assets", "AI"))).Replace('\\', '/');
            SetDomain(editor, planner, created);
            editor.Project.OpenInCodeEditor(Path.Combine(root, created));
        }
    }

    static void SetDomain(IEditorContext editor, Planner planner, string? domain)
    {
        var before = planner.Domain;
        editor.Undo.Execute(domain is null ? "Clear Domain" : "Set Domain",
            () => { planner.Domain = domain; editor.Scenes.MarkDirty(); },
            () => { planner.Domain = before; editor.Scenes.MarkDirty(); });
    }

    static void DrawGoal(Gui gui, IEditorContext editor, Planner planner, HtnDomain domain)
    {
        var goals = domain.Compounds.Where(c => c.Parameters.Length == 0).Select(c => c.Name).Order(StringComparer.Ordinal).ToList();
        var options = new List<string> { domain.Goal is { } own ? $"{DefaultGoal} ({own})" : DefaultGoal };
        options.AddRange(goals);
        var index = planner.Goal is { } named && goals.IndexOf(named) is var at and >= 0 ? at + 1 : 0;
        var chosen = index;
        if (!gui.Dropdown("Goal", ref chosen, options) || chosen == index) return;
        var before = planner.Goal;
        var after = chosen == 0 ? null : goals[chosen - 1];
        editor.Undo.Execute("Set Goal", () => { planner.Goal = after; editor.Scenes.MarkDirty(); }, () => { planner.Goal = before; editor.Scenes.MarkDirty(); });
    }

    // ---------------------------------------------------------------- the file

    static void DrawMistakes(Gui gui, IEditorContext editor, Planner planner, HtnDomain domain)
    {
        var problems = domain.Diagnostics.Where(d => d.IsError || editor.PlayMode.State == PlayState.Editing).ToList();
        if (problems.Count == 0) return;
        foreach (var problem in problems.Take(6))
        {
            gui.Text($"{Path.GetFileName(domain.Reference)}, line {problem.Line}: {problem.Message}", problem.IsError ? TextTone.Error : TextTone.Warning);
            if (gui.ItemClicked && editor.Project.Root is { } root && domain.Reference is { } reference)
                editor.Project.OpenInCodeEditor(Path.Combine(root, reference), problem.Line);
        }
        if (problems.Count > 6) gui.Text($"…and {problems.Count - 6} more", TextTone.Muted);
    }

    static void DrawDomainOutline(Gui gui, HtnDomain domain)
    {
        if (!gui.Section("Domain", defaultOpen: false)) return;
        foreach (var fact in domain.Facts) gui.LabeledValue(fact.Name, HtnExpr.Show(fact.Default));
        gui.Separator();
        foreach (var line in domain.Outline()) gui.Text(line, line.StartsWith("  ") ? TextTone.Muted : TextTone.Normal);
    }

    // ---------------------------------------------------------------- playing

    static void DrawRunning(Gui gui, Planner planner)
    {
        gui.Separator();
        var tone = planner.State switch
        {
            PlannerState.Running => TextTone.Accent,
            PlannerState.NoPlan => TextTone.Warning,
            PlannerState.DomainErrors or PlannerState.NoDomain => TextTone.Error,
            _ => TextTone.Muted,
        };
        gui.Paragraph(planner.Status.Length > 0 ? planner.Status : "Waiting for the game to start", tone);

        if (planner.Plan is { Steps.Count: > 0 } plan && gui.Section("Plan", defaultOpen: true))
        {
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var current = i == planner.StepIndex;
                gui.Text($"{(current ? "> " : "  ")}{i + 1}. {plan.Steps[i]}", current ? TextTone.Accent : i < planner.StepIndex ? TextTone.Muted : TextTone.Normal);
                if (plan.Steps[i].Via.Length > 0) gui.Tooltip(plan.Steps[i].Via);
            }
        }

        if (planner.Loaded is { } domain && gui.Section("Facts", defaultOpen: true))
        {
            foreach (var fact in domain.Facts)
                gui.LabeledValue(fact.Name, HtnExpr.Show(planner.Facts.Get(fact.Name) ?? fact.Default));
        }

        if (gui.Button("Replan Now##planner")) planner.Replan();
        gui.Tooltip($"Plans again from the facts as they are. {planner.PlansMade} plans made so far");
    }
}
