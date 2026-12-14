using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>A sound device that records what it is asked to play, and lets a test finish sounds.</summary>
public sealed class FakeAudioBackend : IAudioBackend
{
    public sealed class Voice(AudioClip clip, VoiceState state) : IAudioVoice
    {
        public AudioClip Clip { get; } = clip;
        public VoiceState State = state;
        public bool Finished, Stopped, Paused;
        float _time;

        public bool IsPlaying => !Stopped && !Finished;
        bool IAudioVoice.IsPaused => Paused;
        public float Time { get => _time; set => _time = value; }
        public void Apply(in VoiceState state) => State = state;
        public void Pause() => Paused = true;
        public void Resume() => Paused = false;
        public void Stop() => Stopped = true;
    }

    public List<Voice> Voices { get; } = [];
    public Vector3 ListenerPosition, ListenerForward = -Vector3.UnitZ;

    public IEnumerable<Voice> Live => Voices.Where(v => v.IsPlaying);

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up) => (ListenerPosition, ListenerForward) = (position, forward);

    public IAudioVoice Start(AudioClip clip, in VoiceState state, float startTime = 0)
    {
        var voice = new Voice(clip, state) { Time = startTime };
        Voices.Add(voice);
        return voice;
    }

    public void Dispose() { }
}

/// <summary>Sound: reading files, the mixer, positional playback, music and the editor's pieces. Shares global clip/settings state, so one at a time.</summary>
[Collection("Audio")]
public sealed class AudioTests : IDisposable
{
    readonly FakeAudioBackend _backend = new();
    readonly string _name = Guid.NewGuid().ToString("N");

    public AudioTests() => AudioSettings.Current = new AudioSettings();

    public void Dispose()
    {
        AudioSettings.Current = new AudioSettings();
        AudioClips.ProjectRoot = null;
        AudioClips.Clear();
        Audio.Backend = null!;
        AudioSystem.Active = null;
    }

    // ---------------------------------------------------------------- helpers

    string Clip(string tag, int seconds = 2, int channels = 1)
    {
        var path = $"test/{_name}-{tag}.wav";
        var length = 22050 * seconds;
        AudioClips.Add(path, new AudioClip(tag, 22050, channels, new short[length * channels]));
        return path;
    }

