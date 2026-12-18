namespace Geewiz.Editor.Builtins;

/// <summary>
/// The line at the top of a component that belongs to a family (<see cref="ComponentFamilyAttribute"/>): which tier it is, and a way to change to another. Changing keeps every
/// setting the other tier has too, and says which it could not carry over; undo puts the old component back.
/// </summary>
public static class ComponentTierBar
{
    /// <summary>Draws the bar for <paramref name="component"/> (nothing if it has no other tiers to change to). True when the component was changed, so the caller should stop drawing this frame.</summary>
    public static bool Draw(Gui gui, IEditorContext editor, Entity entity, Component component)
    {
        if (ComponentFamilies.Of(component.GetType()) is not { } own) return false;
        var alternatives = ComponentFamilies.Alternatives(component.GetType());
        if (alternatives.Count == 0) return false;

        gui.Text($"{own.Family} · {own.Tier}" + (own.Summary is { } summary ? $" — {summary}" : ""), TextTone.Muted);
        var labels = new List<string> { "Change tier..." };
        labels.AddRange(alternatives.Select(a => $"{a.Tier}: {a.Type.Name}" + (entity.Components.Any(c => c.GetType() == a.Type) ? "  (already on this object)" : "")));
        var choice = 0;
        gui.NextItemWidth(-1);
        if (!gui.Dropdown("##tier", ref choice, labels) || choice <= 0) return false;
        var target = alternatives[choice - 1];
        if (entity.Components.Any(c => c.GetType() == target.Type)) return false;

        ComponentConversion? conversion = null;
        editor.Undo.Execute($"Change {own.Family} to {target.Tier}",
            () =>
            {
                if (conversion is null) conversion = ComponentFamilies.Convert(entity, component, target.Type);
                else entity.Replace(component, conversion.Result);
                editor.Scenes.MarkDirty();
            },
            () =>
            {
                if (conversion is { } done) entity.Replace(done.Result, component);
                editor.Scenes.MarkDirty();
            });
        if (conversion is { Dropped.Count: > 0 } c)
            Core.Log.Info($"Changed {own.Family} to {target.Tier}: {string.Join(", ", c.Dropped)} {(c.Dropped.Count == 1 ? "has" : "have")} no place there and {(c.Dropped.Count == 1 ? "was" : "were")} left behind (undo brings them back).");
        return true;
    }
}
