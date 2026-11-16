using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Core;
using Silk.NET.OpenAL;

namespace Geewiz.Editor.Host.Audio;

/// <summary>
/// Plays the engine's sounds through OpenAL (macOS's built-in one, or OpenAL Soft elsewhere). The engine does its own
/// volume and distance fading; OpenAL is only asked to pan sounds by where they are and mix them to the speakers.
/// </summary>
public sealed unsafe class OpenAlAudioBackend : IAudioBackend
{
    readonly AL _al;
    readonly ALContext _alc;
    readonly Device* _device;
    readonly Context* _context;
    readonly ConditionalWeakTable<AudioClip, BufferOwner> _buffers = new();
    readonly ConcurrentQueue<uint> _unusedBuffers = new();
    readonly List<Voice> _voices = [];
    int _limit = 48;
    bool _reported;

    OpenAlAudioBackend(AL al, ALContext alc, Device* device, Context* context)
    {
        (_al, _alc) = (al, alc);
        _device = device;
        _context = context;
    }

    /// <summary>The sound device's name, for the log.</summary>
    public string DeviceName { get; private set; } = "";

    /// <summary>Opens the default sound device, or says why it can't (no OpenAL, no device).</summary>
    public static OpenAlAudioBackend? TryCreate(out string? error)
    {
        error = null;
        try
        {
            var alc = ALContext.GetApi(soft: false);
            var al = AL.GetApi(soft: false);
            var device = alc.OpenDevice("");
            if (device == null) { error = "there's no sound output device."; return null; }
            var context = alc.CreateContext(device, null);
            if (context == null || !alc.MakeContextCurrent(context)) { alc.CloseDevice(device); error = "the sound device wouldn't start."; return null; }
            al.SetListenerProperty(ListenerFloat.Gain, 1f);
            al.DistanceModel(DistanceModel.None);
            var name = alc.GetContextProperty(device, GetContextString.DeviceSpecifier);
            return new OpenAlAudioBackend(al, alc, device, context) { DeviceName = name ?? "" };
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or NotSupportedException)
        {
            error = $"OpenAL isn't available here ({e.GetType().Name}).";
            return null;
        }
    }

    // ---------------------------------------------------------------- buffers

    /// <summary>The clip's samples uploaded to OpenAL (once; freed when the clip is no longer used).</summary>
    uint BufferOf(AudioClip clip)
    {
        if (_buffers.TryGetValue(clip, out var owner)) return owner.Id;
        var id = _al.GenBuffer();
        fixed (short* samples = clip.Samples)
            _al.BufferData(id, clip.Channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16, samples, clip.Samples.Length * sizeof(short), clip.SampleRate);
        _buffers.Add(clip, new BufferOwner(id, _unusedBuffers));
        return id;
    }

    sealed class BufferOwner(uint id, ConcurrentQueue<uint> unused)
    {
        public readonly uint Id = id;
        ~BufferOwner() => unused.Enqueue(Id); // deleted later, on the audio thread
    }

    // ---------------------------------------------------------------- the backend

    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        while (_unusedBuffers.TryDequeue(out var id)) _al.DeleteBuffer(id);
        _voices.RemoveAll(v => v.Released);
        _al.SetListenerProperty(ListenerVector3.Position, position.X, position.Y, position.Z);
        var orientation = stackalloc float[6] { forward.X, forward.Y, forward.Z, up.X, up.Y, up.Z };
        _al.SetListenerProperty(ListenerFloatArray.Orientation, orientation);
    }

    public IAudioVoice Start(AudioClip clip, in VoiceState state, float startTime = 0)
    {
        if (_voices.Count >= _limit) _voices.RemoveAll(v => v.Released || !v.IsPlaying);
        if (_voices.Count >= _limit) return new Voice(this, 0); // too many at once: this one is silent
        var source = _al.GenSource();
        if (_al.GetError() != AudioError.NoError) { _limit = Math.Max(8, _voices.Count); return new Voice(this, 0); }
        var voice = new Voice(this, source);
        _al.SetSourceProperty(source, SourceInteger.Buffer, (int)BufferOf(clip));
        _al.SetSourceProperty(source, SourceFloat.RolloffFactor, 0f); // the engine fades by distance itself
        voice.Apply(state);
        if (startTime > 0) _al.SetSourceProperty(source, SourceFloat.SecOffset, startTime);
        _al.SourcePlay(source);
        if (_al.GetError() is var problem and not AudioError.NoError && !_reported)
        {
            _reported = true;
            Log.Warning($"The sound device reported {problem} while starting a sound.");
        }
        _voices.Add(voice);
        return voice;
    }

    sealed class Voice(OpenAlAudioBackend owner, uint source) : IAudioVoice
    {
        public bool Released => source == 0 || _released;
        bool _released;

        int State
        {
            get
            {
                if (Released) return 0;
                owner._al.GetSourceProperty(source, GetSourceInteger.SourceState, out var state);
                return state;
            }
        }

        public bool IsPlaying => State is (int)SourceState.Playing or (int)SourceState.Paused;
        public bool IsPaused => State == (int)SourceState.Paused;

        public float Time
        {
            get
            {
                if (Released) return 0;
                owner._al.GetSourceProperty(source, SourceFloat.SecOffset, out var seconds);
                return seconds;
            }
            set { if (!Released) owner._al.SetSourceProperty(source, SourceFloat.SecOffset, value); }
        }

        public void Apply(in VoiceState state)
        {
            if (Released) return;
            var al = owner._al;
            al.SetSourceProperty(source, SourceFloat.Gain, state.Gain);
            al.SetSourceProperty(source, SourceFloat.Pitch, state.Pitch);
            al.SetSourceProperty(source, SourceBoolean.Looping, state.Loop);
            al.SetSourceProperty(source, SourceBoolean.SourceRelative, !state.Spatial);
            var position = state.Spatial ? state.Position : Vector3.Zero;
            al.SetSourceProperty(source, SourceVector3.Position, position.X, position.Y, position.Z);
        }

        public void Pause() { if (!Released) owner._al.SourcePause(source); }

        public void Resume()
        {
            if (!Released && State == (int)SourceState.Paused) owner._al.SourcePlay(source);
        }

        public void Stop()
        {
            if (Released) return;
            _released = true;
            owner._al.SourceStop(source);
            owner._al.SetSourceProperty(source, SourceInteger.Buffer, 0);
            owner._al.DeleteSource(source);
        }
    }

    public void Dispose()
    {
        foreach (var voice in _voices.ToList()) voice.Stop();
        _voices.Clear();
        while (_unusedBuffers.TryDequeue(out var id)) _al.DeleteBuffer(id);
        _alc.MakeContextCurrent(null);
        _alc.DestroyContext(_context);
        _alc.CloseDevice(_device);
        _al.Dispose();
        _alc.Dispose();
    }
}