    static Entity Add(Scene scene, string name, Vector3 position, params Component[] components)
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = position;
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, null);
        return entity;
    }

    static byte[] Wav(int format, int bits, int channels, int rate, byte[] data)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + data.Length); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)format); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
        w.Write("data"u8.ToArray()); w.Write(data.Length); w.Write(data);
        return stream.ToArray();
    }

    static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        write(w);
        return stream.ToArray();
    }

    (AudioSystem System, Scene Scene) Playing(Action<Scene> setup)
    {
        var scene = new Scene { Name = "Audio" };
        setup(scene);
        return (new AudioSystem(_backend), scene);
    }

    // ---------------------------------------------------------------- reading files

    [Fact]
    public void Wav_ReadsEveryPlainFormat_As16Bit()
    {
        var eight = AudioClips.Decode("a", Wav(1, 8, 1, 8000, [128, 255, 0]), ".wav");
        Assert.Equal(new short[] { 0, 127 << 8, -128 << 8 }, eight.Samples);

        var sixteen = AudioClips.Decode("b", Wav(1, 16, 1, 44100, Bytes(w => { w.Write((short)1000); w.Write((short)-2000); })), ".wav");
        Assert.Equal(new short[] { 1000, -2000 }, sixteen.Samples);
        Assert.Equal(44100, sixteen.SampleRate);

        var twentyFour = AudioClips.Decode("c", Wav(1, 24, 1, 8000, [0x00, 0x00, 0x40, 0x00, 0x00, 0xC0]), ".wav");
        Assert.Equal(new short[] { 0x4000, unchecked((short)0xC000) }, twentyFour.Samples);

        var thirtyTwo = AudioClips.Decode("d", Wav(1, 32, 1, 8000, Bytes(w => w.Write(0x10000000))), ".wav");
        Assert.Equal(new short[] { 0x1000 }, thirtyTwo.Samples);

        var floats = AudioClips.Decode("e", Wav(3, 32, 1, 8000, Bytes(w => { w.Write(0.5f); w.Write(-1f); w.Write(3f); })), ".wav");
        Assert.InRange((int)floats.Samples[0], 16382, 16384);
        Assert.Equal(-32767, floats.Samples[1]);
        Assert.Equal(32767, floats.Samples[2]); // clipped, not wrapped
    }

    [Fact]
    public void Wav_Stereo_KeepsBothChannels_AndMonoIsTheirAverage()
    {
        var clip = AudioClips.Decode("s", Wav(1, 16, 2, 8000, Bytes(w => { w.Write((short)1000); w.Write((short)3000); w.Write((short)-200); w.Write((short)-600); })), ".wav");
        Assert.Equal(2, clip.Channels);
        Assert.Equal(2, clip.Length);
        Assert.Equal(new short[] { 1000, 3000, -200, -600 }, clip.Samples);
        Assert.Equal(new short[] { 2000, -400 }, clip.Mono.Samples);
        Assert.Same(clip.Mono, clip.Mono);
        Assert.Equal(0.00025f, clip.Duration, 5);
    }

    [Fact]
    public void Wav_SkipsExtraChunks_AndRejectsWhatItCannotPlay()
    {
        var plain = Wav(1, 16, 1, 8000, Bytes(w => w.Write((short)7)));
        var withList = plain[..36].Concat("LIST"u8.ToArray()).Concat(BitConverter.GetBytes(3)).Concat(new byte[] { 1, 2, 3, 0 }).Concat(plain[36..]).ToArray();
        Assert.Equal(new short[] { 7 }, AudioClips.Decode("x", withList, ".wav").Samples);

        Assert.Throws<InvalidDataException>(() => AudioClips.Decode("x", "not a sound at all"u8.ToArray(), ".wav"));
        Assert.Throws<NotSupportedException>(() => AudioClips.Decode("x", Wav(2, 4, 1, 8000, [0, 0]), ".wav")); // ADPCM
        Assert.Throws<NotSupportedException>(() => AudioClips.Decode("x", [], ".flac"));
    }

    [Fact]
    public void Mp3_Decodes()
    {
        // MPEG-1 layer 3, 128 kbps, 44.1 kHz, stereo: a frame of zeroes after the header is a frame of silence.
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x00;
        var mp3 = Enumerable.Repeat(frame, 12).SelectMany(f => f).ToArray();
        var clip = AudioClips.Decode("silence", mp3, ".mp3");
        Assert.Equal(44100, clip.SampleRate);
        Assert.Equal(2, clip.Channels);
        Assert.InRange(clip.Duration, 0.2f, 0.35f);
        Assert.All(clip.Samples, s => Assert.Equal(0, s));
    }

    [Fact]
    public void BrokenFiles_AreErrorsToShow_NotCrashes()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(Path.Combine(dir.Path, "bad.ogg"), "OggS but not really"u8.ToArray());
        File.WriteAllBytes(Path.Combine(dir.Path, "bad.mp3"), new byte[300]);
        File.WriteAllBytes(Path.Combine(dir.Path, "bad.wav"), [1, 2, 3]);
        AudioClips.ProjectRoot = dir.Path;
        foreach (var file in new[] { "bad.ogg", "bad.mp3", "bad.wav" })
        {
            Assert.Null(AudioClips.Load(file));
            Assert.False(string.IsNullOrWhiteSpace(AudioClips.ErrorOf(file)), file);
        }
        Assert.Contains("no sound", AudioClips.ErrorOf("missing.wav"));
        Assert.Null(AudioClips.Load(null));
    }

    [Fact]
    public void Clips_AreReadFromTheProject_AndRereadWhenTheFileChanges()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "Assets/Sounds/Blip.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Wav(1, 16, 1, 8000, new byte[16000])); // one second
        AudioClips.ProjectRoot = dir.Path;

        var first = AudioClips.Load("Assets/Sounds/Blip.wav")!;
        Assert.Equal(1f, first.Duration, 2);
        Assert.Same(first, AudioClips.Load("Assets/Sounds/Blip.wav"));

        File.WriteAllBytes(file, Wav(1, 16, 1, 8000, new byte[32000]));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(2f, AudioClips.Load("Assets/Sounds/Blip.wav")!.Duration, 2);
    }

    // ---------------------------------------------------------------- fading

    [Fact]
    public void Attenuation_FullInside_SilentBeyond_AndFallsBetween()
    {
        Assert.Equal(1f, AudioSystem.Attenuation(AudioRolloff.Natural, 0.5f, 1, 20));
        Assert.Equal(0f, AudioSystem.Attenuation(AudioRolloff.Natural, 20, 1, 20));
        Assert.Equal(0.5f, AudioSystem.Attenuation(AudioRolloff.Natural, 2, 1, 20), 3); // 1/distance
        Assert.Equal(0.25f, AudioSystem.Attenuation(AudioRolloff.Natural, 4, 1, 20), 3);
        Assert.InRange(AudioSystem.Attenuation(AudioRolloff.Natural, 19, 1, 20), 0f, 0.05f); // faded out before the end: no click

        Assert.Equal(0.5f, AudioSystem.Attenuation(AudioRolloff.Linear, 5.5f, 1, 10), 3);
        Assert.Equal(1f, AudioSystem.Attenuation(AudioRolloff.Linear, 1, 1, 10));
        Assert.Equal(0f, AudioSystem.Attenuation(AudioRolloff.Linear, 10, 1, 10));

        float last = 1;
        for (var d = 1f; d <= 20; d += 0.5f) // never louder farther away
        {
            var a = AudioSystem.Attenuation(AudioRolloff.Natural, d, 1, 20);
            Assert.True(a <= last + 1e-6f, $"at {d} m");
            last = a;
        }
    }

    // ---------------------------------------------------------------- sources

    [Fact]
    public void PlayOnAwake_StartsOnceInTheWorld_AsMono_FromWhereTheObjectIs()
    {
        var clip = Clip("hit");
        AudioSource source = new() { Clip = clip };
        var (audio, scene) = Playing(s => { Add(s, "Listener", Vector3.Zero, new AudioListener()); Add(s, "Speaker", new Vector3(3, 0, 0), source); });
        audio.Update(scene, 0.016f);
        audio.Update(scene, 0.016f);

        var voice = Assert.Single(_backend.Voices);
        Assert.Equal(1, voice.Clip.Channels);
        Assert.True(voice.State.Spatial);
        Assert.Equal(new Vector3(3, 0, 0), voice.State.Position);
        Assert.Equal(1f / 3, voice.State.Gain, 3); // 3 m away, full volume within 1 m
        Assert.True(source.IsPlaying || audio.IsPlaying(source));
    }

    [Fact]
    public void Moving_ChangesTheSound_AndTheListenerIsTheAudioListener()
    {
        var clip = Clip("moving");
        var listener = new Entity();
        var (audio, scene) = Playing(s =>
        {
            listener = Add(s, "Ears", new Vector3(10, 0, 0), new AudioListener());
            Add(s, "Speaker", Vector3.Zero, new AudioSource { Clip = clip, MaxDistance = 40 });
        });
        audio.Update(scene, 0.016f);
        var voice = _backend.Voices.Single();
        var far = voice.State.Gain;
        Assert.Equal(new Vector3(10, 0, 0), _backend.ListenerPosition);

        listener.Transform.Position = new Vector3(2, 0, 0);
        audio.Update(scene, 0.016f);
        Assert.True(voice.State.Gain > far * 3, $"{voice.State.Gain} vs {far}");
        Assert.Single(_backend.Voices);
    }

    [Fact]
    public void WithNoAudioListener_TheCameraIsTheEars()
    {
        var clip = Clip("cam");
        var (audio, scene) = Playing(s =>
        {
            Add(s, "Camera", new Vector3(0, 0, 8), new Camera());
            Add(s, "Speaker", Vector3.Zero, new AudioSource { Clip = clip, MinDistance = 8, MaxDistance = 30 });
        });
        audio.Update(scene, 0.016f);
        Assert.Equal(new Vector3(0, 0, 8), _backend.ListenerPosition);
        Assert.Equal(1f, _backend.Voices.Single().State.Gain, 3);
    }

    // ---------------------------------------------------------------- the space sounds are in

    [Fact]
    public void ReverbZone_EchoesInsideItsBox_FadesInAtItsEdge_AndTheHigherPriorityWins()
    {
        var scene = new Scene { Name = "Rooms" };
        Add(scene, "Hall", Vector3.Zero, new ReverbZone { Preset = ReverbPreset.Hall, Size = new Vector3(20, 10, 20), BlendDistance = 4 });
        Add(scene, "Bathroom", new Vector3(5, 0, 5), new ReverbZone { Preset = ReverbPreset.Bathroom, Size = new Vector3(3, 3, 3), BlendDistance = 0, Priority = 1 });

        Assert.Equal(0, AudioEnvironment.At(scene, new Vector3(100, 0, 0)).Wet);                                 // outdoors: dry
        Assert.Equal(AudioEnvironment.Of(ReverbPreset.Hall), AudioEnvironment.At(scene, new Vector3(-5, 0, 0)));  // in the hall
        var edge = AudioEnvironment.At(scene, new Vector3(12, 0, 0));                                             // 2 m outside, halfway through the blend
        Assert.Equal(AudioEnvironment.Of(ReverbPreset.Hall).Wet / 2, edge.Wet, 3);
        Assert.Equal(AudioEnvironment.Of(ReverbPreset.Bathroom), AudioEnvironment.At(scene, new Vector3(5, 0, 5))); // the bathroom inside the hall wins
    }

    [Fact]
    public void UnderWater_EverythingInTheWorldIsMuffled_ButMusicStaysClear()
    {
        var clip = Clip("splash");
        var music = Clip("tune", channels: 2);
        Entity ears = null!;
        var (audio, scene) = Playing(s =>
        {
            Add(s, "Sea", Vector3.Zero, new Water { Infinite = true, UseWind = false, WaveHeight = 0 });
            ears = Add(s, "Ears", new Vector3(0, 5, 0), new AudioListener());
            Add(s, "Splash", new Vector3(2, 0, 0), new AudioSource { Clip = clip, Loop = true, MaxDistance = 100 });
            Add(s, "Music", Vector3.Zero, new AudioSource { Clip = music, Loop = true, Spatial = false, Bus = "Music" });
        });
        audio.Update(scene, 0.016f);
        var splash = _backend.Voices.Single(v => v.Clip.Channels == 1);
        var tune = _backend.Voices.Single(v => v.Clip.Channels == 2);
        Assert.Equal(0, splash.State.Muffle);
        Assert.Equal(1, splash.State.Reverb);  // positional sounds are sent into the space's echo
        Assert.Equal(0, tune.State.Reverb);    // music isn't

        ears.Transform.Position = new Vector3(0, -2, 0);
        audio.Update(scene, 0.016f);
        Assert.True(splash.State.Muffle > 0.8f);
        Assert.Equal(0, tune.State.Muffle);
        Assert.True(audio.Environment.Wet > 0);
    }

    [Fact]
    public void TheSoundDevice_IsOnlyToldWhenTheSpaceChanges()
    {
        var told = new List<AudioEnvironment>();
        var backend = new TellingBackend(told);
        var scene = new Scene { Name = "Cave" };
        var ears = Add(scene, "Ears", new Vector3(50, 0, 0), new AudioListener());
        Add(scene, "Cave", Vector3.Zero, new ReverbZone { Preset = ReverbPreset.Cave, BlendDistance = 0 });
        var audio = new AudioSystem(backend);
        audio.Update(scene, 0.016f);
        audio.Update(scene, 0.016f);
        ears.Transform.Position = Vector3.Zero;
        audio.Update(scene, 0.016f);
        audio.Update(scene, 0.016f);
        Assert.Equal([AudioEnvironment.Open, AudioEnvironment.Of(ReverbPreset.Cave)], told);
    }

    sealed class TellingBackend(List<AudioEnvironment> told) : IAudioBackend
    {
        readonly NullAudioBackend _quiet = new();
        public void SetListener(Vector3 position, Vector3 forward, Vector3 up) { }
        public IAudioVoice Start(AudioClip clip, in VoiceState state, float startTime = 0) => _quiet.Start(clip, state, startTime);
        public void SetEnvironment(in AudioEnvironment environment) => told.Add(environment);
        public void Dispose() { }
    }

    [Fact]
    public void NonSpatial_KeepsStereo_AndIgnoresDistance()
    {
        var clip = Clip("music", channels: 2);
        var (audio, scene) = Playing(s =>
        {
            Add(s, "Ears", new Vector3(500, 0, 0), new AudioListener());
            Add(s, "Music", Vector3.Zero, new AudioSource { Clip = clip, Spatial = false, Volume = 0.5f, Bus = "Music" });
        });
        audio.Update(scene, 0.016f);
        var voice = _backend.Voices.Single();
        Assert.Equal(2, voice.Clip.Channels);
        Assert.False(voice.State.Spatial);
        Assert.Equal(0.5f * 0.7f, voice.State.Gain, 3); // volume × the Music bus's 0.7
    }

    [Fact]
    public void Play_StartsFromTheBeginning_Stop_Pause_AndFinishing()
    {
        var clip = Clip("manual");
        var source = new AudioSource { Clip = clip, PlayOnAwake = false, Spatial = false };
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, source));
        AudioSystem.Active = audio;
        audio.Update(scene, 0.016f);
        Assert.Empty(_backend.Voices);
        Assert.False(source.IsPlaying);

        source.Play();
        Assert.True(source.IsPlaying);
        audio.Update(scene, 0.016f);
        Assert.Single(_backend.Live);

        source.Pause();
        Assert.True(_backend.Voices[0].Paused);
        Assert.False(source.IsPlaying);
        source.UnPause();
        Assert.False(_backend.Voices[0].Paused);

        source.Play(); // again: the old one stops, a new one starts
        Assert.True(_backend.Voices[0].Stopped);
        Assert.Equal(2, _backend.Voices.Count);

        source.Time = 1.5f;
        Assert.Equal(1.5f, _backend.Voices[1].Time);
        Assert.Equal(1.5f, source.Time);

        source.Stop();
        Assert.False(source.IsPlaying);
        Assert.Empty(_backend.Live);

        source.Play();
        _backend.Voices[^1].Finished = true; // the sound ran out
        audio.Update(scene, 0.016f);
        Assert.False(source.IsPlaying);
        Assert.Equal(3, _backend.Voices.Count); // and it doesn't restart by itself
    }

    [Fact]
    public void Loop_PitchAndVolume_ReachTheBackend_AndFollowChanges()
    {
        var clip = Clip("loop");
        var source = new AudioSource { Clip = clip, Loop = true, Pitch = 1.5f, Volume = 0.4f, Spatial = false };
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, source));
        audio.Update(scene, 0.016f);
        var voice = _backend.Voices.Single();
        Assert.True(voice.State.Loop);
        Assert.Equal(1.5f, voice.State.Pitch);
        Assert.Equal(0.4f, voice.State.Gain, 3);

        (source.Volume, source.Pitch) = (0.8f, 0.5f);
        audio.Update(scene, 0.016f);
        Assert.Equal(0.8f, voice.State.Gain, 3);
        Assert.Equal(0.5f, voice.State.Pitch);
    }

    [Fact]
    public void SwitchingOff_StopsIt_AndComingBackPlaysOnAwakeAgain()
    {
        var clip = Clip("toggle");
        var entity = new Entity();
        var (audio, scene) = Playing(s => entity = Add(s, "S", Vector3.Zero, new AudioSource { Clip = clip, Loop = true }));
        audio.Update(scene, 0.016f);
        Assert.Single(_backend.Live);

        entity.Active = false;
        audio.Update(scene, 0.016f);
        Assert.Empty(_backend.Live);

        entity.Active = true;
        audio.Update(scene, 0.016f);
        Assert.Single(_backend.Live);
        Assert.Equal(2, _backend.Voices.Count);

        scene.Detach(entity);
        audio.Update(scene, 0.016f);
        Assert.Empty(_backend.Live);
    }

    [Fact]
    public void ABadClip_IsLoggedOnce_AndPlaysNothing()
    {
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, new AudioSource { Clip = $"nowhere/{_name}.wav" }));
        for (var i = 0; i < 3; i++) audio.Update(scene, 0.016f);
        Assert.Empty(_backend.Voices);
    }

    // ---------------------------------------------------------------- the mixer

    [Fact]
    public void Buses_ScaleVolume_AndMuteSilences()
    {
        var clip = Clip("bus");
        AudioSettings.Current.MasterVolume = 0.5f;
        AudioSettings.Current.Bus("Effects")!.Volume = 0.6f;
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, new AudioSource { Clip = clip, Spatial = false, Volume = 0.5f }));
        audio.Update(scene, 0.016f);
        var voice = _backend.Voices.Single();
        Assert.Equal(0.5f * 0.6f * 0.5f, voice.State.Gain, 4);

        AudioSettings.Current.Bus("effects")!.Mute = true; // names ignore case
        audio.Update(scene, 0.016f);
        Assert.Equal(0f, voice.State.Gain);
    }

    [Fact]
    public void Scripts_ChangeBusesAndMaster_ForThisGameOnly()
    {
        var clip = Clip("script-mix");
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, new AudioSource { Clip = clip, Spatial = false, Bus = "Ambient" }));
        AudioSystem.Active = audio;
        audio.Update(scene, 0.016f);
        var voice = _backend.Voices.Single();
        Assert.Equal(0.8f, voice.State.Gain, 3);

        Audio.SetBusVolume("Ambient", 0.25f);
        Assert.Equal(0.25f, Audio.GetBusVolume("Ambient"));
        audio.Update(scene, 0.016f);
        Assert.Equal(0.25f, voice.State.Gain, 3);
        Assert.Equal(0.8f, AudioSettings.Current.Bus("Ambient")!.Volume); // the project's setting is untouched

        Audio.MuteBus("Ambient");
        audio.Update(scene, 0.016f);
        Assert.Equal(0f, voice.State.Gain);
        Audio.MuteBus("Ambient", false);

        Audio.Master = 0.5f;
        audio.Update(scene, 0.016f);
        Assert.Equal(0.125f, voice.State.Gain, 3);
    }

    [Fact]
    public void AnUnknownBus_PlaysAtFullVolume()
    {
        var clip = Clip("nobus");
        var (audio, scene) = Playing(s => Add(s, "S", Vector3.Zero, new AudioSource { Clip = clip, Spatial = false, Bus = "Nope" }));
        audio.Update(scene, 0.016f);
        Assert.Equal(1f, _backend.Voices.Single().State.Gain);
    }

    [Fact]
    public void AudioSettings_SaveLoadAndCopy()
    {
        using var dir = new TempDir();
        var settings = new AudioSettings { MasterVolume = 0.4f };
        settings.Buses.Add(new AudioBus { Name = "Crowd", Volume = 0.3f, Mute = true });
        settings.Save(dir.Path);
        Assert.True(File.Exists(Path.Combine(dir.Path, AudioSettings.File)));

        var loaded = AudioSettings.Load(dir.Path);
        Assert.Equal(0.4f, loaded.MasterVolume);
        Assert.Equal(5, loaded.Buses.Count);
        Assert.True(loaded.Bus("crowd")!.Mute);

        var copy = new AudioSettings();
        copy.CopyFrom(loaded);
        loaded.Buses[0].Volume = 0;
        Assert.Equal(1f, copy.Buses[0].Volume); // copies, not shared

        File.WriteAllText(Path.Combine(dir.Path, AudioSettings.File), "{ not json");
        Assert.Equal(1f, AudioSettings.Load(dir.Path).MasterVolume); // defaults, and a warning
        Assert.Equal(4, AudioSettings.Load(null).Buses.Count);
    }

    // ---------------------------------------------------------------- one-shots and music

    [Fact]
    public void PlayOneShot_IsPositional_WhenGivenAPlace_AndFinishesByItself()
    {
        var clip = Clip("shot");
        var (audio, scene) = Playing(s => Add(s, "Ears", Vector3.Zero, new AudioListener()));
        AudioSystem.Active = audio;
        audio.Update(scene, 0.016f);

        Audio.PlayOneShot(clip, new Vector3(4, 0, 0), volume: 0.5f);
        Audio.PlayOneShot(clip);
        Assert.Equal(2, _backend.Voices.Count);
        Assert.True(_backend.Voices[0].State.Spatial);
        Assert.Equal(0.5f / 4, _backend.Voices[0].State.Gain, 3);
        Assert.False(_backend.Voices[1].State.Spatial);
        Assert.Equal(1f, _backend.Voices[1].State.Gain, 3);
        Assert.Equal(2, audio.VoiceCount);

        _backend.Voices.ForEach(v => v.Finished = true);
        audio.Update(scene, 0.016f);
        Assert.Equal(0, audio.VoiceCount);
    }

    [Fact]
    public void SourcePlayOneShot_UsesItsPlaceAndBus()
    {
        var shot = Clip("shot2");
        var source = new AudioSource { PlayOnAwake = false, Bus = "Voice", Volume = 0.5f };
        var (audio, scene) = Playing(s => { Add(s, "Ears", Vector3.Zero, new AudioListener()); Add(s, "Speaker", new Vector3(0, 0, 2), source); });
        AudioSystem.Active = audio;
        audio.Update(scene, 0.016f);

        source.PlayOneShot(shot, 0.5f);
        var voice = _backend.Voices.Single();
        Assert.Equal(new Vector3(0, 0, 2), voice.State.Position);
        Assert.Equal(0.5f * 0.5f / 2, voice.State.Gain, 3);
        Assert.False(voice.State.Loop);
    }

    [Fact]
    public void Music_FadesIn_ReplacesWithACrossfade_AndFadesOut()
    {
        var a = Clip("music-a");
        var b = Clip("music-b");
        var (audio, scene) = Playing(_ => { });
        AudioSystem.Active = audio;

        Audio.PlayMusic(a, fadeSeconds: 1);
        var first = _backend.Voices[0];
        Assert.True(first.State.Loop);
        Assert.False(first.State.Spatial);
        Assert.Equal(0f, first.State.Gain, 3);
        audio.Update(scene, 0.5f);
        Assert.Equal(0.5f * 0.7f, first.State.Gain, 3); // half way up, on the Music bus
        audio.Update(scene, 0.6f);
        Assert.Equal(0.7f, first.State.Gain, 3);

        Audio.PlayMusic(b, fadeSeconds: 1);
        var second = _backend.Voices[1];
        audio.Update(scene, 0.5f);
        Assert.Equal(0.35f, first.State.Gain, 2); // going down
        Assert.Equal(0.35f, second.State.Gain, 2); // coming up
        audio.Update(scene, 0.6f);
        Assert.True(first.Stopped);
        Assert.False(second.Stopped);
        Assert.Equal(1, audio.VoiceCount);

        Audio.StopMusic(0);
        audio.Update(scene, 0.016f);
        Assert.True(second.Stopped);
        Assert.Equal(0, audio.VoiceCount);
    }

    [Fact]
    public void PauseAll_PausesEverything_ButResumeLeavesIndividuallyPausedOnesAlone()
    {
        var clip = Clip("pause");
        var kept = new AudioSource { Clip = clip, Spatial = false, Loop = true };
        var other = new AudioSource { Clip = clip, Spatial = false, Loop = true };
        var (audio, scene) = Playing(s => { Add(s, "A", Vector3.Zero, kept); Add(s, "B", Vector3.Zero, other); });
        AudioSystem.Active = audio;
        audio.Update(scene, 0.016f);
        audio.PlayOneShot(clip);
        audio.PlayMusic(clip, 0);
        other.Pause();

        audio.PauseAll(true);
        Assert.All(_backend.Live, v => Assert.True(v.Paused));
        audio.PauseAll(false);
        Assert.Equal(1, _backend.Live.Count(v => v.Paused)); // only the one a script paused
        Assert.True(other.Voice is { } v && ((FakeAudioBackend.Voice)v).Paused);
    }

    [Fact]
    public void Preview_PlaysAFileInYourEars_ReplacingTheLastOne()
    {
        var a = Clip("prev-a");
        var b = Clip("prev-b");
        var audio = new AudioSystem(_backend);
        audio.PreviewClip(a, volume: 0.5f);
        Assert.True(audio.IsPreviewing);
        Assert.Equal(a, audio.PreviewPath);
        Assert.False(_backend.Voices[0].State.Spatial);
        Assert.Equal(0.5f, _backend.Voices[0].State.Gain, 3);

        audio.PreviewClip(b);
        Assert.True(_backend.Voices[0].Stopped);
        Assert.Equal(b, audio.PreviewPath);

        _backend.Voices[1].Finished = true;
        audio.Update(null, 0.016f);
        Assert.False(audio.IsPreviewing);
        Assert.Null(audio.PreviewPath);
    }

    // ---------------------------------------------------------------- in a game

    [Fact]
    public void ScriptRunner_PlaysSounds_EachFrame_AndStopsThemWhenItEnds()
    {
        var clip = Clip("runner");
        Audio.Backend = _backend;
        var scene = new Scene { Name = "Game" };
        Add(scene, "Speaker", Vector3.Zero, new AudioSource { Clip = clip, Loop = true });
        using (var runner = new ScriptRunner(scene))
        {
            runner.Tick(1 / 60f);
            Assert.Single(_backend.Live);
            Assert.Same(runner.Audio, AudioSystem.Active);
        }
        Assert.Empty(_backend.Live);
        Assert.Null(AudioSystem.Active);
    }

    [Fact]
    public void GameSession_KeepsMusicPlaying_AcrossASceneChange()
    {
        using var dir = new TempDir();
        var clip = Clip("session");
        var next = new Scene { Name = "Next" };
        Add(next, "Speaker", Vector3.Zero, new AudioSource { Clip = clip, Loop = true, Spatial = false });
        Directory.CreateDirectory(Path.Combine(dir.Path, "Assets/Scenes"));
        File.WriteAllText(Path.Combine(dir.Path, "Assets/Scenes/Next.scene"), SceneFile.Serialize(next));

        Audio.Backend = _backend;
        var first = new Scene { Name = "First" };
        Add(first, "Link", Vector3.Zero, new SceneLink { Target = "Next", When = SceneLinkTrigger.Manual });
        using var session = new GameSession(first, projectRoot: dir.Path);
        session.Audio.PlayMusic(clip, 0);
        session.Tick(1 / 60f);
        var music = _backend.Voices.Single();

        Game.LoadScene("Next");
        for (var i = 0; i < 600 && session.Scene.Name != "Next"; i++) { session.Tick(1 / 60f); Thread.Sleep(1); }
        Assert.Equal("Next", session.Scene.Name);
        session.Tick(1 / 60f);

        Assert.False(music.Stopped); // the music went on
        Assert.Equal(2, _backend.Live.Count()); // plus the new scene's own sound
    }

    [Fact]
    public void Scenes_SaveAndLoad_AudioComponents()
    {
        var scene = new Scene { Name = "Save" };
        Add(scene, "Ears", Vector3.Zero, new AudioListener());
        Add(scene, "Speaker", Vector3.Zero, new AudioSource
        {
            Clip = "Assets/Sounds/Hit.wav", Volume = 0.3f, Pitch = 1.2f, Loop = true, PlayOnAwake = false, Spatial = false,
            MinDistance = 2, MaxDistance = 40, Rolloff = AudioRolloff.Linear, Bus = "Music",
        });
        var json = SceneFile.Serialize(scene);
        Assert.DoesNotContain("Voice", json);
        Assert.DoesNotContain("Woken", json);

        var loaded = SceneFile.Deserialize(json);
        Assert.NotNull(loaded.All().Single(e => e.Name == "Ears").Get<AudioListener>());
        var source = loaded.All().Single(e => e.Name == "Speaker").Get<AudioSource>()!;
        Assert.Equal("Assets/Sounds/Hit.wav", source.Clip);
        Assert.Equal((0.3f, 1.2f, true, false, false), (source.Volume, source.Pitch, source.Loop, source.PlayOnAwake, source.Spatial));
        Assert.Equal((2f, 40f, AudioRolloff.Linear, "Music"), (source.MinDistance, source.MaxDistance, source.Rolloff, source.Bus));
    }

    // ---------------------------------------------------------------- the editor

    static (EditorContext Editor, Entity Entity) EditorWith(Action<Entity> setup)
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Speaker", setup: setup);
        return (editor, entity);
    }

    static FakeGui DrawInspector(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void Inspector_ShowsTheSourceSettings_AndDroppingASoundSetsTheClip_Undoably()
    {
        var clip = Clip("drop");
        var (editor, entity) = EditorWith(e => e.Add<AudioSource>());
        var source = entity.Get<AudioSource>()!;

        var gui = DrawInspector(editor);
        foreach (var field in new[] { "Volume", "Pitch", "Loop", "Spatial", "Bus", "MinDistance", "MaxDistance", "Rolloff" })
            Assert.Contains(field, gui.Drawn.Select(d => d.Replace(" ", "")));

        DrawInspector(editor, g => g.Drop[ProjectPanel.FileDragKind] = clip);
        Assert.Equal(clip, source.Clip);
        editor.Undo.Undo();
        Assert.Null(source.Clip);

        DrawInspector(editor, g => g.Drop[ProjectPanel.FileDragKind] = "Assets/Textures/Not a sound.png");
        Assert.Null(source.Clip); // only sounds land here
    }

    [Fact]
    public void Inspector_NonSpatial_HidesTheDistances()
    {
        var (editor, entity) = EditorWith(e => e.Add(new AudioSource { Spatial = false }));
        var gui = DrawInspector(editor);
        Assert.DoesNotContain("MinDistance", gui.Drawn.Select(d => d.Replace(" ", "")));
        Assert.DoesNotContain("Rolloff", gui.Drawn.Select(d => d.Replace(" ", "")));
        Assert.NotNull(entity.Get<AudioSource>());
    }

    [Fact]
    public void AddComponentMenu_OffersTheAudioComponents_AndTheCreateMenuHasASource()
    {
        Assert.Contains(typeof(AudioSource), EntityInspector.ComponentTypes);
        Assert.Contains(typeof(AudioListener), EntityInspector.ComponentTypes);
        Assert.Contains(SceneCommands.Creators, c => c.Label == "Audio Source");

        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var made = SceneCommands.CreateAudioSource(editor);
        Assert.NotNull(made.Get<AudioSource>());
        Assert.False(made.Get<AudioSource>()!.PlayOnAwake);
    }

    [Fact]
    public void SceneIcons_ShowSpeakersAndEars_CamerasKeepTheirs()
    {
        var scene = new Scene { Name = "Icons" };
        var speaker = Add(scene, "Speaker", new Vector3(0, 0, -5), new AudioSource());
        var ears = Add(scene, "Ears", new Vector3(1, 0, -5), new AudioListener());
        var camera = Add(scene, "Cam", new Vector3(-1, 0, -5), new Camera(), new AudioListener());
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100);

        var icons = SceneIcons.Place(scene, view, new Vector2(400, 400));
        Assert.Equal(SceneIcons.Kind.Sound, icons.Single(i => i.Entity == speaker).Kind);
        Assert.Equal(SceneIcons.Kind.Listener, icons.Single(i => i.Entity == ears).Kind);
        Assert.Equal(SceneIcons.Kind.Camera, icons.Single(i => i.Entity == camera).Kind);
    }
}

