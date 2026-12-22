namespace WinUIAudioMixer.Services;

/// <summary>
/// Decides when someone has finished talking, from the loudness of 16-bit mono PCM.
/// The threshold follows the quietest recent audio, so it adapts to background noise.
/// </summary>
public sealed class SpeechEndpointer
{
    private const double MinThreshold    = 250;   // RMS, out of 32768
    private const double MaxThreshold    = 1500;
    private const double NoiseMultiplier = 3;

    private static readonly TimeSpan NoiseWindow    = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinSpeech      = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan EndSilence     = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan NoSpeechLimit  = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RecordingLimit = TimeSpan.FromSeconds(60);

    private readonly int _sampleRate;
    private readonly Queue<(TimeSpan At, double Rms)> _recent = new();
    private TimeSpan _elapsed, _speech, _silence;

    public SpeechEndpointer(int sampleRate) => _sampleRate = sampleRate;

    public bool HeardSpeech => _speech >= MinSpeech;

    /// <summary>Adds a block of audio. Returns true once recording should stop.</summary>
    public bool Add(ReadOnlySpan<byte> pcm)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        if (samples.IsEmpty) return false;

        double sum = 0;
        foreach (var s in samples) sum += (double)s * s;
        var rms      = Math.Sqrt(sum / samples.Length);
        var duration = TimeSpan.FromSeconds((double)samples.Length / _sampleRate);

        _elapsed += duration;
        _recent.Enqueue((_elapsed, rms));
        while (_elapsed - _recent.Peek().At > NoiseWindow) _recent.Dequeue();

        var threshold = Math.Clamp(_recent.Min(r => r.Rms) * NoiseMultiplier, MinThreshold, MaxThreshold);
        if (rms > threshold)
        {
            _speech += duration;
            _silence = TimeSpan.Zero;
        }
        else
        {
            _silence += duration;
        }

        return _elapsed >= RecordingLimit
            || (HeardSpeech ? _silence >= EndSilence : _elapsed >= NoSpeechLimit);
    }
}
