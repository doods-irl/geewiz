namespace Geewiz.Editor.Builtins;

/// <summary>Timeline transport and scrubber; the asset's tracks remain ordinary file-backed data.</summary>
public static class TimelineInspector
{
    [ComponentInspector(typeof(Timeline))]
    public static void Draw(Gui gui, IEditorContext editor, Timeline timeline, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Timeline)).ToDictionary(m => m.Name);
        void Field(string name) => members.Draw(gui, editor, timeline, all[name]);

        Field(nameof(Timeline.Asset));
        Field(nameof(Timeline.PlayOnAwake));
        Field(nameof(Timeline.Loop));
        Field(nameof(Timeline.Speed));

        gui.Separator();
        gui.Heading("Sequencer");
        if (timeline.Asset is not { } asset)
        {
            gui.Paragraph("The Timeline panel makes a file for it, and records what you change as keys: positions, lights, and any setting of any object.", TextTone.Muted);
            if (gui.Button("Open the Timeline Panel")) editor.Panels.Open("geewiz.timeline");
            return;
        }

        gui.Text($"{asset.Tracks.Count} track{(asset.Tracks.Count == 1 ? "" : "s")} · {asset.Events.Count} event{(asset.Events.Count == 1 ? "" : "s")} · {asset.Duration:0.##} s", TextTone.Muted);
        // Only in the running game: in the scene being edited this would move its objects for good (the panel's preview puts them back).
        if (editor.PlayMode.IsPlaying)
        {
            var time = timeline.Time;
            if (gui.Slider("Time", ref time, 0, MathF.Max(0.01f, asset.Duration))) timeline.Seek(time);
            if (gui.Button(timeline.IsPlaying ? "Pause" : "Play")) { if (timeline.IsPlaying) timeline.Pause(); else timeline.Play(); }
            gui.SameLine();
            if (gui.Button("Stop")) timeline.Stop();
            gui.SameLine();
        }
        if (gui.Button("Edit Keys")) editor.Panels.Open("geewiz.timeline");
    }
}
