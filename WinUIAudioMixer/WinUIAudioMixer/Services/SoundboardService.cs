using System.Reflection;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using WinUIAudioMixer.Interop;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer.Services;

public enum FeedState { Off, Live, NoCable, Error }

/// <param name="CableMic">The input to pick in Discord, e.g. "CABLE Output". Set while Live.</param>
/// <param name="Problem">Something the user should fix. May accompany Live.</param>
public sealed record FeedStatus(FeedState State, string CableMic = "", string? Problem = null);

/// <summary>
/// Windows has no way to push audio into a real microphone, so the soundboard makes its own:
/// it captures the real mic, mixes sounds in, and plays the result into a virtual audio cable
/// (VB-CABLE). The far end of the cable is an ordinary input that Discord can select.
/// </summary>
public sealed class SoundboardService : IDisposable
{
    private static readonly string ConfigPath =
        Path.Combine(AppContext.BaseDirectory, "soundboard-config.json");

    private const int DeviceLatencyMs = 40;

    private static readonly AudioDeviceService _deviceSvc = new();

    /// <summary>A running mic → cable stream.</summary>
    private sealed class Feed : IDisposable
    {
        public required string    MicId, OutputId;
        public WasapiCapture?     Capture;
        public WasapiOut?         Output;
        public FeedMixer?         Mixer;
        public volatile bool      Failed;

        public void Dispose()
        {
            TryDispose(Capture);
            TryDispose(Output);
        }
    }

    /// <summary>Speaker playback, opened on demand and closed when idle.</summary>
    private sealed class Speakers : IDisposable
    {
        public required string    DeviceId;
        public WasapiOut?         Output;
        public volatile bool      Failed;
        public void Dispose() => TryDispose(Output);
    }

    // _gate serialises opening and closing devices, which can block and so never runs on the UI thread.
    private readonly object                 _gate         = new();
    private readonly System.Threading.Timer _watchdog;
    private readonly ClipMixer              _feedClips    = new();
    private readonly ClipMixer              _speakerClips = new();
    private readonly Dictionary<string, SoundClip> _cache = new();

    private volatile Feed?     _feed;
    private volatile Speakers? _speakers;
    private long               _lastSpeakerUse;
    private bool               _disposed;
    private volatile FeedStatus _status = new(FeedState.Off);

    public SoundboardConfig Config { get; }
    public FeedStatus       Status => _status;

    /// <summary>A Discord setting that keeps sounds out of the call, or null.</summary>
    public string? DiscordProblem { get; private set; }

    /// <summary>Raised on a background thread.</summary>
    public event Action? StatusChanged;

    public SoundboardService()
    {
        Config = LoadConfig();
        _feedClips.Volume = _speakerClips.Volume = Config.Volume;
        // Restarts streams that died (sleep, unplugged mic) even if Windows never told us.
        _watchdog = new System.Threading.Timer(_ => Refresh(), null, 0, 5000);
        // Decode up front so the first tap is instant and never hitches a live call
        Task.Run(() =>
        {
            foreach (var entry in SoundboardLibrary.Entries(Config).ToList())
                try { GetClip(entry); }
                catch (Exception ex) { CrashLogger.Warn($"Soundboard could not load \"{entry.Name}\": {ex.Message}"); }
        });
    }

    // ── Settings ──────────────────────────────────────────────────────────────