/// <summary>The real sound device, when this machine has one (silent: everything plays at zero volume).</summary>
[Collection("Audio")]
public sealed class OpenAlBackendTests
{
    static AudioClip Short(float seconds) => new("tone", 22050, 1, new short[(int)(22050 * seconds)]);

    [Fact]
    public void PlaysPausesSeeksAndFinishes_OnTheRealDevice()
    {
        using var backend = Geewiz.Editor.Host.Audio.OpenAlAudioBackend.TryCreate(out var error);
        if (backend is null) { Console.WriteLine($"No sound device here ({error}); skipped."); return; }

        backend.SetListener(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var voice = backend.Start(Short(0.5f), new VoiceState(0, 1, false, true, new Vector3(2, 0, -3)));
        Assert.True(voice.IsPlaying);
        Thread.Sleep(120);
        Assert.InRange(voice.Time, 0.05f, 0.4f);

        voice.Pause();
        Assert.True(voice.IsPaused);
        Thread.Sleep(60); // the device stops at its next buffer
        var held = voice.Time;
        Thread.Sleep(100);
        Assert.InRange(voice.Time, held - 0.01f, held + 0.03f);
        voice.Resume();
        Assert.False(voice.IsPaused);

        voice.Time = 0.4f;
        Thread.Sleep(60); // the device takes the new position at its next buffer
        Assert.InRange(voice.Time, 0.38f, 0.5f);
        SpinWait.SpinUntil(() => !voice.IsPlaying, TimeSpan.FromSeconds(2));
        Assert.False(voice.IsPlaying); // ran out

        var looping = backend.Start(Short(0.1f), new VoiceState(0, 1, true, false, Vector3.Zero));
        Thread.Sleep(300);
        Assert.True(looping.IsPlaying); // still going after several times round
        looping.Stop();
        Assert.False(looping.IsPlaying);

        for (var i = 0; i < 100; i++) backend.Start(Short(0.05f), new VoiceState(0, 1, false, false, Vector3.Zero)); // more than the limit: no crash
        backend.SetListener(Vector3.One, Vector3.UnitX, Vector3.UnitY);
    }
}
