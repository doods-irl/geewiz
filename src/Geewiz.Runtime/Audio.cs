using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>Sound as 16-bit samples (interleaved when stereo). Read from WAV, OGG or MP3 files by <see cref="AudioClips"/>.</summary>
public sealed class AudioClip(string name, int sampleRate, int channels, short[] samples)
{
    public string Name { get; } = name;
    public int SampleRate { get; } = sampleRate;

    /// <summary>1 (mono) or 2 (stereo).</summary>
    public int Channels { get; } = channels;

    public short[] Samples { get; } = samples;

    /// <summary>Samples per channel.</summary>
    public int Length => Samples.Length / Math.Max(1, Channels);

    public float Duration => SampleRate <= 0 ? 0 : (float)Length / SampleRate;

    AudioClip? _mono;

    /// <summary>Both channels averaged (positional sounds are mono: they get their direction from where they are).</summary>
    public AudioClip Mono
    {
        get
        {
            if (Channels == 1) return this;
            return _mono ??= new AudioClip(Name, SampleRate, 1, Enumerable.Range(0, Length).Select(i => (short)((Samples[i * 2] + Samples[i * 2 + 1]) / 2)).ToArray());
        }
    }
}

/// <summary>
/// Reads sound files in a project (WAV, OGG, MP3), cached until the file changes. Sources refer to them by path
/// (e.g. "Assets/Sounds/Hit.wav").
/// </summary>
public static class AudioClips
{
    public static readonly string[] Extensions = [".wav", ".ogg", ".mp3"];

    /// <summary>The open project's folder: sound paths are relative to it.</summary>
    public static string? ProjectRoot { get; set; }

    static readonly Dictionary<string, (DateTime Written, AudioClip? Clip, string? Error)> Cache = new(StringComparer.Ordinal);
    static readonly Dictionary<string, AudioClip> Embedded = new(StringComparer.Ordinal);
    static readonly object Lock = new();

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>A clip by path (relative to the project, or absolute), or null if it's missing or unreadable (see <see cref="ErrorOf"/>).</summary>
    public static AudioClip? Load(string? path) => string.IsNullOrWhiteSpace(path) ? null : Entry(path).Clip;

    public static string? ErrorOf(string path) => Entry(path).Error;

    static (DateTime Written, AudioClip? Clip, string? Error) Entry(string path)
    {
        lock (Lock)
        {
            if (Embedded.TryGetValue(path, out var embedded)) return (DateTime.MinValue, embedded, null);
            if (StepNoises.Named(path) is { } step) return (DateTime.MinValue, Embedded[path] = step, null);
            var full = ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;
            var written = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            if (Cache.TryGetValue(full, out var cached) && cached.Written == written) return cached;
            (DateTime, AudioClip?, string?) entry;
            if (written == DateTime.MinValue) entry = (written, null, $"There's no sound at {path}.");
            else
            {
                try
                {
                    entry = (written, Decode(Path.GetFileNameWithoutExtension(full), File.ReadAllBytes(full), Path.GetExtension(full)), null);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or EndOfStreamException or ArgumentException or InvalidOperationException)
                {
                    entry = (written, null, e.Message);
                    Log.Error($"Couldn't read the sound {path}: {e.Message}");
                }
            }
            Cache[full] = entry;
            return entry;
        }
    }

    /// <summary>Makes a clip available under <paramref name="path"/> without a file (generated sounds, tests).</summary>
    public static void Add(string path, AudioClip clip)
    {
        lock (Lock) Embedded[path] = clip;
    }

    public static void Clear()
    {
        lock (Lock)
        {
            Cache.Clear();
            Embedded.Clear();
        }
    }

    /// <summary>Decodes a sound file's bytes; <paramref name="extension"/> says which format (".wav", ".ogg", ".mp3").</summary>
    public static AudioClip Decode(string name, byte[] bytes, string extension) => extension.ToLowerInvariant() switch
    {
        ".wav" => DecodeWav(name, bytes),
        ".ogg" => DecodeOgg(name, bytes),
        ".mp3" => DecodeMp3(name, bytes),
        var other => throw new NotSupportedException($"{other} sounds aren't supported: use .wav, .ogg or .mp3."),
    };

