using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The audio Inspector: the waveform and measurements, what pitch and volume do, and where the listener is.</summary>
[Collection("Audio")] // clips and mixer settings are global
public sealed class AudioInspectorTests : IDisposable
{
    readonly string _name = Guid.NewGuid().ToString("N");

    public AudioInspectorTests() => AudioSettings.Current = new AudioSettings();

    public void Dispose()
    {
        AudioSettings.Current = new AudioSettings();
        AudioSystem.Preview = null;
    }

    /// <summary>A clip made of <paramref name="seconds"/> of a function of time (-1..1), mono or stereo.</summary>
    string Clip(string tag, Func<float, float> wave, float seconds = 1, int channels = 1, int rate = 8000)
    {
        var path = $"test/{_name}-{tag}.wav";
        var length = (int)(rate * seconds);
        var samples = new short[length * channels];
        for (var i = 0; i < length; i++)
            for (var c = 0; c < channels; c++) samples[i * channels + c] = (short)Math.Clamp(wave(i / (float)rate) * 32767f, -32768, 32767);
        AudioClips.Add(path, new AudioClip(tag, rate, channels, samples));
        return path;
    }

    static float Sine(float t) => MathF.Sin(t * MathF.Tau * 100);

    // ---------------------------------------------------------------- the waveform

    [Fact]
    public void Peaks_KeepTheExtremesOfEachSlice()
    {
        var clip = AudioClips.Load(Clip("ramp", t => t * 2 - 1, 1)); // -1 to 1 over the sound
        var peaks = AudioWaveform.Peaks(clip!);
        Assert.Equal(1, peaks.Channels);
        Assert.Equal(1024, peaks.Buckets);
        Assert.True(peaks.Low[0][0] < -0.99f && peaks.High[0][0] == 0);                  // starts low (a slice's extremes always include zero)
        Assert.True(peaks.High[0][1023] > 0.99f);                                         // ends high
        Assert.True(peaks.High[0][900] > peaks.High[0][700]);                             // rising
        Assert.Same(peaks, AudioWaveform.Peaks(clip!));                                    // worked out once

        var reduced = peaks.Reduce(0, 8);
        Assert.Equal(8, reduced.Length);
        Assert.True(reduced[0].High < reduced[7].High);
        Assert.All(reduced, r => Assert.True(r.Low <= 0 && r.High >= 0 && r.High >= r.Low));
        Assert.Equal(1024, peaks.Reduce(0, 5000).Length);                                  // never more columns than slices
    }

    [Fact]
    public void ShortClips_GetFewerSlices_AndStereoKeepsBothChannels()
    {
        var tiny = new AudioClip("tiny", 8000, 2, [1000, -1000, 2000, -2000, 3000, -3000]);
        var peaks = AudioWaveform.Peaks(tiny);
        Assert.Equal((2, 3), (peaks.Channels, peaks.Buckets));
        Assert.True(peaks.High[0][2] > 0.09f && peaks.Low[1][2] < -0.09f);              // left up, right down
        Assert.Equal(0, peaks.Low[0][0]);                                                 // the extremes include zero
    }

    [Fact]
    public void Measure_FindsPeakLoudnessClippingAndSilence()
    {
        // 0.5 s of quiet, 1 s of a half-scale tone, 0.5 s of quiet.
        var clip = AudioClips.Load(Clip("tone", t => t is >= 0.5f and < 1.5f ? Sine(t) * 0.5f : 0, 2))!;
        var stats = AudioWaveform.Measure(clip);
        Assert.Equal(0.5f, stats.Peak, 2);
        Assert.InRange(AudioWaveform.Db(stats.Peak), -6.1f, -5.9f);
        Assert.Equal(0.25f, stats.Rms, 2);                                               // a sine's RMS is 0.5 / √2, over half the sound: / √2 again
        Assert.Equal(0, stats.ClippedSamples);
        Assert.Equal(0.5f, stats.LeadingSilence, 1);
        Assert.Equal(0.5f, stats.TrailingSilence, 1);
        Assert.Same(stats, AudioWaveform.Measure(clip));

        var loud = AudioClips.Load(Clip("loud", t => Sine(t) * 3, 1))!;                  // too hot: flat tops
        Assert.True(AudioWaveform.Measure(loud).ClippedSamples > 100);
        Assert.Equal(1f, AudioWaveform.Measure(loud).Peak, 2);

        var silent = AudioClips.Load(Clip("silent", _ => 0, 1))!;
        var none = AudioWaveform.Measure(silent);
        Assert.Equal((0f, 0f), (none.Peak, none.Rms));
        Assert.Equal(1f, none.LeadingSilence, 2);
        Assert.Equal(0f, none.TrailingSilence);
        Assert.Equal(-90, AudioWaveform.Db(0));
    }

