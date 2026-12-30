using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Listening to sound files in the editor: one preview at a time, evenly in your ears.</summary>
public static class AudioPreview
{
    /// <summary>Plays the file (or stops it, if it's the one playing). Does nothing where there's no sound system (tests).</summary>
    public static void Toggle(string path, float volume = 1f, float pitch = 1f, bool loop = false, string? bus = null)
    {
        if (AudioSystem.Preview is not { } system) return;
        if (IsPlaying(path)) system.StopPreview();
        else system.PreviewClip(path, volume, pitch, loop, bus);
    }

    public static bool IsPlaying(string path) => AudioSystem.Preview is { IsPreviewing: true } system && system.PreviewPath == path;

    public static float Time => AudioSystem.Preview?.PreviewTime ?? 0;

    static readonly Vector4 Wave = new(0.35f, 0.62f, 0.95f, 1);
    static readonly Vector4 Played = new(0.75f, 0.88f, 1f, 1);
    static readonly Vector4 Clipped = new(1f, 0.35f, 0.3f, 1);

    /// <summary>
    /// The sound's waveform (click to listen from there; a white line follows the playing position), a Play / Stop button and the position,
    /// its length, rate and loudness, and warnings: clipping, silence at either end, a loop that clicks. <paramref name="liveTime"/> is the
    /// position of a source that is playing in the game, if any.
    /// </summary>
    public static void Draw(Gui gui, string path, float volume = 1f, float pitch = 1f, bool loop = false, string? bus = null, float? liveTime = null)
    {
        var clip = AudioClips.Load(path);
        if (clip is null) return;
        var playing = IsPlaying(path);
        DrawWaveform(gui, clip, path, volume, pitch, loop, bus, playing ? Time : liveTime);

        using (gui.Disabled(AudioSystem.Preview is null))
            if (gui.Button((playing ? "Stop" : "Play") + "##preview")) Toggle(path, volume, pitch, loop, bus);
        gui.Tooltip(AudioSystem.Preview is null ? "No sound output here." : "Listen to it (not from a place in the world: this is the sound itself)");
        gui.SameLine();
        gui.Text((playing ? $"{Time:0.0} / {clip.Duration:0.0} s" : $"{clip.Duration:0.0} s") + $" · {AudioWaveform.RateText(clip.SampleRate)} · {AudioWaveform.ChannelsText(clip)}", TextTone.Muted);
        DrawReport(gui, clip, loop);
    }

    static void DrawWaveform(Gui gui, AudioClip clip, string path, float volume, float pitch, bool loop, string? bus, float? position)
    {
        var peaks = AudioWaveform.Peaks(clip);
        var stats = AudioWaveform.Measure(clip);
        var height = clip.Channels >= 2 ? 104f : 68f;
        var width = gui.AvailableWidth;
        var clicked = gui.CanvasButton("##waveform", height, false);
        const float pad = 6;
        var inner = width - pad * 2;
        var columns = Math.Max(1, Math.Min(peaks.Buckets, (int)(inner / 2)));
        var lanes = Math.Min(2, peaks.Channels);
        var laneHeight = (height - pad * 2) / lanes;
        var fraction = position is { } at && clip.Duration > 0 ? Math.Clamp(at / clip.Duration, 0, 1) : (float?)null;
        var step = inner / columns;

        // Silence at either end, shaded.
        if (clip.Duration > 0)
        {
            if (stats.LeadingSilence >= AudioStats.SilenceWarning)
                gui.OverlayRect(new Vector2(pad, pad), new Vector2(pad + inner * stats.LeadingSilence / clip.Duration, height - pad), new Vector4(1, 1, 1, 0.05f));
            if (stats.TrailingSilence >= AudioStats.SilenceWarning)
                gui.OverlayRect(new Vector2(pad + inner * (1 - stats.TrailingSilence / clip.Duration), pad), new Vector2(pad + inner, height - pad), new Vector4(1, 1, 1, 0.05f));
        }

        for (var lane = 0; lane < lanes; lane++)
        {
            var middle = pad + laneHeight * (lane + 0.5f);
            var half = laneHeight / 2 - 2;
            gui.OverlayLine(new Vector2(pad, middle), new Vector2(width - pad, middle), new Vector4(1, 1, 1, 0.1f), 1f);
            var reduced = peaks.Reduce(lane, columns);
            for (var i = 0; i < reduced.Length; i++)
            {
                var x = pad + step * (i + 0.5f);
                var (low, high) = reduced[i];
                var top = middle - high * half;
                var bottom = middle - low * half;
                if (bottom - top < 1f) (top, bottom) = (middle - 0.5f, middle + 0.5f);
                var color = MathF.Max(high, -low) >= 0.999f ? Clipped : fraction is { } f && (i + 0.5f) / columns <= f ? Played : Wave;
                gui.OverlayLine(new Vector2(x, top), new Vector2(x, bottom), color, MathF.Max(1f, step) + 0.6f);
            }
        }

        if (fraction is { } playhead)
        {
            var x = pad + inner * playhead;
            gui.OverlayLine(new Vector2(x, pad / 2), new Vector2(x, height - pad / 2), new Vector4(1, 1, 1, 0.95f), 1.5f);
        }
        var pointer = gui.CanvasPointer;
        if (pointer is { } p && p.X >= pad && p.X <= width - pad)
        {
            var seconds = AudioWaveform.TimeAt(p.X - pad, inner, clip.Duration);
            gui.OverlayLine(new Vector2(p.X, pad / 2), new Vector2(p.X, height - pad / 2), new Vector4(1, 1, 1, 0.3f), 1f);
            var label = AudioWaveform.Clock(seconds);
            gui.OverlayText(new Vector2(MathF.Min(p.X + 5, width - 44), 3), label, new Vector4(1, 1, 1, 0.8f), 11);
        }
        if (loop) gui.OverlayText(new Vector2(width - 44, height - 16), "loops", new Vector4(1, 1, 1, 0.45f), 11);

        if (clicked && pointer is { } click && AudioSystem.Preview is { } system)
        {
            var seconds = AudioWaveform.TimeAt(click.X - pad, inner, clip.Duration);
            if (!IsPlaying(path)) system.PreviewClip(path, volume, pitch, loop, bus);
            system.PreviewSeek(seconds);
        }
    }

