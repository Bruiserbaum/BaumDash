using System.Runtime.InteropServices;
using NAudio.Wave;

namespace WinUIAudioMixer.Services;

/// <summary>A fully decoded sound, held as interleaved samples in <see cref="SoundboardFormat.Wave"/>.</summary>
public sealed record SoundClip(string Id, float[] Samples);

/// <summary>Everything on the soundboard runs in one format; Windows converts at the device edges.</summary>
internal static class SoundboardFormat
{
    public static readonly WaveFormat Wave = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public static int Samples(int milliseconds) => Wave.SampleRate * Wave.Channels / 1000 * milliseconds;
}

/// <summary>Plays any number of clips at once, filling with silence in between.</summary>
internal sealed class ClipMixer : ISampleProvider
{
    private sealed class Voice
    {
        public required SoundClip Clip;
        public int Position;
    }

    private readonly object      _lock   = new();
    private readonly List<Voice> _voices = new();

    public WaveFormat WaveFormat => SoundboardFormat.Wave;
    public float      Volume     { get; set; } = 1f;

    /// <summary>Starts a clip. Tapping one that is already playing restarts it.</summary>
    public void Play(SoundClip clip)
    {
        lock (_lock)
        {
            _voices.RemoveAll(v => v.Clip.Id == clip.Id);
            _voices.Add(new Voice { Clip = clip });
        }
    }

    public void StopAll()
    {
        lock (_lock) _voices.Clear();
    }

    /// <summary>How far through a clip is, 0–1, or null when it isn't playing.</summary>
    public float? Progress(string clipId)
    {
        lock (_lock)
        {
            var voice = _voices.Find(v => v.Clip.Id == clipId);
            return voice == null ? null : (float)voice.Position / voice.Clip.Samples.Length;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        // Not Array.Clear: NAudio passes its byte[] dressed up as a float[], so Clear would
        // count in bytes, wipe a quarter of the block and leave old audio in the rest.
        for (int i = 0; i < count; i++) buffer[offset + i] = 0f;

        lock (_lock)
        {
            float volume = Volume;
            foreach (var voice in _voices)
            {
                var samples = voice.Clip.Samples;
                int n = Math.Min(count, samples.Length - voice.Position);
                for (int i = 0; i < n; i++)
                    buffer[offset + i] += samples[voice.Position + i] * volume;
                voice.Position += n;
            }
            _voices.RemoveAll(v => v.Position >= v.Clip.Samples.Length);
        }
        return count;
    }
}

/// <summary>
/// Bridges the microphone's capture thread to the cable's playback thread. The two devices
/// run on separate clocks, so the buffer drifts: it is trimmed when it gets long (otherwise
/// the voice delay would creep up over a call) and re-primed after it runs dry.
/// </summary>
internal sealed class MicBuffer : ISampleProvider
{
    private static readonly int Prime = SoundboardFormat.Samples(40);
    private static readonly int Max   = SoundboardFormat.Samples(150);

    private readonly object  _lock = new();
    private readonly float[] _ring = new float[SoundboardFormat.Samples(1000)];
    private int  _start, _count;
    private bool _priming = true;

    public WaveFormat WaveFormat => SoundboardFormat.Wave;

    public void Write(byte[] data, int byteCount)
    {
        var samples = MemoryMarshal.Cast<byte, float>(data.AsSpan(0, byteCount));
        lock (_lock)
        {
            foreach (float s in samples)
            {
                _ring[(_start + _count) % _ring.Length] = s;
                if (_count < _ring.Length) _count++;
                else _start = (_start + 1) % _ring.Length;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (_count > Max + count) Skip(_count - Prime - count);
            if (_priming && _count >= Prime) _priming = false;

            int n = _priming ? 0 : Math.Min(count, _count);
            for (int i = 0; i < n; i++)
                buffer[offset + i] = _ring[(_start + i) % _ring.Length];
            Skip(n);

            if (n < count)
            {
                Array.Clear(buffer, offset + n, count - n);
                _priming = true;
            }
        }
        return count;
    }

    private void Skip(int samples)
    {
        samples -= samples % WaveFormat.Channels; // keep left and right aligned
        _start   = (_start + samples) % _ring.Length;
        _count  -= samples;
    }
}

/// <summary>Voice plus sounds, with peaks rounded off so a loud clip over speech doesn't crackle.</summary>
internal sealed class FeedMixer : ISampleProvider
{
    private const float Knee = 0.8f;

    private readonly MicBuffer _mic;
    private readonly ClipMixer _clips;
    private float[] _micSamples = Array.Empty<float>();
    private float   _peak;

    public FeedMixer(MicBuffer mic, ClipMixer clips) { _mic = mic; _clips = clips; }

    public WaveFormat WaveFormat => SoundboardFormat.Wave;

    public int Read(float[] buffer, int offset, int count)
    {
        if (_micSamples.Length < count) _micSamples = new float[count];
        _mic  .Read(_micSamples, 0, count);
        _clips.Read(buffer, offset, count);
        float peak = 0;
        for (int i = 0; i < count; i++)
        {
            float x = Limit(buffer[offset + i] + _micSamples[i]);
            buffer[offset + i] = x;
            peak = Math.Max(peak, Math.Abs(x));
        }
        if (peak > Volatile.Read(ref _peak)) Volatile.Write(ref _peak, peak);
        return count;
    }

    /// <summary>The loudest level, 0–1, since the last call.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);

    private static float Limit(float x)
    {
        float level = Math.Abs(x);
        if (level <= Knee) return x;
        return Math.Sign(x) * (Knee + (1 - Knee) * MathF.Tanh((level - Knee) / (1 - Knee)));
    }
}
