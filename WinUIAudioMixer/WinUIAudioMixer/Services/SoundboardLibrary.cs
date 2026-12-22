using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer.Services;

/// <summary>One tile on the soundboard. File is null for the built-in starter sounds.</summary>
public sealed record SoundEntry(string Id, string Name, string Icon, string? File);

/// <summary>The built-in starter sounds, plus decoding for them and for the user's own files.</summary>
internal static class SoundboardLibrary
{
    public const int MaxSeconds = 60;

    private const float TargetLoudness = 0.16f; // same level create-sounds.py aims for

    /// <summary>User-added clips are copied here so they survive the original being moved.</summary>
    public static readonly string CustomDir = Path.Combine(AppContext.BaseDirectory, "sounds");

    public static readonly SoundEntry[] Starters =
    {
        new("applause",     "Applause",     "👏", null),
        new("slow-clap",    "Slow Clap",    "🙄", null),
        new("air-horn",     "Air Horn",     "📢", null),
        new("rimshot",      "Ba Dum Tss",   "🥁", null),
        new("sad-trombone", "Sad Trombone", "🎺", null),
        new("drum-roll",    "Drum Roll",    "🎬", null),
        new("ta-da",        "Ta-Da!",       "🎉", null),
        new("dun-dun-dun",  "Dun Dun Dun",  "😱", null),
        new("crickets",     "Crickets",     "🦗", null),
        new("correct",      "Correct",      "✔",  null),
        new("buzzer",       "Wrong",        "✖",  null),
        new("boing",        "Boing",        "🐸", null),
    };

    public static IEnumerable<SoundEntry> Entries(SoundboardConfig cfg) =>
        Starters.Where(s => !cfg.HiddenSounds.Contains(s.Id))
                .Concat(cfg.CustomSounds.Select(c => new SoundEntry("custom:" + c.File, c.Name, "🎵", c.File)));

    /// <summary>Copies a file into the sounds folder. Throws if it can't be used as a clip.</summary>
    public static CustomSound Import(string path)
    {
        DecodeFile(path, "import"); // validate before keeping a copy

        Directory.CreateDirectory(CustomDir);
        string name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        string file = name + ext;
        for (int i = 2; File.Exists(Path.Combine(CustomDir, file)); i++)
            file = $"{name} ({i}){ext}";
        File.Copy(path, Path.Combine(CustomDir, file));
        return new CustomSound(name, file);
    }

    public static SoundClip Load(SoundEntry entry)
    {
        if (entry.File != null)
            return DecodeFile(Path.Combine(CustomDir, entry.File), entry.Id);

        using var stream = typeof(SoundboardLibrary).Assembly.GetManifestResourceStream($"Sounds/{entry.Id}.wav")
                           ?? throw new FileNotFoundException($"Missing built-in sound \"{entry.Id}\".");
        using var reader = new WaveFileReader(stream);
        return new SoundClip(entry.Id, Decode(reader.ToSampleProvider()));
    }

    private static SoundClip DecodeFile(string path, string id)
    {
        using var reader  = OpenFile(path);
        var       samples = Decode(reader.ToSampleProvider());
        if (samples.Length == 0) throw new InvalidDataException("That file has no audio in it.");
        MatchLoudness(samples);
        return new SoundClip(id, samples);
    }

    /// <summary>MP3, WAV, M4A, WMA, FLAC: anything Windows itself can play.</summary>
    private static MediaFoundationReader OpenFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The file is missing.");
        try { return new MediaFoundationReader(path); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            throw new InvalidDataException("Windows can't play that file.", ex);
        }
    }

    private static float[] Decode(ISampleProvider source)
    {
        var target = SoundboardFormat.Wave;
        if (source.WaveFormat.Channels == 1)
            source = new MonoToStereoSampleProvider(source);
        else if (source.WaveFormat.Channels > 2)
            source = new MultiplexingSampleProvider(new[] { source }, 2); // front left + right
        if (source.WaveFormat.SampleRate != target.SampleRate)
            source = new WdlResamplingSampleProvider(source, target.SampleRate);

        var samples = new List<float>();
        var chunk   = new float[target.SampleRate * target.Channels];
        for (int read; (read = source.Read(chunk, 0, chunk.Length)) > 0;)
        {
            samples.AddRange(chunk.AsSpan(0, read));
            if (samples.Count > MaxSeconds * chunk.Length)
                throw new InvalidDataException($"Sounds can be up to {MaxSeconds} seconds long.");
        }
        return samples.ToArray();
    }

    /// <summary>
    /// Brings a user's clip in line with the starter sounds, judged by its loudest 400 ms,
    /// so a hot MP3 doesn't blast the call.
    /// </summary>
    private static void MatchLoudness(float[] samples)
    {
        int    window = Math.Min(samples.Length, SoundboardFormat.Samples(400));
        double sum = 0, loudest = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            sum += samples[i] * samples[i];
            if (i >= window) sum -= samples[i - window] * samples[i - window];
            loudest = Math.Max(loudest, sum);
        }
        double rms = Math.Sqrt(loudest / window);
        if (rms < 1e-4) return;
        float gain = (float)Math.Min(TargetLoudness / rms, 8);
        for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
    }
}
