using System.Diagnostics;
using System.Numerics;
using Geewiz.Core;

namespace Geewiz;

/// <summary>What a playing sound is doing right now, as the speakers should have it.</summary>
/// <param name="Gain">Everything multiplied in already: source, bus, master, distance.</param>
public readonly record struct VoiceState(float Gain, float Pitch, bool Loop, bool Spatial, Vector3 Position)
{
    /// <summary>0..1: how much of its high end is lost on the way (under water, behind a wall).</summary>
    public float Muffle { get; init; }

    /// <summary>0..1: how much of it is sent into the space's echo (<see cref="IAudioBackend.SetEnvironment"/>).</summary>
    public float Reverb { get; init; }
}

/// <summary>One playing sound on a backend.</summary>
public interface IAudioVoice
{
    /// <summary>Still going: started and neither finished nor stopped (a paused voice is still "playing" its place).</summary>
    bool IsPlaying { get; }
    bool IsPaused { get; }

    /// <summary>Seconds into the sound.</summary>
    float Time { get; set; }

    void Apply(in VoiceState state);
    void Pause();
    void Resume();
    void Stop();
}

/// <summary>What actually makes sound: the editor uses OpenAL; tests and headless runs use <see cref="NullAudioBackend"/>.</summary>
public interface IAudioBackend : IDisposable
{
    /// <summary>Where sounds are heard from (positions are metres in the world; forward and up say which way the listener faces).</summary>
    void SetListener(Vector3 position, Vector3 forward, Vector3 up);

    /// <summary>Starts a sound. Spatial ones are given as mono (the position gives them a direction).</summary>
    IAudioVoice Start(AudioClip clip, in VoiceState state, float startTime = 0);

    /// <summary>How the space around the listener sounds: its echo. A backend that can't do echoes ignores it.</summary>
    void SetEnvironment(in AudioEnvironment environment) { }
}

/// <summary>A backend that plays nothing (no sound device, or no sound wanted), but keeps time: voices finish when their sound would.</summary>
public sealed class NullAudioBackend : IAudioBackend
{
    sealed class Voice : IAudioVoice
    {
        readonly AudioClip _clip;
        long _started;
        float _offset, _pausedAt;
        VoiceState _state;
        bool _paused, _stopped;

        public Voice(AudioClip clip, VoiceState state, float startTime)
        {
            (_clip, _state, _offset) = (clip, state, startTime);
            _started = Stopwatch.GetTimestamp();
        }

        float Elapsed => _paused ? _pausedAt : _offset + (float)Stopwatch.GetElapsedTime(_started).TotalSeconds * _state.Pitch;

        public bool IsPlaying => !_stopped && (_state.Loop || Elapsed < _clip.Duration);
        public bool IsPaused => _paused && !_stopped;
        public float Time { get => _state.Loop && _clip.Duration > 0 ? Elapsed % _clip.Duration : MathF.Min(Elapsed, _clip.Duration); set { _offset = value; _started = Stopwatch.GetTimestamp(); _pausedAt = value; } }
        public void Apply(in VoiceState state) => _state = state;
        public void Pause() { if (!_paused) (_pausedAt, _paused) = (Elapsed, true); }
        public void Resume() { if (_paused) { _offset = _pausedAt; _started = Stopwatch.GetTimestamp(); _paused = false; } }
        public void Stop() => _stopped = true;
    }

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up) { }
    public IAudioVoice Start(AudioClip clip, in VoiceState state, float startTime = 0) => new Voice(clip, state, startTime);
    public void Dispose() { }
}

/// <summary>
/// A game's sound: plays <see cref="AudioSource"/>s from where their objects are (heard from the
/// <see cref="AudioListener"/> or the camera), one-shots and music, through the project's mixer buses. Once a
/// frame, <see cref="Update"/> moves, fades and mixes everything.
/// </summary>
public sealed class AudioSystem : IDisposable
{
    /// <summary>The system of the game running on this thread (what <see cref="Audio"/> and <see cref="AudioSource"/> talk to).</summary>
    [ThreadStatic] public static AudioSystem? Active;

    /// <summary>Plays clips outside a game (the editor's preview buttons); the editor calls <see cref="Update"/> on it each frame.</summary>
    [ThreadStatic] public static AudioSystem? Preview;

