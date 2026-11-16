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
            gui.Paragraph("Assign a TimelineAsset to add property tracks, camera or spline motion, audio cues and script events.", TextTone.Muted);
            return;
        }

        var time = timeline.Time;
        if (gui.Slider("Time", ref time, 0, MathF.Max(0.01f, asset.Duration))) timeline.Seek(time);
        gui.Text($"{asset.Tracks.Count} track{(asset.Tracks.Count == 1 ? "" : "s")} · {asset.Events.Count} event{(asset.Events.Count == 1 ? "" : "s")} · {asset.Duration:0.##} s", TextTone.Muted);
        if (gui.Button(timeline.IsPlaying ? "Pause" : "Play")) { if (timeline.IsPlaying) timeline.Pause(); else timeline.Play(); }
        gui.SameLine();
        if (gui.Button("Stop")) timeline.Stop();
    }
}