    private static SoundboardConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<SoundboardConfig>(File.ReadAllText(ConfigPath)) ?? new();
        }
        catch (Exception ex) { CrashLogger.Error("soundboard-config.json could not be read", ex); }
        return new();
    }

    public void SaveConfig()
    {
        try
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { CrashLogger.Error("soundboard-config.json could not be saved", ex); }
    }

    public void SetVolume(float volume) =>
        _feedClips.Volume = _speakerClips.Volume = Config.Volume = volume;

    // ── Playing sounds ────────────────────────────────────────────────────────

    public async Task PlayAsync(SoundEntry entry)
    {
        var  clip = await Task.Run(() => GetClip(entry));
        bool live = _feed is { Failed: false };
        if (live) _feedClips.Play(clip);

        // With the feed off a tap is a preview, so it always comes out of the speakers.
        if (Config.HearIt || !live)
        {
            _speakerClips.Play(clip);
            await Task.Run(() => { lock (_gate) OpenSpeakers(); });
        }
    }

    private SoundClip GetClip(SoundEntry entry)
    {
        lock (_cache)
            if (_cache.TryGetValue(entry.Id, out var cached)) return cached;
        var clip = SoundboardLibrary.Load(entry);
        lock (_cache) return _cache[entry.Id] = clip;
    }

    public void StopAll()
    {
        _feedClips.StopAll();
        _speakerClips.StopAll();
    }

    public float? Progress(string soundId) =>
        _feedClips.Progress(soundId) ?? _speakerClips.Progress(soundId);

    /// <summary>Loudest level sent to the cable since the last call, 0–1. Null when the feed isn't running.</summary>
    public float? TakeFeedPeak() => _feed is { Failed: false } feed ? feed.Mixer?.TakePeak() : null;

    public void Forget(string soundId)
    {
        lock (_cache) _cache.Remove(soundId);
    }

    // ── Devices ───────────────────────────────────────────────────────────────

    /// <summary>Real microphones and virtual cables, best default first.</summary>
    public static (List<OutputDevice> Mics, List<OutputDevice> Cables) GetDevices()
    {
        return (_deviceSvc.GetInputDevices() .Where(d => !IsCableMic(d.Name)).ToList(),
                _deviceSvc.GetOutputDevices().Where(d => IsCable(d.Name))
                                             .OrderByDescending(d => d.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase))
                                             .ToList());
    }

    /// <summary>
    /// Opens a device for NAudio. NAudio's own MMDeviceEnumerator can't be used: Windows hands out
    /// one shared enumerator per process, .NET ties it to whichever class asked first, and from then
    /// on either NAudio or the rest of BaumDash fails with an InvalidCastException. So the device
    /// comes from BaumDash's enumerator and goes in through MMDevice's non-public constructor.
    /// </summary>
    private static MMDevice OpenDevice(string id)
    {
        var en = (IMMDeviceEnumerator)new Interop.MMDeviceEnumerator();
        try
        {
            en.GetDevice(id, out var device);
            return (MMDevice)Activator.CreateInstance(typeof(MMDevice),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { device }, null)!;
        }
        finally { MarshalHelpers.ReleaseComObject(en); }
    }

    // Only virtual outputs are offered as the feed's target: sending the mic to real
    // speakers would make a feedback loop.
    public static bool IsCable(string name) =>
        Has(name, "VB-Audio") || Has(name, "VoiceMeeter") || Has(name, "Virtual");

    // Looser rules would hide useful virtual mics such as NVIDIA Broadcast.
    public static bool IsCableMic(string name) =>
        Has(name, "VB-Audio") || Has(name, "VoiceMeeter");

    private static bool Has(string name, string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>"CABLE Input (VB-Audio Virtual Cable)" → "CABLE Output", the name Discord shows.</summary>
    public static string FarEnd(string cableName)
    {
        int paren = cableName.IndexOf(" (", StringComparison.Ordinal);
        return (paren > 0 ? cableName[..paren] : cableName).Replace("Input", "Output");
    }

    // ── Keeping streams in line with the settings ─────────────────────────────

    /// <summary>Applies the current settings and device list. Safe to call often; returns immediately.</summary>
    public void ApplyAsync() => _ = Task.Run(Refresh);

    /// <summary>Reopens everything, for after sleep when streams can go silent without failing.</summary>
    public void RestartAsync() => _ = Task.Run(() =>
    {
        lock (_gate)
        {
            CloseFeed();
            CloseSpeakers();
            _speakerClips.StopAll();
        }
        Refresh();
    });

    public void ReportDiscordProblem(string? problem)
    {
        if (problem == DiscordProblem) return;
        DiscordProblem = problem;
        StatusChanged?.Invoke();
    }

    private void Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return;

            var status = _status;
            try   { status = RefreshFeed(); }
            catch (Exception ex)
            {
                CloseFeed();
                status = new FeedStatus(FeedState.Error, Problem: Describe(ex));
                if (status != _status) CrashLogger.Error("Soundboard feed could not start", ex);
            }

            if (_speakers is { } s && (s.Failed || Environment.TickCount64 - _lastSpeakerUse > (SoundboardLibrary.MaxSeconds + 5) * 1000L))
            {
                CloseSpeakers();
                _speakerClips.StopAll();
            }

            if (status == _status) return;
            _status = status;
        }
        StatusChanged?.Invoke();
    }

    private FeedStatus RefreshFeed()
    {
        if (!Config.FeedOn)
        {
            CloseFeed();
            return new FeedStatus(FeedState.Off);
        }

        var (mics, cables) = GetDevices();
        var cable = cables.FirstOrDefault();
        if (cable == null)
        {
            CloseFeed();
            return new FeedStatus(FeedState.NoCable);
        }
        // The mic chosen in the Audio Devices panel, which is the Windows default
        var mic = mics.Find(d => d.IsDefault) ?? mics.FirstOrDefault();

        if (_feed is not { Failed: false } running || running.OutputId != cable.Id || running.MicId != (mic?.Id ?? ""))
        {
            CloseFeed();
            _feed = OpenFeed(mic?.Id ?? "", cable.Id);
            CrashLogger.Info($"Soundboard feed live: {mic?.Name ?? "(no mic)"} -> {cable.Name}");
        }

        return new FeedStatus(FeedState.Live, FarEnd(cable.Name),
            mic == null      ? "No microphone found, so only sounds are being sent." :
            !mic.IsDefault   ? "Windows is using the cable as your microphone. Pick your real one in Setup." :
            cable.IsDefault  ? "Windows is playing all PC audio into the cable. Pick your real speakers in Setup." :
            null);
    }

    private Feed OpenFeed(string micId, string outputId)
    {
        var feed = new Feed { MicId = micId, OutputId = outputId };
        try
        {
            var mic = new MicBuffer();
            if (micId != "")
            {
                feed.Capture = new WasapiCapture(OpenDevice(micId), true, DeviceLatencyMs)
                {
                    WaveFormat = SoundboardFormat.Wave,
                };
                feed.Capture.DataAvailable    += (_, e) => mic.Write(e.Buffer, e.BytesRecorded);
                feed.Capture.RecordingStopped += (_, _) => feed.Failed = true;
            }

            _feedClips.StopAll();
            feed.Output = new WasapiOut(OpenDevice(outputId), AudioClientShareMode.Shared, true, DeviceLatencyMs);
            feed.Output.PlaybackStopped += (_, _) => feed.Failed = true;
            feed.Mixer = new FeedMixer(mic, _feedClips);
            feed.Output.Init(feed.Mixer.ToWaveProvider());

            feed.Capture?.StartRecording();
            feed.Output.Play();
            return feed;
        }
        catch
        {
            feed.Dispose();
            throw;
        }
    }

    private void OpenSpeakers()
    {
        if (_disposed) return;
        _lastSpeakerUse = Environment.TickCount64;

        string? id = _deviceSvc.GetDefaultDeviceId(EDataFlow.Render, ERole.Multimedia);
        if (_speakers is { Failed: false } open && open.DeviceId == id) return;

        CloseSpeakers();
        // If the cable is also the default output, playing there would send every sound twice.
        if (id == null || id == _feed?.OutputId)
        {
            _speakerClips.StopAll();
            return;
        }

        var speakers = new Speakers { DeviceId = id };
        try
        {
            speakers.Output = new WasapiOut(OpenDevice(id), AudioClientShareMode.Shared, true, 60);
            speakers.Output.PlaybackStopped += (_, _) => speakers.Failed = true;
            speakers.Output.Init(_speakerClips.ToWaveProvider());
            speakers.Output.Play();
            _speakers = speakers;
        }
        catch
        {
            speakers.Dispose();
            _speakerClips.StopAll();
            throw;
        }
    }

    private void CloseFeed()
    {
        _feed?.Dispose();
        _feed = null;
        _feedClips.StopAll();
    }

    private void CloseSpeakers()
    {
        _speakers?.Dispose();
        _speakers = null;
    }

    private static string Describe(Exception ex) => ex.HResult switch
    {
        unchecked((int)0x80070005) => "Windows is blocking the microphone. Allow desktop apps under Settings, Privacy, Microphone.",
        unchecked((int)0x8889000A) => "Another app has exclusive use of the microphone or cable.",
        _ => $"The microphone or cable didn't respond. Trying again every few seconds. (0x{ex.HResult:X8})",
    };

    private static void TryDispose(IDisposable? stream)
    {
        // Closing a stream whose device has vanished can throw; there is nothing left to clean up.
        try { stream?.Dispose(); }
        catch (Exception ex) { CrashLogger.Warn($"Soundboard stream close: {ex.Message}"); }
    }

    public void Dispose()
    {
        _watchdog.Dispose();
        lock (_gate)
        {
            _disposed = true;
            CloseFeed();
            CloseSpeakers();
        }
    }
}