    readonly IAudioBackend _backend;
    readonly List<AudioSource> _playing = [];
    readonly List<OneShot> _oneShots = [];
    readonly Dictionary<string, (float Volume, bool Mute)> _busOverrides = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    Vector3 _listenerPosition, _listenerForward = -Vector3.UnitZ, _listenerUp = Vector3.UnitY;
    bool _paused;
    AudioEnvironment _environment = AudioEnvironment.Open, _told = AudioEnvironment.Open with { Wet = -1 };

    /// <summary>How the space around the listener sounds now (its reverb zones, or water over its head).</summary>
    public AudioEnvironment Environment => _environment;

    public AudioSystem(IAudioBackend backend)
    {
        _backend = backend;
        Master = AudioSettings.Current.MasterVolume;
    }

    /// <summary>The overall volume, 0..1 and beyond. Starts at the project's setting; scripts change it for this game.</summary>
    public float Master { get; set; }

    public Vector3 ListenerPosition => _listenerPosition;

    /// <summary>Sounds playing now (sources, one-shots and music).</summary>
    public int VoiceCount => _playing.Count(s => s.Voice is { IsPlaying: true }) + _oneShots.Count(o => o.Voice.IsPlaying) + _music.Count;

    // ---------------------------------------------------------------- mixing

    /// <summary>How loud a bus is right now: its setting (or what a script set it to), 0 when muted.</summary>
    public float BusGain(string? bus)
    {
        if (string.IsNullOrWhiteSpace(bus)) return 1;
        if (_busOverrides.TryGetValue(bus, out var over)) return over.Mute ? 0 : MathF.Max(over.Volume, 0);
        if (AudioSettings.Current.Bus(bus) is { } b) return b.Mute ? 0 : MathF.Max(b.Volume, 0);
        if (_warned.Add("bus:" + bus)) Log.Warning($"There's no audio bus called \"{bus}\". The project has: {string.Join(", ", AudioSettings.Current.Buses.Select(x => x.Name))} (Project Settings > Audio).");
        return 1;
    }

    public void SetBusVolume(string bus, float volume) =>
        _busOverrides[bus] = (Math.Max(0, volume), _busOverrides.TryGetValue(bus, out var o) && o.Mute);

    public void MuteBus(string bus, bool mute) =>
        _busOverrides[bus] = (_busOverrides.TryGetValue(bus, out var o) ? o.Volume : AudioSettings.Current.Bus(bus)?.Volume ?? 1, mute);

    /// <summary>How much of a positional sound's volume is left at <paramref name="distance"/> metres.</summary>
    public static float Attenuation(AudioRolloff rolloff, float distance, float minDistance, float maxDistance, Curve? curve = null)
    {
        minDistance = MathF.Max(minDistance, 0.01f);
        maxDistance = MathF.Max(maxDistance, minDistance + 0.01f);
        if (rolloff == AudioRolloff.Custom)
            return distance >= maxDistance ? 0 : Math.Clamp((curve ?? Curve.Linear(1, 0)).Evaluate(distance / maxDistance), 0, 1);
        if (distance <= minDistance) return 1;
        if (distance >= maxDistance) return 0;
        if (rolloff == AudioRolloff.Linear) return 1 - (distance - minDistance) / (maxDistance - minDistance);
        var fade = 1 - Math.Clamp((distance - maxDistance * 0.8f) / (maxDistance * 0.2f), 0, 1); // no click where it's cut off
        return minDistance / distance * fade;
    }

    /// <summary>What a sound is doing, given where and how it's played.</summary>
    record struct Emitter(float Volume, float Pitch, bool Loop, bool Spatial, Vector3 Position, float Min, float Max, AudioRolloff Rolloff, string? Bus, Curve? RolloffCurve = null, float Reverb = 1);

    VoiceState StateOf(in Emitter e)
    {
        var gain = e.Volume * BusGain(e.Bus) * Master;
        if (e.Spatial) gain *= Attenuation(e.Rolloff, Vector3.Distance(_listenerPosition, e.Position), e.Min, e.Max, e.RolloffCurve);
        // Only sounds in the world are in the space: music and menus (not positional) stay dry and clear.
        return new VoiceState(MathF.Max(gain, 0), Math.Clamp(e.Pitch, 0.1f, 4f), e.Loop, e.Spatial, e.Position)
            { Muffle = e.Spatial ? _environment.Muffle : 0, Reverb = e.Spatial ? Math.Clamp(e.Reverb, 0, 1) : 0 };
    }