    static AudioClip DecodeWav(string name, byte[] data)
    {
        if (data.Length < 12 || System.Text.Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || System.Text.Encoding.ASCII.GetString(data, 8, 4) != "WAVE")
            throw new InvalidDataException("This isn't a WAV file.");
        int format = 0, channels = 0, rate = 0, bits = 0, dataStart = -1, dataLength = 0;
        for (var at = 12; at + 8 <= data.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(data, at, 4);
            var size = (int)Math.Min(BitConverter.ToUInt32(data, at + 4), (uint)(data.Length - at - 8));
            if (id == "fmt " && size >= 16)
            {
                format = BitConverter.ToUInt16(data, at + 8);
                channels = BitConverter.ToUInt16(data, at + 10);
                rate = (int)BitConverter.ToUInt32(data, at + 12);
                bits = BitConverter.ToUInt16(data, at + 22);
                if (format == 0xFFFE && size >= 26) format = BitConverter.ToUInt16(data, at + 32); // extensible: the real format is in the sub-format
            }
            else if (id == "data") { dataStart = at + 8; dataLength = size; }
            at += 8 + size + (size & 1);
        }
        if (dataStart < 0 || channels < 1 || rate < 1) throw new InvalidDataException("This WAV file has no readable sound in it.");
        if (format is not (1 or 3)) throw new NotSupportedException($"This WAV is compressed (format {format}); save it as plain PCM.");
        var bytesPer = bits / 8;
        if (bytesPer is < 1 or > 4 || (format == 3 && bytesPer != 4)) throw new NotSupportedException($"{bits}-bit WAV files aren't supported.");

        var frames = dataLength / (bytesPer * channels);
        var keep = Math.Min(channels, 2); // more than two channels: the first two
        var samples = new short[frames * keep];
        for (var f = 0; f < frames; f++)
            for (var c = 0; c < keep; c++)
            {
                var at = dataStart + (f * channels + c) * bytesPer;
                samples[f * keep + c] = (format, bytesPer) switch
                {
                    (1, 1) => (short)((data[at] - 128) << 8),
                    (1, 2) => BitConverter.ToInt16(data, at),
                    (1, 3) => (short)(data[at + 1] | data[at + 2] << 8), // the top 16 of the 24 bits
                    (1, 4) => (short)(BitConverter.ToInt32(data, at) >> 16),
                    _ => (short)Math.Clamp(BitConverter.ToSingle(data, at) * 32767f, -32768f, 32767f),
                };
            }
        return new AudioClip(name, rate, keep, samples);
    }

    static AudioClip DecodeOgg(string name, byte[] data)
    {
        using var reader = new NVorbis.VorbisReader(new MemoryStream(data));
        return FromFloats(name, reader.SampleRate, reader.Channels, (buffer, count) => reader.ReadSamples(buffer, 0, count));
    }

    static AudioClip DecodeMp3(string name, byte[] data)
    {
        using var file = new NLayer.MpegFile(new MemoryStream(data));
        return FromFloats(name, file.SampleRate, file.Channels, (buffer, count) => file.ReadSamples(buffer, 0, count));
    }

    /// <summary>Reads floats from a decoder until it runs dry, as 16-bit (first two channels).</summary>
    static AudioClip FromFloats(string name, int rate, int channels, Func<float[], int, int> read)
    {
        if (channels < 1 || rate < 1) throw new InvalidDataException("This sound has no readable audio.");
        var all = new List<short>();
        var buffer = new float[4096 * channels];
        int got;
        while ((got = read(buffer, buffer.Length)) > 0)
            for (var f = 0; f + channels <= got; f += channels)
                for (var c = 0; c < Math.Min(channels, 2); c++) all.Add((short)Math.Clamp(buffer[f + c] * 32767f, -32768f, 32767f));
        return new AudioClip(name, rate, Math.Min(channels, 2), [.. all]);
    }
}

/// <summary>A mixing channel: sounds on it share its volume (Music, Effects...), set in Project Settings > Audio.</summary>
public sealed class AudioBus
{
    public string Name { get; set; } = "Bus";
    public float Volume { get; set; } = 1f;
    public bool Mute { get; set; }
}

/// <summary>A project's audio mixer: a master volume and named buses, saved in ProjectSettings/Audio.json.</summary>
public sealed class AudioSettings
{
    public const string File = "ProjectSettings/Audio.json";

    public static AudioSettings Current { get; set; } = new();

    public float MasterVolume { get; set; } = 1f;

    public List<AudioBus> Buses { get; set; } =
    [
        new() { Name = "Effects" }, new() { Name = "Music", Volume = 0.7f }, new() { Name = "Ambient", Volume = 0.8f }, new() { Name = "Voice" },
    ];