    /// <summary>The sound's measurements and what is wrong with it, if anything.</summary>
    static void DrawReport(Gui gui, AudioClip clip, bool loop)
    {
        var stats = AudioWaveform.Measure(clip);
        var peakDb = AudioWaveform.Db(stats.Peak);
        var clipped = stats.ClippedSamples >= AudioStats.ClippedWarning;
        gui.Text($"Peak {peakDb:0.#} dB · average {AudioWaveform.Db(stats.Rms):0.#} dB", clipped ? TextTone.Warning : TextTone.Muted);
        if (clipped)
            gui.Callout($"{stats.ClippedSamples:N0} samples are at the loudest level (red in the waveform): the sound is clipped and may crackle. Export it a little quieter.", TextTone.Warning);
        if (stats.Peak > 0 && stats.Peak < 0.05f)
            gui.Callout($"This sound is very quiet (peak {peakDb:0} dB): raise Volume, or normalize it in your sound editor.", TextTone.Muted);
        if (stats.LeadingSilence >= AudioStats.SilenceWarning)
            gui.Callout($"{stats.LeadingSilence:0.##} s of silence at the start: the sound will seem to begin late.", TextTone.Warning);
        if (stats.TrailingSilence >= AudioStats.SilenceWarning)
            gui.Callout($"{stats.TrailingSilence:0.##} s of silence at the end{(loop ? ": the loop will pause before it starts again" : ", which still counts as playing")}.", TextTone.Warning);
        if (loop && stats.LoopJump >= AudioStats.LoopJumpWarning)
            gui.Callout($"The end doesn't meet the start (a jump of {stats.LoopJump * 100:0}%): looping will click. Fade the ends, or trim to a zero crossing.", TextTone.Warning);
    }
}

/// <summary>The Audio Source's Inspector: the sound, then how it plays and how it fades with distance.</summary>
public static class AudioSourceInspector
{
    [ComponentInspector(typeof(AudioSource))]
    public static void Draw(Gui gui, IEditorContext editor, AudioSource source, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(AudioSource)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, source, all[name], min: min, max: max, style: style);

