// An editor script: compiled by the editor when you save it, no project file or build needed.
// Edit anything below and save; the panel reloads in place and keeps the notes you typed.

[Panel("Notes", Id = "sample.notes", Zone = DockZone.Right)]
public sealed class NotesPanel : EditorPanel
{
    [Persist] string _notes = "Type here. These notes survive script reloads and editor restarts.";
    [Persist] bool _showCount = true;

    protected override void OnGui(Gui gui)
    {
        gui.Heading("Project notes");
        gui.TextArea("##notes", ref _notes, height: 160);
        gui.Toggle("Show word count", ref _showCount);
        if (_showCount)
            gui.Text($"{WordCount(_notes)} words", TextTone.Muted);
    }

    static int WordCount(string text) =>
        text.Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
}
