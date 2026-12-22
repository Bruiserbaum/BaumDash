namespace WinUIAudioMixer.Models;

public sealed class SoundboardConfig
{
    /// <summary>Send the microphone plus any sounds to the virtual cable. Resumes on launch.</summary>
    public bool   FeedOn   { get; set; }
    /// <summary>Also play sounds on the default speakers while the feed is live.</summary>
    public bool   HearIt   { get; set; } = true;
    /// <summary>Sound level, 0–1. Does not affect the microphone.</summary>
    public float  Volume   { get; set; } = 0.8f;
    /// <summary>Device ID of the real microphone. Empty = Windows default.</summary>
    public string MicId    { get; set; } = "";
    /// <summary>Device ID of the virtual cable. Empty = first one found.</summary>
    public string OutputId { get; set; } = "";
    /// <summary>Starter sounds the user removed from the grid.</summary>
    public List<string>      HiddenSounds { get; set; } = new();
    public List<CustomSound> CustomSounds { get; set; } = new();
}

/// <summary>A user-added clip. File is the name of the copy inside the "sounds" folder.</summary>
public sealed record CustomSound(string Name, string File);
