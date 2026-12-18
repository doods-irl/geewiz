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
        _efx = Efx.TryLoad(al, alc, device);
    }

    // ---------------------------------------------------------------- echoes and muffling (OpenAL's effects extension, when the device has it)

    readonly Efx? _efx;

    /// <summary>Whether the device can echo and muffle sounds.</summary>
    public bool HasEffects => _efx is not null;

    public void SetEnvironment(in AudioEnvironment e) => _efx?.SetReverb(e);

    /// <summary>
    /// The effects extension (EFX): one reverb on one shared send that every positional voice feeds, and a low-pass filter on each voice's direct sound for muffling. Filters are
    /// copied into a source when attached, so two filter objects are set up and attached afresh for each voice.
    /// </summary>
    sealed class Efx
    {
        const int EffectType = 0x8001, EffectReverb = 0x0001;
        const int ReverbDensity = 0x0001, ReverbDiffusion = 0x0002, ReverbGain = 0x0003, ReverbGainHF = 0x0004, ReverbDecay = 0x0005, ReverbDecayHFRatio = 0x0006,
            ReverbReflectionsGain = 0x0007, ReverbReflectionsDelay = 0x0008, ReverbLateGain = 0x0009, ReverbLateDelay = 0x000A;
        const int SlotEffect = 0x0001, SlotGain = 0x0002;
        const int FilterType = 0x8001, FilterLowpass = 0x0001, LowpassGain = 0x0001, LowpassGainHF = 0x0002;
        const int DirectFilter = 0x20005, AuxiliarySendFilter = 0x20006;

        readonly delegate* unmanaged[Cdecl]<int, uint*, void> _genEffects, _genSlots, _genFilters;
        readonly delegate* unmanaged[Cdecl]<uint, int, int, void> _effecti, _sloti, _filteri, _sourcei;
        readonly delegate* unmanaged[Cdecl]<uint, int, float, void> _effectf, _slotf, _filterf;
        readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, void> _source3i;
        readonly uint _effect, _slot, _direct, _send;

        Efx(AL al)
        {
            nint F<T>(string name)
            {
                var at = (nint)al.GetProcAddress(name);
                return at == 0 ? throw new EntryPointNotFoundException(name) : at;
            }
            _genEffects = (delegate* unmanaged[Cdecl]<int, uint*, void>)F<nint>("alGenEffects");
            _genSlots = (delegate* unmanaged[Cdecl]<int, uint*, void>)F<nint>("alGenAuxiliaryEffectSlots");
            _genFilters = (delegate* unmanaged[Cdecl]<int, uint*, void>)F<nint>("alGenFilters");
            _effecti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F<nint>("alEffecti");
            _effectf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F<nint>("alEffectf");
            _sloti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F<nint>("alAuxiliaryEffectSloti");
            _slotf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F<nint>("alAuxiliaryEffectSlotf");
            _filteri = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F<nint>("alFilteri");
            _filterf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F<nint>("alFilterf");
            _sourcei = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F<nint>("alSourcei");
            _source3i = (delegate* unmanaged[Cdecl]<uint, int, int, int, int, void>)F<nint>("alSource3i");
            uint id;
            _genEffects(1, &id); _effect = id;
            _genSlots(1, &id); _slot = id;
            _genFilters(1, &id); _direct = id;
            _genFilters(1, &id); _send = id;
            _effecti(_effect, EffectType, EffectReverb);
            _filteri(_direct, FilterType, FilterLowpass);
            _filteri(_send, FilterType, FilterLowpass);
            SetReverb(AudioEnvironment.Open);
        }

        public static Efx? TryLoad(AL al, ALContext alc, Device* device)
        {
            try
            {
                if (!alc.IsExtensionPresent(device, "ALC_EXT_EFX")) { Log.Info("Sound: the device has no effects, so there are no echoes or muffling."); return null; }
                var efx = new Efx(al);
                return al.GetError() == AudioError.NoError ? efx : null;
            }
            catch (EntryPointNotFoundException e)
            {
                Log.Info($"Sound: no echoes or muffling ({e.Message} is missing).");
                return null;
            }
        }

        public void SetReverb(in AudioEnvironment e)
        {
            _effectf(_effect, ReverbDensity, Math.Clamp(e.Density, 0, 1));
            _effectf(_effect, ReverbDiffusion, 1);
            _effectf(_effect, ReverbGain, Math.Clamp(e.Wet, 0, 1));
            _effectf(_effect, ReverbGainHF, Math.Clamp(e.Brightness, 0.01f, 1));
            _effectf(_effect, ReverbDecay, Math.Clamp(e.Decay, 0.1f, 20));
            _effectf(_effect, ReverbDecayHFRatio, Math.Clamp(0.3f + e.Brightness, 0.1f, 2));
            _effectf(_effect, ReverbReflectionsGain, Math.Clamp(e.Early, 0, 3.16f));
            _effectf(_effect, ReverbReflectionsDelay, Math.Clamp(e.Delay, 0, 0.3f));
            _effectf(_effect, ReverbLateGain, 1.26f);
            _effectf(_effect, ReverbLateDelay, Math.Clamp(e.Delay * 1.5f, 0, 0.1f));
            _sloti(_slot, SlotEffect, (int)_effect); // the slot takes a copy: give it the new settings
            _slotf(_slot, SlotGain, e.Wet > 0 ? 1 : 0);
        }

        /// <summary>A voice's muffling and how much of it echoes.</summary>
        public void Apply(uint source, in VoiceState state)
        {
            var muffle = Math.Clamp(state.Muffle, 0, 1);
            _filterf(_direct, LowpassGain, 1 - muffle * 0.35f);       // muffled sound is a little quieter as well as duller
            _filterf(_direct, LowpassGainHF, MathF.Max(1 - muffle, 0.01f));
            _sourcei(source, DirectFilter, (int)_direct);
            _filterf(_send, LowpassGain, Math.Clamp(state.Reverb, 0, 1));
            _filterf(_send, LowpassGainHF, MathF.Max(1 - muffle, 0.01f));
            _source3i(source, AuxiliarySendFilter, state.Reverb > 0 ? (int)_slot : 0, 0, (int)_send);
        }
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
        catch (Exception e) when (e is FileNotFoundException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or NotSupportedException)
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
            owner._efx?.Apply(source, state);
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
