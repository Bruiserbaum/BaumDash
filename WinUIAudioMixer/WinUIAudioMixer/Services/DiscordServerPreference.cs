using System.Text.Json;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer.Services;

/// <summary>The Discord server the user chose to show. An empty Id means automatic.</summary>
public sealed record DiscordServerPreference(string Id, string Name)
{
    public static readonly DiscordServerPreference Automatic = new("", "");

    public bool IsAutomatic => string.IsNullOrEmpty(Id);

    /// <summary>
    /// Reads the choice from general-config.json. If none was ever saved, falls back to
    /// discord-server-id.txt, the hand-edited message filter used by earlier versions.
    /// </summary>
    public static DiscordServerPreference Load() => Load(AppContext.BaseDirectory);

    public static DiscordServerPreference Load(string dir)
    {
        try
        {
            var path = Path.Combine(dir, "general-config.json");
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<GeneralConfig>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg?.DiscordServerId != null)
                    return new(cfg.DiscordServerId.Trim(), cfg.DiscordServerName ?? "");
            }
        }
        catch { }

        try
        {
            var legacy = Path.Combine(dir, "discord-server-id.txt");
            if (File.Exists(legacy))
                return new(File.ReadAllText(legacy).Trim(), "");
        }
        catch { }

        return Automatic;
    }
}
