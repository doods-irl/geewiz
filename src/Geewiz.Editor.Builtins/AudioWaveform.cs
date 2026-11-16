using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>A sound's shape: for each of a number of equal slices of it, and each channel, the lowest and highest sample (-1..1).</summary>
public sealed class WaveformPeaks(int channels, int buckets, float[][] low, float[][] high)
{
    public int Channels { get; } = channels;
    public int Buckets { get; } = buckets;
    public float[][] Low { get; } = low;
    public float[][] High { get; } = high;

    /// <summary>The same shape in <paramref name="columns"/> slices (fewer or equal to what it has): each the extremes of the slices it covers.</summary>
    public (float Low, float High)[] Reduce(int channel, int columns)
    {
        columns = Math.Clamp(columns, 1, Buckets);
        var result = new (float, float)[columns];
        for (var c = 0; c < columns; c++)
        {
            int from = (int)((long)c * Buckets / columns), to = Math.Max(from + 1, (int)((long)(c + 1) * Buckets / columns));
            float low = 0, high = 0;
            for (var i = from; i < Math.Min(to, Buckets); i++)
            {
                low = MathF.Min(low, Low[channel][i]);
                high = MathF.Max(high, High[channel][i]);
            }
            result[c] = (low, high);
        }
        return result;
    }
}

/// <summary>What measuring a sound found.</summary>
public sealed record AudioStats(float Peak, float Rms, int ClippedSamples, float LeadingSilence, float TrailingSilence, float LoopJump)
{
    /// <summary>Samples this close to nothing count as silence.</summary>
    public const float SilenceThreshold = 0.01f;

    public const int ClippedWarning = 3;
    public const float LoopJumpWarning = 0.25f;
    public const float SilenceWarning = 0.25f;
}

/// <summary>The pure parts of the audio Inspector: a sound's waveform and measurements (cached per clip), how pitch and volume change what you hear, and where a listener is.</summary>
public static class AudioWaveform
{
    public const int Buckets = 1024;

    static readonly ConditionalWeakTable<AudioClip, WaveformPeaks> PeakCache = [];
    static readonly ConditionalWeakTable<AudioClip, AudioStats> StatsCache = [];

    public static WaveformPeaks Peaks(AudioClip clip) => PeakCache.GetValue(clip, Compute);

    static WaveformPeaks Compute(AudioClip clip)
    {
        var channels = Math.Max(1, clip.Channels);
        var length = clip.Length;
        var buckets = Math.Max(1, Math.Min(Buckets, length));
        var low = new float[channels][];
        var high = new float[channels][];
        for (var c = 0; c < channels; c++) (low[c], high[c]) = (new float[buckets], new float[buckets]);
        for (var b = 0; b < buckets; b++)
        {
            int from = (int)((long)b * length / buckets), to = Math.Max(from + 1, (int)((long)(b + 1) * length / buckets));
            for (var c = 0; c < channels; c++)
            {
                float lo = 0, hi = 0;
                for (var i = from; i < Math.Min(to, length); i++)
                {
                    var v = clip.Samples[i * channels + c] / 32768f;
                    lo = MathF.Min(lo, v);
                    hi = MathF.Max(hi, v);
                }
                (low[c][b], high[c][b]) = (lo, hi);
            }
        }
        return new WaveformPeaks(channels, buckets, low, high);
    }

    public static AudioStats Measure(AudioClip clip) => StatsCache.GetValue(clip, MeasureNow);

    static AudioStats MeasureNow(AudioClip clip)
    {
        var channels = Math.Max(1, clip.Channels);
        var length = clip.Length;
        if (length == 0) return new AudioStats(0, 0, 0, 0, 0, 0);
        float peak = 0;
        double sum = 0;
        var clipped = 0;
        int first = -1, last = -1;
        for (var i = 0; i < length; i++)
        {
            float frame = 0;
            for (var c = 0; c < channels; c++)
            {
                var v = clip.Samples[i * channels + c];
                var amplitude = MathF.Abs(v) / 32768f;
                if (amplitude > peak) peak = amplitude;
                if (v >= short.MaxValue || v <= short.MinValue) clipped++;
                sum += (double)amplitude * amplitude;
                frame = MathF.Max(frame, amplitude);
            }
            if (frame > AudioStats.SilenceThreshold)
            {
                if (first < 0) first = i;
                last = i;
            }
        }
        var rms = (float)Math.Sqrt(sum / (length * channels));
        float rate = Math.Max(1, clip.SampleRate);
        var leading = first < 0 ? length / rate : first / rate;
        var trailing = first < 0 ? 0 : (length - 1 - last) / rate;
        return new AudioStats(peak, rms, clipped, leading, trailing, LoopJump(clip));
    }