    [Fact]
    public void LoopJump_IsHowFarTheEndIsFromTheStart()
    {
        var smooth = AudioClips.Load(Clip("smooth", t => MathF.Sin(t * MathF.Tau * 5), 1))!;     // whole cycles: ends where it began
        Assert.True(AudioWaveform.LoopJump(smooth) < 0.05f);
        var ramp = AudioClips.Load(Clip("sawtooth", t => t * 2 - 1, 1))!;                       // jumps from +1 back to -1
        Assert.True(AudioWaveform.LoopJump(ramp) > 1.8f);
        Assert.Equal(0, AudioWaveform.LoopJump(new AudioClip("x", 8000, 1, new short[10])));
    }

    [Fact]
    public void TimeAndClock_ReadTheClickedPlace()
    {
        Assert.Equal(2.5f, AudioWaveform.TimeAt(100, 200, 5), 4);
        Assert.Equal(0, AudioWaveform.TimeAt(-30, 200, 5));
        Assert.Equal(5, AudioWaveform.TimeAt(900, 200, 5));
        Assert.Equal("0:07.3", AudioWaveform.Clock(7.3f));
        Assert.Equal("2:05.0", AudioWaveform.Clock(125));
        Assert.Equal("44.1 kHz", AudioWaveform.RateText(44100));
        Assert.Equal("48 kHz", AudioWaveform.RateText(48000));
        Assert.Equal("Stereo", AudioWaveform.ChannelsText(new AudioClip("s", 1, 2, [])));
    }

    // ---------------------------------------------------------------- pitch and volume

    [Fact]
    public void Pitch_IsDescribedInSemitonesAndTime()
    {
        Assert.Equal(12f, AudioWaveform.Semitones(2), 4);
        Assert.Equal(-12f, AudioWaveform.Semitones(0.5f), 4);
        Assert.Equal("Played as recorded.", AudioWaveform.PitchText(1, 3));
        Assert.Equal("2× faster and 12 semitones higher: 3 s becomes 1.5 s.", AudioWaveform.PitchText(2, 3));
        Assert.Equal("2× slower and 12 semitones lower: 3 s becomes 6 s.", AudioWaveform.PitchText(0.5f, 3));
        Assert.Equal("2× faster and 12 semitones higher.", AudioWaveform.PitchText(2, 0));
    }

    [Fact]
    public void EffectiveVolume_MultipliesSourceBusAndMaster_AndAMutedBusIsSilent()
    {
        var settings = new AudioSettings { MasterVolume = 0.5f };
        settings.Bus("Music")!.Volume = 0.8f;
        var source = new AudioSource { Volume = 0.5f, Bus = "music" };
        var (heard, bus, busVolume, master) = AudioWaveform.Effective(source, settings);
        Assert.Equal(0.2f, heard, 4);
        Assert.Equal(("Music", 0.8f, 0.5f), (bus, busVolume, master));

        settings.Bus("Music")!.Mute = true;
        Assert.Equal(0, AudioWaveform.Effective(source, settings).Heard);
        Assert.Equal(0.25f, AudioWaveform.Effective(new AudioSource { Volume = 0.5f, Bus = "Nowhere" }, settings).Heard, 4); // an unknown bus plays at full volume
    }

