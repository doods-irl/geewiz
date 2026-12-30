namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Inspector's Tags row: a button per tag (click to take it off) and + to add one, typed or picked from those the scene already uses. With several objects selected, a tag
/// they don't all have is shown with ≠ and clicking it gives it to the rest; adding and removing reach every selected object. One undo step each.
/// </summary>
public static class TagField
{
    const string Popup = "##tagPopup";
    static string _typed = "";

    public static void Draw(Gui gui, IEditorContext editor, Entity entity, IReadOnlyList<object>? others = null)
    {
        using var id = gui.Id("tags");
        Entity[] all = [entity, .. others?.OfType<Entity>() ?? []];
        gui.FieldLabel("Tags");
        var used = 0f;
        foreach (var tag in all.SelectMany(e => e.Tags.Select(t => t.Value)).Distinct().Order(StringComparer.Ordinal).ToList())
        {
            var shared = all.All(e => e.HasTag(tag));
            var text = shared ? $"{tag}  ×" : $"≠ {tag}";
            if (used > 0)
            {
                var wide = gui.MeasureText(text, 13).X + 22;
                if (used + wide < gui.AvailableWidth * .95f) gui.SameLine(); else used = 0;
            }
            if (gui.Button($"{text}##tag:{tag}")) Change(editor, all, tag, add: !shared);
            gui.Tooltip(shared ? $"Take the tag {tag} off" : $"Only some of the selected objects have {tag}: click to give it to all of them");
            used += gui.MeasureText(text, 13).X + 22;
        }
        if (used > 0) gui.SameLine();
        if (gui.Button("+##addTag")) { _typed = ""; gui.OpenPopup(Popup); }
        gui.Tooltip("Tags say what an object is (enemy, door.locked). Scripts ask with HasTag(\"enemy\") and FindTagged(\"enemy\"), Zones can take only one tag, and #enemy finds them in the Hierarchy");
        if (!gui.Popup(Popup)) return;
        gui.SearchField("##newTag", ref _typed, "A new tag, or find one", 64);
        var wanted = Clean(_typed);
        if (wanted.Length > 0 && !all.All(e => e.HasTag(wanted)) && (gui.MenuItem($"Add \"{wanted}\"") || gui.KeyPressed("Enter"))) { Change(editor, all, wanted, add: true); _typed = ""; }
        foreach (var known in Known(editor.Scenes.Active).Where(t => t != wanted && t.Contains(wanted, StringComparison.Ordinal) && !all.All(e => e.HasTag(t))).Take(20))
            if (gui.MenuItem(known)) Change(editor, all, known, add: true);
        gui.EndContextMenu();
    }

    /// <summary>A tag as it is kept: small letters, no space at the ends, single spaces turned into dashes (a search word can't have a space in it).</summary>
    public static string Clean(string typed) => string.Join('-', typed.Trim().TrimStart('#').ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The tags in use in a scene, in alphabetical order.</summary>
    public static IReadOnlyList<string> Known(Scene scene) => [.. scene.All().SelectMany(e => e.Tags.Select(t => t.Value)).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Adds a tag to the objects, or takes it off them, as one undo step.</summary>
    public static void Change(IEditorContext editor, IEnumerable<Entity> objects, string tag, bool add)
    {
        var touched = objects.Where(e => e.HasTag(tag) != add).ToList();
        if (touched.Count == 0) return;
        void Set(bool on)
        {
            foreach (var e in touched) if (on) e.Tags.Add(tag); else e.Tags.Remove(tag);
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute(add ? $"Add Tag {tag}" : $"Remove Tag {tag}", () => Set(add), () => Set(!add));
    }
}