    public AudioBus? Bus(string? name) => Buses.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AudioSettings Load(string? projectRoot)
    {
        if (projectRoot is null) return new AudioSettings();
        var path = Path.Combine(projectRoot, File);
        try
        {
            return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<AudioSettings>(System.IO.File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Warning($"Couldn't read {File} ({e.Message}); using the default audio settings.");
            return new AudioSettings();
        }
    }

    public void Save(string projectRoot)
    {
        var path = Path.Combine(projectRoot, File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, ToJson());
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public AudioSettings Clone() => JsonSerializer.Deserialize<AudioSettings>(ToJson(), Json)!;

    public void CopyFrom(AudioSettings other)
    {
        MasterVolume = other.MasterVolume;
        Buses = other.Buses.Select(b => new AudioBus { Name = b.Name, Volume = b.Volume, Mute = b.Mute }).ToList();
    }
}

/// <summary>How a positional sound fades with distance.</summary>
public enum AudioRolloff
{
    /// <summary>Like real sound: loud close up, quickly quieter, then slowly (1/distance), cut off at the maximum distance.</summary>
    Natural,
    /// <summary>Even fade from full volume at the minimum distance to silence at the maximum.</summary>
    Linear,
    /// <summary>Drawn by you: <see cref="AudioSource.RolloffCurve"/> gives the volume (0..1) along the distance from 0 to the maximum.</summary>
    Custom,
}

/// <summary>
/// Plays a sound from an object. Positional sounds (the default) come from where the object is, heard from the
/// <see cref="AudioListener"/> (or the camera): quieter and panned by distance and direction. Positional sounds
/// are played as mono. Scripts call <c>Get&lt;AudioSource&gt;().Play()</c>.
/// </summary>
public sealed class AudioSource : Component
{
    /// <summary>A sound file in the project, e.g. "Assets/Sounds/Hit.wav".</summary>
    public string? Clip { get; set; }

    public float Volume { get; set; } = 1f;

    /// <summary>Speed and pitch together: 2 is an octave up, twice as fast.</summary>
    public float Pitch { get; set; } = 1f;

    public bool Loop { get; set; }

    /// <summary>Start playing when the game starts (or the object is first active).</summary>
    public bool PlayOnAwake { get; set; } = true;

    /// <summary>Comes from where the object is (on), or plays evenly in your ears (off: music, menus).</summary>
    public bool Spatial { get; set; } = true;

    /// <summary>Spatial: full volume within this distance, in metres.</summary>
    public float MinDistance { get; set; } = 1f;

    /// <summary>Spatial: silent beyond this distance.</summary>
    public float MaxDistance { get; set; } = 25f;

    public AudioRolloff Rolloff { get; set; } = AudioRolloff.Natural;

    /// <summary>With <see cref="AudioRolloff.Custom"/>: the volume at each distance, from 0 (at the source) to 1 (at the maximum distance). Null: a straight fade.</summary>
    public Curve? RolloffCurve { get; set; }

    /// <summary>The mixer bus it plays on (Project Settings > Audio).</summary>
    public string Bus { get; set; } = "Effects";

    /// <summary>0..1: how much it echoes in the space it's in (a <see cref="ReverbZone"/>). Only positional sounds echo.</summary>
    public float Reverb { get; set; } = 1f;

    /// <summary>What it says, or what sound it is ("A door creaks"), for <see cref="Subtitles"/>. A line may begin with its time in the sound (<c>2.5 And then…</c>).</summary>
    [Multiline(3), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Caption { get; set; } = "";

    /// <summary>Who says it. Empty, it is a sound and not speech, unless it plays on the Voice bus.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Speaker { get; set; } = "";

    // ---------------------------------------------------------------- what scripts do

    /// <summary>Plays <see cref="Clip"/> from the start (again, if it's playing).</summary>
    public void Play() => AudioSystem.Active?.Play(this);

    /// <summary>Stops, and the next <see cref="Play"/> starts from the beginning.</summary>
    public void Stop() => AudioSystem.Active?.Stop(this);

    public void Pause() => AudioSystem.Active?.Pause(this, true);

    public void UnPause() => AudioSystem.Active?.Pause(this, false);

    /// <summary>Plays another sound once, over whatever this is playing (at <paramref name="volumeScale"/> of this source's volume).</summary>
    public void PlayOneShot(string clip, float volumeScale = 1f) => AudioSystem.Active?.PlayOneShot(clip, this, volumeScale);

    [JsonIgnore, Hide] public bool IsPlaying => AudioSystem.Active?.IsPlaying(this) ?? false;

    /// <summary>Seconds into the sound (settable: seeks).</summary>
    [JsonIgnore, Hide]
    public float Time
    {
        get => AudioSystem.Active?.TimeOf(this) ?? 0;
        set => AudioSystem.Active?.Seek(this, value);
    }

    // The system's bookkeeping for this source.
    [JsonIgnore, Hide] internal IAudioVoice? Voice;
    [JsonIgnore, Hide] internal bool Woken, WantsPlay, Paused;
}

/// <summary>Where sounds are heard from: put it on the camera (or the player). With none, the first active camera is used.</summary>
public sealed class AudioListener : Component;