    // ---------------------------------------------------------------- the listener

    static (Scene Scene, AudioSource Source) Scene(Vector3 source, Vector3? listener)
    {
        var scene = new Scene();
        var emitter = new Entity { Name = "Emitter" };
        emitter.Transform.Position = source;
        var audio = new AudioSource { MinDistance = 2, MaxDistance = 10, Rolloff = AudioRolloff.Linear };
        emitter.Add(audio);
        scene.Attach(emitter, null);
        if (listener is { } at)
        {
            var ears = new Entity { Name = "Ears" };
            ears.Transform.Position = at;
            ears.Add(new AudioListener());
            scene.Attach(ears, null);
        }
        return (scene, audio);
    }

    [Fact]
    public void Reading_SaysWhereTheListenerIsAndHowLoudItHearsTheSource()
    {
        var (scene, source) = Scene(new Vector3(1, 0, 1), new Vector3(7, 0, 1));
        var reading = AudioReading.Of(source, scene);
        Assert.Equal(new Vector3(6, 0, 0), reading.Offset);
        Assert.Equal(6, reading.Distance, 3);
        Assert.Equal(AudioSystem.Attenuation(AudioRolloff.Linear, 6, 2, 10), reading.Gain, 4);
        Assert.Equal(0.5f, reading.Gain, 3);                                              // half way from 2 to 10 m

        var (_, close) = Scene(Vector3.Zero, Vector3.One);
        Assert.Equal(1f, AudioReading.Of(close, close.Entity!.Scene!).Gain);              // inside the minimum distance
        var (alone, noEars) = Scene(new Vector3(0, 0, 3), null);
        Assert.Equal(3, AudioReading.Of(noEars, alone).Distance, 3);                      // no listener or camera: the origin
    }

    // ---------------------------------------------------------------- the Inspector

