namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for a <see cref="Zone"/>: its space, what it looks for, and what is inside right now (while editing too).</summary>
public static class ZoneInspector
{
    [ComponentInspector(typeof(Zone))]
    public static void Draw(Gui gui, IEditorContext editor, Zone zone, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Zone)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto)
        {
            members.Draw(gui, editor, zone, all[name], min: min, max: max, style: style);
            gui.Tooltip(tip);
        }
        Field(nameof(Zone.Shape), "The space it watches", style: FieldStyle.Segmented);
        if (zone.Shape == ZoneShape.Box) Field(nameof(Zone.Size), "Width, height and depth in metres, centred on this object (it turns with the object)");
        else Field(nameof(Zone.Radius), "The ball's radius in metres", .1f, 100);
        Field(nameof(Zone.Finds), "Moving Things: characters, rigidbodies, ragdolls, vehicles and agents. Solid Things: anything with a collider too. Everything: every active object");
        Field(nameof(Zone.CountsWhen), "Touching: as soon as any of it is inside. Middle: when its middle is. Whole: only when all of it is", style: FieldStyle.Segmented);
        Field(nameof(Zone.OnlyTagged), "Only objects with this tag, such as player (empty: any). Several with commas: any one of them will do");

        var inside = editor.PlayMode.IsPlaying ? zone.Inside : zone.Preview();
        if (!gui.Section($"Inside now ({inside.Count})###zoneInside")) return;
        using var indent = gui.Indent();
        if (inside.Count == 0) gui.Paragraph("Nothing is inside.", TextTone.Muted);
        foreach (var entity in inside.Take(50))
        {
            using var id = gui.Id(entity.Id.ToString());
            var tags = entity.SavedTags is { } named ? $"  ·  {string.Join(", ", named)}" : "";
            var time = editor.PlayMode.IsPlaying ? $"  ·  {zone.TimeInside(entity):0.0} s" : "";
            if (gui.Selectable($"{entity.Name}{tags}{time}", false)) editor.Selection.Select(entity);
        }
        if (inside.Count > 50) gui.Text($"and {inside.Count - 50} more", TextTone.Muted);
        gui.Paragraph($"In a script: Zone.Find(\"{zone.Entity?.Name}\")!.Inside, or [\"player\"] for what has that tag. Scripts on this object hear OnZoneEnter(Entity) and OnZoneExit(Entity).", TextTone.Muted);
    }
}