        DrawClip(gui, editor, source);
        Field(nameof(AudioSource.Volume), 0, 1);
        DrawHeard(gui, source);
        Field(nameof(AudioSource.Pitch), 0.1f, 3);
        if (MathF.Abs(source.Pitch - 1) >= 0.005f) gui.Paragraph(AudioWaveform.PitchText(source.Pitch, AudioClips.Load(source.Clip)?.Duration ?? 0), TextTone.Muted);
        Field(nameof(AudioSource.Loop));
        Field(nameof(AudioSource.PlayOnAwake));
        DrawBus(gui, editor, source);
        Field(nameof(AudioSource.Caption));
        gui.Tooltip("What it says, or what sound it is, for subtitles. A line may begin with its time in the sound: 2.5 And then…");
        if (source.Caption.Trim().Length > 0)
        {
            Field(nameof(AudioSource.Speaker));
            if (source.Entity?.Scene is { } its && !its.All().Any(e => e.Get<UISubtitles>() is not null)) gui.Paragraph("Nothing shows it in this scene yet: GameObject > UI > Subtitles.", TextTone.Muted);
        }
        Field(nameof(AudioSource.Spatial));
        if (source.Spatial)
        {
            var listener = source.Entity?.Scene is { } scene ? (AudioReading?)AudioReading.Of(source, scene) : null;
            if (listener is { } reading) DrawRange(gui, reading);
            Field(nameof(AudioSource.MinDistance), 0.1f, 100);
            Field(nameof(AudioSource.MaxDistance), 1, 500);
            Field(nameof(AudioSource.Rolloff), style: FieldStyle.Segmented);
            if (source.Rolloff == AudioRolloff.Custom)
            {
                members.Draw(gui, editor, source, all[nameof(AudioSource.RolloffCurve)], whenNull: Curve.Linear(1, 0), custom: MemberEditor.Falloff(gui, "Volume by distance", 0, source.MaxDistance, "m"));
            }
            else
            {
                InspectorDiagrams.RolloffGraph(gui, source.Rolloff, source.MinDistance, source.MaxDistance, source.RolloffCurve, listener?.Distance);
                gui.Callout(source.Rolloff == AudioRolloff.Natural
                    ? "Loud within the minimum distance, then fading like real sound, and silent beyond the maximum."
                    : "Fades evenly from full volume at the minimum distance to silence at the maximum.");
            }
            gui.Paragraph("Positional sounds play as mono and are heard from the Audio Listener (or the camera).", TextTone.Muted);
        }
        else gui.Paragraph("Plays evenly in your ears wherever you are: for music and menu sounds.", TextTone.Muted);
    }

    /// <summary>How loud it is heard before distance: its volume, its bus, and the master volume multiplied.</summary>
    /// <summary>What is heard, when the bus or master volume changes it (and nothing when they leave it as set).</summary>
    static void DrawHeard(Gui gui, AudioSource source)
    {
        var (heard, bus, busVolume, master) = AudioWaveform.Effective(source, AudioSettings.Current);
        if (busVolume == 0) gui.Paragraph($"Silent: the {bus} bus is muted or at 0 in Project Settings > Audio.", TextTone.Warning);
        else if (MathF.Abs(busVolume - 1) >= 0.005f || MathF.Abs(master - 1) >= 0.005f)
            gui.Paragraph($"Heard at {heard * 100:0}% ({source.Volume * 100:0}% × {bus} bus {busVolume * 100:0}% × master {master * 100:0}%).", TextTone.Muted);
    }

    /// <summary>Where the listener stands in the source's range, in a sentence.</summary>
    static void DrawRange(Gui gui, AudioReading reading) =>
        gui.Text(reading.Distance < 0.05f
            ? $"The listener is at the source: heard at {reading.Gain * 100:0}%."
            : $"The listener is {reading.Distance:0.#} m away: heard at {reading.Gain * 100:0}% of its volume.", TextTone.Muted);

    static void DrawClip(Gui gui, IEditorContext editor, AudioSource source)
    {
        var result = gui.Slot("Clip", source.Clip is { } path ? Path.GetFileName(path) : null, AssetSlots.Clip(editor, source.Clip));
        if (result.Chosen is { } file) SetClip(editor, source, file);
        else if (result.Cleared) SetClip(editor, source, null);
        if (result.Reveal) AssetSlots.Reveal(editor, source.Clip);
        if (source.Clip is null || AudioClips.Load(source.Clip) is null) return;
        AudioPreview.Draw(gui, source.Clip, source.Volume, source.Pitch, source.Loop, source.Bus, source.IsPlaying ? source.Time : null);
    }

    static void SetClip(IEditorContext editor, AudioSource source, string? clip)
    {
        var before = source.Clip;
        editor.Undo.Execute(clip is null ? "Clear Clip" : "Set Clip",
            () => { source.Clip = clip; editor.Scenes.MarkDirty(); },
            () => { source.Clip = before; editor.Scenes.MarkDirty(); });
    }

    /// <summary>The bus, chosen from the project's mixer (and kept if it's since been renamed or removed, with a warning).</summary>
    static void DrawBus(Gui gui, IEditorContext editor, AudioSource source)
    {
        var names = AudioSettings.Current.Buses.Select(b => b.Name).ToList();
        var known = names.Contains(source.Bus, StringComparer.OrdinalIgnoreCase);
        if (!known) names.Add(source.Bus);
        var index = names.FindIndex(n => string.Equals(n, source.Bus, StringComparison.OrdinalIgnoreCase));
        if (gui.Dropdown("Bus", ref index, names))
        {
            var before = source.Bus;
            var chosen = names[index];
            editor.Undo.Execute("Set Bus", () => { source.Bus = chosen; editor.Scenes.MarkDirty(); }, () => { source.Bus = before; editor.Scenes.MarkDirty(); });
        }
        gui.Tooltip("The mixer channel it plays on: Project Settings > Audio sets each bus's volume");
        if (!known) gui.Text($"There's no bus called \"{source.Bus}\" in Project Settings > Audio: it plays at full volume.", TextTone.Warning);
    }
}