    static (EditorContext Editor, AudioSource Source) InEditor(string? clip, Action<AudioSource>? setup = null, Vector3? listener = null)
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Sound", setup: e => { var s = new AudioSource { Clip = clip }; setup?.Invoke(s); e.Add(s); });
        if (listener is { } at) editor.Scenes.CreateEntity("Ears", setup: e => { e.Transform.Position = at; e.Add(new AudioListener()); });
        editor.Selection.Select(entity);
        return (editor, entity.Get<AudioSource>()!);
    }

    static FakeGui Draw(EditorContext editor)
    {
        var gui = new FakeGui();
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void ASourceWithAClip_ShowsItsWaveform_AndItsMeasurements()
    {
        var (editor, _) = InEditor(Clip("clip", Sine, 1, channels: 2));
        var gui = Draw(editor);
        Assert.Contains(gui.CanvasButtons, b => b.Id == "##waveform");
        Assert.True(gui.OverlayShapes > 100);                                              // the columns of the picture
        Assert.Contains(gui.Drawn, d => d.StartsWith("Peak ") && d.Contains("average"));          // one line, not two meters
        Assert.Contains(gui.Drawn, d => d.Contains("8 kHz · Stereo"));
        Assert.DoesNotContain(gui.Drawn, d => d.StartsWith("Heard at"));                          // nothing changes the volume: nothing to say
        Assert.DoesNotContain(gui.Drawn, d => d == "Played as recorded.");                        // and the pitch is 1
    }

    [Fact]
    public void ASourceWithoutAClip_ShowsNoWaveform()
    {
        var (editor, _) = InEditor(null);
        var gui = Draw(editor);
        Assert.DoesNotContain(gui.CanvasButtons, b => b.Id == "##waveform");
    }

    [Fact]
    public void BadSounds_AreCalledOut()
    {
        var (clipped, loud) = (Clip("hot", t => Sine(t) * 3, 1), 0);
        var warnings = Draw(InEditor(clipped).Editor).Callouts.Where(c => c.Tone == TextTone.Warning).Select(c => c.Text).ToList();
        Assert.Contains(warnings, w => w.Contains("clipped"));
        Assert.Equal(0, loud);

        var quiet = Clip("late", t => t > 0.6f ? Sine(t) * 0.5f : 0, 1);
        warnings = Draw(InEditor(quiet).Editor).Callouts.Where(c => c.Tone == TextTone.Warning).Select(c => c.Text).ToList();
        Assert.Contains(warnings, w => w.Contains("silence at the start"));

        var jump = Clip("saw", t => t * 2 - 1, 1);
        Assert.DoesNotContain(Draw(InEditor(jump).Editor).Callouts, c => c.Text.Contains("looping will click"));   // only matters when looping
        Assert.Contains(Draw(InEditor(jump, s => s.Loop = true).Editor).Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("looping will click"));
    }

    [Fact]
    public void ALoopsEndSilence_IsExplainedForLoopsOnly()
    {
        var clip = Clip("tail", t => t < 0.5f ? Sine(t) * 0.5f : 0, 1);
        Assert.Contains(Draw(InEditor(clip).Editor).Callouts, c => c.Text.Contains("silence at the end") && c.Text.Contains("still counts as playing"));
        Assert.Contains(Draw(InEditor(clip, s => s.Loop = true).Editor).Callouts, c => c.Text.Contains("pause before it starts again"));
    }

    [Fact]
    public void Pitch_AndVolume_AreExplainedUnderTheirFields()
    {
        var (editor, source) = InEditor(Clip("p", Sine, 2), s => { s.Pitch = 2; s.Volume = 0.5f; s.Bus = "Music"; });
        var gui = Draw(editor);
        Assert.Contains(gui.Drawn, d => d == "2× faster and 12 semitones higher: 2 s becomes 1 s.");
        Assert.Contains(gui.Drawn, d => d == "Heard at 35% (50% × Music bus 70% × master 100%).");

        AudioSettings.Current.Bus("Music")!.Mute = true;
        var muted = Draw(editor);
        Assert.Contains(muted.Drawn, d => d.StartsWith("Silent:"));
        Assert.NotNull(source);
    }

    [Fact]
    public void ASpatialSource_ShowsTheRolloffGraph_AndASentenceAboutTheListener()
    {
        var (editor, _) = InEditor(Clip("s", Sine), s => { s.MinDistance = 2; s.MaxDistance = 10; s.Rolloff = AudioRolloff.Linear; }, listener: new Vector3(6, 0, 0));
        var gui = Draw(editor);
        Assert.DoesNotContain("##audioRange", gui.Canvases);                                       // the Scene view draws the rings
        Assert.Contains("##rolloff", gui.Canvases);
        Assert.Contains(gui.Drawn, d => d == "The listener is 6 m away: heard at 50% of its volume.");
    }

    [Fact]
    public void ANonSpatialSource_HasNoRangeDrawing()
    {
        var (editor, _) = InEditor(Clip("m", Sine), s => s.Spatial = false);
        var gui = Draw(editor);
        Assert.DoesNotContain("##audioRange", gui.Canvases);
    }

    [Fact]
    public void ClickingTheWaveform_StartsThePreview_AtThatPlace()
    {
        var backend = new FakeAudioBackend();
        var system = new AudioSystem(backend);
        AudioSystem.Preview = system;
        var path = Clip("click", Sine, 2);
        var (editor, source) = InEditor(path);

        var gui = new FakeGui();
        gui.CanvasClicks.Add("##waveform");
        gui.Pointer = new Vector2(6 + (400 - 12) * 0.75f, 20); // three quarters along (the fake is 400 wide)
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);

        Assert.True(system.IsPreviewing);
        Assert.Equal(path, system.PreviewPath);
        Assert.Equal(1.5f, system.PreviewTime, 1);
        Assert.Equal(2f, source.Entity is null ? 0 : AudioClips.Load(path)!.Duration, 2);
        system.Dispose();
    }
}