    /// <summary>How big a jump there is where the end of the sound meets its start, 0..2: a loop with a jump clicks.</summary>
    public static float LoopJump(AudioClip clip)
    {
        var length = clip.Length;
        if (length < 32) return 0;
        var channels = Math.Max(1, clip.Channels);
        float Average(int from)
        {
            float total = 0;
            for (var i = from; i < from + 4; i++)
                for (var c = 0; c < channels; c++) total += clip.Samples[i * channels + c] / 32768f;
            return total / (4 * channels);
        }
        return MathF.Abs(Average(length - 4) - Average(0));
    }

    /// <summary>Decibels relative to full scale (0 dB is the loudest a sound can be): -inf for silence is written as -90.</summary>
    public static float Db(float amplitude) => amplitude <= 1e-4f ? -90f : 20f * MathF.Log10(amplitude);

    /// <summary>Semitones a pitch multiplier moves the sound by (2× is 12 up).</summary>
    public static float Semitones(float pitch) => 12f * MathF.Log2(MathF.Max(pitch, 1e-3f));

    /// <summary>What a pitch does, in words: "1.5× faster and 7 semitones higher: 3 s becomes 2 s."</summary>
    public static string PitchText(float pitch, float duration)
    {
        if (MathF.Abs(pitch - 1) < 0.005f) return "Played as recorded.";
        var semitones = Semitones(pitch);
        var direction = pitch > 1 ? "faster and" : "slower and";
        var shift = $"{MathF.Abs(semitones):0.#} semitone{(MathF.Abs(MathF.Round(semitones, 1) - 1) < 0.01f ? "" : "s")} {(pitch > 1 ? "higher" : "lower")}";
        var change = duration > 0 ? $": {duration:0.##} s becomes {duration / pitch:0.##} s." : ".";
        return $"{(pitch > 1 ? pitch : 1 / pitch):0.##}× {direction} {shift}{change}";
    }

    /// <summary>How loud a source is heard before distance: its volume, the bus's, and the master (a muted bus is 0).</summary>
    public static (float Heard, string Bus, float BusVolume, float Master) Effective(AudioSource source, AudioSettings settings)
    {
        var bus = settings.Bus(source.Bus);
        var busVolume = bus is null ? 1f : bus.Mute ? 0f : bus.Volume;
        return (source.Volume * busVolume * settings.MasterVolume, bus?.Name ?? source.Bus, busVolume, settings.MasterVolume);
    }

    /// <summary>The time in a sound under x pixels from a waveform's left edge, <paramref name="width"/> wide.</summary>
    public static float TimeAt(float x, float width, float duration) => Math.Clamp(x / MathF.Max(width, 1), 0, 1) * duration;

    /// <summary>"0:07.3" style: minutes, seconds and tenths.</summary>
    public static string Clock(float seconds)
    {
        seconds = MathF.Max(0, seconds);
        var minutes = (int)(seconds / 60);
        return $"{minutes}:{seconds - minutes * 60:00.0}";
    }

    /// <summary>"Stereo", "Mono".</summary>
    public static string ChannelsText(AudioClip clip) => clip.Channels == 1 ? "Mono" : clip.Channels == 2 ? "Stereo" : $"{clip.Channels} channels";

    /// <summary>"44.1 kHz".</summary>
    public static string RateText(int rate) => rate % 1000 == 0 ? $"{rate / 1000} kHz" : $"{rate / 1000f:0.#} kHz";
}

/// <summary>Where a positional sound's source and listener are, and how loud it is there.</summary>
public readonly record struct AudioReading(Vector3 Offset, float Distance, float Gain)
{
    /// <summary>The listener's place relative to the source, seen from above (x right, z down), and how loud it hears the source.</summary>
    public static AudioReading Of(AudioSource source, Scene scene)
    {
        var listener = AudioSystem.ListenerOf(scene).Position;
        var position = source.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var offset = listener - position;
        var distance = offset.Length();
        var gain = AudioSystem.Attenuation(source.Rolloff, distance, source.MinDistance, source.MaxDistance, source.RolloffCurve);
        return new AudioReading(offset, distance, gain);
    }

}