    static Emitter EmitterOf(AudioSource s) => new(s.Volume, s.Pitch, s.Loop, s.Spatial, s.Entity?.Transform.WorldPosition() ?? Vector3.Zero,
        s.MinDistance, s.MaxDistance, s.Rolloff, s.Bus, s.RolloffCurve, s.Reverb);

    // ---------------------------------------------------------------- sources

    AudioClip? ClipFor(AudioSource source, string? path, bool spatial)
    {
        if (AudioClips.Load(path) is not { } clip)
        {
            if (!string.IsNullOrWhiteSpace(path) && _warned.Add("clip:" + path))
                Log.Warning($"{source.Entity?.Name ?? "An audio source"} can't play \"{path}\": {AudioClips.ErrorOf(path) ?? "it couldn't be read."}");
            return null;
        }
        return spatial ? clip.Mono : clip;
    }

    /// <summary>Starts (or restarts) a source's sound.</summary>
    public void Play(AudioSource source)
    {
        Release(source);
        source.WantsPlay = false;
        if (ClipFor(source, source.Clip, source.Spatial) is not { } clip) return;
        source.Voice = _backend.Start(clip, StateOf(EmitterOf(source)));
        source.Paused = false;
        if (_paused) source.Voice.Pause();
        if (!_playing.Contains(source)) _playing.Add(source);
    }

    public void Stop(AudioSource source) => Release(source);

    public void Pause(AudioSource source, bool paused)
    {
        if (source.Voice is not { } voice) return;
        source.Paused = paused;
        if (paused) voice.Pause();
        else if (!_paused) voice.Resume();
    }

    public bool IsPlaying(AudioSource source) => source.Voice is { IsPlaying: true, IsPaused: false };

    public float TimeOf(AudioSource source) => source.Voice?.Time ?? 0;

    public void Seek(AudioSource source, float seconds)
    {
        if (source.Voice is { } voice) voice.Time = Math.Max(0, seconds);
    }

    void Release(AudioSource source)
    {
        source.Voice?.Stop();
        source.Voice = null;
        _playing.Remove(source);
    }

    // ---------------------------------------------------------------- previews

    IAudioVoice? _preview;

    /// <summary>The sound file being previewed (editor), if any.</summary>
    public string? PreviewPath { get; private set; }

    public bool IsPreviewing => _preview is { IsPlaying: true };

    public float PreviewTime => _preview?.Time ?? 0;

    /// <summary>Plays a sound file evenly in your ears (not positional), replacing any other preview.</summary>
    public void PreviewClip(string path, float volume = 1f, float pitch = 1f, bool loop = false, string? bus = null)
    {
        StopPreview();
        if (AudioClips.Load(path) is not { } clip) return;
        _preview = _backend.Start(clip, StateOf(new Emitter(volume, pitch, loop, false, Vector3.Zero, 1, 1, AudioRolloff.Natural, bus)));
        PreviewPath = path;
    }

    /// <summary>Jumps the preview to <paramref name="seconds"/> into the sound (if one is playing).</summary>
    public void PreviewSeek(float seconds)
    {
        if (_preview is { IsPlaying: true } voice) voice.Time = Math.Max(0, seconds);
    }

    public void StopPreview()
    {
        _preview?.Stop();
        (_preview, PreviewPath) = (null, null);
    }

    // ---------------------------------------------------------------- one-shots and music

    sealed class OneShot(IAudioVoice voice, Emitter emitter) { public readonly IAudioVoice Voice = voice; public Emitter Emitter = emitter; }

    /// <summary>Plays a sound once, from <paramref name="source"/>'s place, bus and volume.</summary>
    public void PlayOneShot(string clip, AudioSource source, float volumeScale = 1f) =>
        PlayOneShot(clip, EmitterOf(source) with { Loop = false, Volume = source.Volume * volumeScale }, source);

    /// <summary>Plays a sound once from a place (or evenly in your ears, with no position).</summary>
    public void PlayOneShot(string clip, Vector3? position = null, float volume = 1f, string bus = "Effects", float pitch = 1f)
    {
        var emitter = new Emitter(volume, pitch, false, position is not null, position ?? Vector3.Zero, 1, 30, AudioRolloff.Natural, bus);
        PlayOneShot(clip, emitter, null);
    }

    void PlayOneShot(string clip, Emitter emitter, AudioSource? source)
    {
        var holder = source ?? new AudioSource { Clip = clip };
        if (ClipFor(holder, clip, emitter.Spatial) is not { } loaded) return;
        var voice = _backend.Start(loaded, StateOf(emitter));
        if (_paused) voice.Pause();
        _oneShots.Add(new OneShot(voice, emitter));
    }

    sealed class MusicVoice(IAudioVoice voice, float volume)
    {
        public readonly IAudioVoice Voice = voice;
        public float Level, Target = volume, Volume = volume, Speed;
        public bool StopAtZero;
    }

    readonly List<MusicVoice> _music = [];

    /// <summary>Starts looping music on the Music bus; what was playing fades out as it fades in.</summary>
    public void PlayMusic(string clip, float fadeSeconds = 1f, float volume = 1f)
    {
        StopMusic(fadeSeconds);
        var holder = new AudioSource { Clip = clip };
        if (ClipFor(holder, clip, spatial: false) is not { } loaded) return;
        var emitter = new Emitter(0, 1, true, false, Vector3.Zero, 1, 1, AudioRolloff.Natural, "Music");
        var voice = _backend.Start(loaded, StateOf(emitter));
        if (_paused) voice.Pause();
        var fade = Math.Max(fadeSeconds, 0);
        _music.Add(new MusicVoice(voice, volume) { Level = fade > 0 ? 0 : 1, Target = 1, Speed = fade > 0 ? 1 / fade : 0 });
        _music[^1].Volume = volume;
        UpdateMusic(0);
    }

    /// <summary>Fades the music out (and stops it).</summary>
    public void StopMusic(float fadeSeconds = 1f)
    {
        foreach (var m in _music.Where(m => !m.StopAtZero))
        {
            m.Target = 0;
            m.StopAtZero = true;
            m.Speed = fadeSeconds > 0 ? 1 / fadeSeconds : float.PositiveInfinity;
        }
        UpdateMusic(0);
    }

    void UpdateMusic(float dt)
    {
        foreach (var m in _music.ToList())
        {
            if (m.Speed > 0 && !float.IsPositiveInfinity(m.Speed)) m.Level = m.Level < m.Target ? MathF.Min(m.Target, m.Level + m.Speed * dt) : MathF.Max(m.Target, m.Level - m.Speed * dt);
            else m.Level = m.Target;
            var emitter = new Emitter(m.Volume * m.Level, 1, true, false, Vector3.Zero, 1, 1, AudioRolloff.Natural, "Music");
            m.Voice.Apply(StateOf(emitter));
            if ((m.StopAtZero && m.Level <= 0) || !m.Voice.IsPlaying)
            {
                m.Voice.Stop();
                _music.Remove(m);
            }
        }
    }

    // ---------------------------------------------------------------- the frame

    /// <summary>The listener's place: an AudioListener, else the first camera, else the origin.</summary>
    public static (Vector3 Position, Vector3 Forward, Vector3 Up) ListenerOf(Scene? scene)
    {
        if (scene is null) return (Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var entity = scene.All().Where(e => e.IsActiveInHierarchy()).FirstOrDefault(e => e.Get<AudioListener>() is { Enabled: true })
            ?? Camera.MainIn(scene)?.Entity;
        if (entity is null) return (Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var rotation = entity.Transform.WorldRotation();
        return (entity.Transform.WorldPosition(), Vector3.Transform(-Vector3.UnitZ, rotation), Vector3.Transform(Vector3.UnitY, rotation));
    }

    /// <summary>Once a frame: the listener, every source (starting, moving, finishing), one-shots and music.</summary>
    public void Update(Scene? scene, float dt)
    {
        (_listenerPosition, _listenerForward, _listenerUp) = ListenerOf(scene);
        _backend.SetListener(_listenerPosition, _listenerForward, _listenerUp);
        _environment = AudioEnvironment.At(scene, _listenerPosition);
        if (!_environment.Near(_told)) _backend.SetEnvironment(_told = _environment);

        var seen = new HashSet<AudioSource>();
        if (scene is not null)
            foreach (var entity in scene.All())
            {
                if (!entity.IsActiveInHierarchy()) continue;
                foreach (var source in entity.Components.OfType<AudioSource>())
                {
                    if (!source.Enabled) continue;
                    seen.Add(source);
                    Tick(source);
                }
            }

        // Sources that are gone, off or inactive stop (and play again from the start when they're back, if they play on awake).
        foreach (var gone in _playing.Where(s => !seen.Contains(s)).ToList()) Release(gone);
        if (scene is not null)
            foreach (var entity in scene.All())
                foreach (var source in entity.Components.OfType<AudioSource>())
                    if (!seen.Contains(source)) source.Woken = false;

        foreach (var shot in _oneShots.ToList())
        {
            if (!shot.Voice.IsPlaying) { _oneShots.Remove(shot); continue; }
            shot.Voice.Apply(StateOf(shot.Emitter));
        }
        UpdateMusic(dt);
        if (_preview is { IsPlaying: false }) StopPreview();
    }

    void Tick(AudioSource source)
    {
        if (!source.Woken)
        {
            source.Woken = true;
            if (source.PlayOnAwake && !string.IsNullOrWhiteSpace(source.Clip)) source.WantsPlay = true;
        }
        if (source.WantsPlay) Play(source);
        if (source.Voice is not { } voice) return;
        if (!voice.IsPlaying) // finished
        {
            source.Voice = null;
            _playing.Remove(source);
            return;
        }
        voice.Apply(StateOf(EmitterOf(source)));
    }

    // ---------------------------------------------------------------- pausing and ending

    /// <summary>Pauses (or resumes) every sound: when the game is paused.</summary>
    public void PauseAll(bool paused)
    {
        _paused = paused;
        foreach (var voice in _playing.Select(s => (s.Voice, s.Paused)).Where(v => v.Voice is not null))
            if (paused) voice.Voice!.Pause();
            else if (!voice.Paused) voice.Voice!.Resume();
        foreach (var shot in _oneShots) { if (paused) shot.Voice.Pause(); else shot.Voice.Resume(); }
        foreach (var music in _music) { if (paused) music.Voice.Pause(); else music.Voice.Resume(); }
    }

    public void StopAll()
    {
        foreach (var source in _playing.ToList()) Release(source);
        foreach (var shot in _oneShots) shot.Voice.Stop();
        foreach (var music in _music) music.Voice.Stop();
        StopPreview();
        _oneShots.Clear();
        _music.Clear();
    }

    public void Dispose()
    {
        StopAll();
        if (ReferenceEquals(Active, this)) Active = null;
        if (ReferenceEquals(Preview, this)) Preview = null;
    }
}

/// <summary>Sound for scripts: play things from anywhere, music, and the mixer. See also <see cref="AudioSource"/>.</summary>
public static class Audio
{
    [ThreadStatic] static IAudioBackend? _backend;

    /// <summary>What makes sound on this thread (the editor sets OpenAL; the default plays nothing).</summary>
    public static IAudioBackend Backend
    {
        get => _backend ??= new NullAudioBackend();
        set => _backend = value;
    }

    /// <summary>A real sound device is in use (not the silent default).</summary>
    public static bool HasDevice => _backend is not null and not NullAudioBackend;

    static AudioSystem? System => AudioSystem.Active;

    /// <summary>Plays a sound once: from a place in the world (positional), or with no position, evenly in your ears.</summary>
    public static void PlayOneShot(string clip, Vector3? position = null, float volume = 1f, string bus = "Effects", float pitch = 1f) =>
        System?.PlayOneShot(clip, position, volume, bus, pitch);

    /// <summary>Starts looping music (on the Music bus), fading out whatever music was playing.</summary>
    public static void PlayMusic(string clip, float fadeSeconds = 1f, float volume = 1f) => System?.PlayMusic(clip, fadeSeconds, volume);

    public static void StopMusic(float fadeSeconds = 1f) => System?.StopMusic(fadeSeconds);

    /// <summary>The overall volume for this game.</summary>
    public static float Master
    {
        get => System?.Master ?? AudioSettings.Current.MasterVolume;
        set { if (System is { } s) s.Master = Math.Max(0, value); }
    }

    public static float GetBusVolume(string bus) => System?.BusGain(bus) ?? AudioSettings.Current.Bus(bus)?.Volume ?? 1;

    /// <summary>Changes a bus's volume for this game (the project's setting is untouched).</summary>
    public static void SetBusVolume(string bus, float volume) => System?.SetBusVolume(bus, volume);

    public static void MuteBus(string bus, bool mute = true) => System?.MuteBus(bus, mute);

    public static void StopAll() => System?.StopAll();
}
