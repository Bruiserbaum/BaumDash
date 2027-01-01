using System.Text.Json.Nodes;

namespace WinUIAudioMixer.Services;

/// <summary>
/// Points Discord's input at the virtual cable while the mic feed is live, and back at the user's
/// own mic when it stops. Discord also undoes this itself if BaumDash disconnects, so closing the
/// dashboard never leaves the user silent in a call. Switching is optional, but Discord's settings
/// are always checked for anything that would keep sounds out of the call.
/// </summary>
public sealed class DiscordMicSwitcher : IDisposable
{
    private sealed record Original(string DeviceId, bool NoiseSuppression);

    private readonly DiscordService    _discord;
    private readonly SoundboardService _soundboard;
    private readonly SemaphoreSlim     _gate = new(1, 1);
    private Original? _original; // set while Discord is switched over

    /// <summary>What to tell the user, and whether it is good news. Null when there is nothing to report.</summary>
    public (string Text, bool Ok)? Status { get; private set; }

    /// <summary>Raised on a background thread.</summary>
    public event Action? StatusChanged;

    public DiscordMicSwitcher(DiscordService discord, SoundboardService soundboard)
    {
        _discord    = discord;
        _soundboard = soundboard;
        _discord.VoiceReady             += ApplyAsync;
        _discord.VoiceSettingsChanged   += ApplyAsync;
        _discord.ConnectionStateChanged += OnConnectionChanged;
        _soundboard.StatusChanged       += ApplyAsync;
    }

    private void OnConnectionChanged(DiscordConnectionState state) => ApplyAsync();

    /// <summary>Brings Discord in line with the settings. Returns immediately.</summary>
    public void ApplyAsync() => _ = Task.Run(async () =>
    {
        await _gate.WaitAsync();
        try     { Status = await ApplyCoreAsync(); }
        catch (Exception ex)
        {
            CrashLogger.Error("Switching Discord's input failed", ex);
            Status = ("Discord couldn't be switched. Set it by hand using the values below.", false);
        }
        finally { _gate.Release(); }
        _soundboard.ReportDiscordProblem(
            _discord.IsVoiceReady && _soundboard.Status.State == FeedState.Live && Status is { Ok: false } s ? s.Text : null);
        StatusChanged?.Invoke();
    });

    private async Task<(string, bool)?> ApplyCoreAsync()
    {
        bool enabled = _soundboard.Config.SwitchDiscord;
        var  feed    = _soundboard.Status;

        if (!_discord.IsVoiceReady)
        {
            _original = null; // Discord has already put the user's own settings back
            return enabled ? ("Waiting for Discord. Connect on the Discord tab first.", false) : null;
        }

        if ((!enabled || feed.State != FeedState.Live) && _original != null)
        {
            await _discord.SetVoiceSettingsAsync(Settings(_original.DeviceId, _original.NoiseSuppression));
            _original = null;
        }

        if (feed.State != FeedState.Live)
        {
            return enabled ? ("Discord switches over when the mic feed is on.", false) : null;
        }

        var current = await _discord.GetVoiceSettingsAsync();
        if (current?["input"] is not { } input)
            return ("Discord didn't answer. Try Reauthorize Discord on the DISCORD tab.", false);

        if (enabled && _original == null)
        {
            var cable = input["available_devices"]?.AsArray().FirstOrDefault(d =>
                (d?["name"]?.GetValue<string>() ?? "").StartsWith(feed.CableMic, StringComparison.OrdinalIgnoreCase));
            if (cable?["id"]?.GetValue<string>() is not { } cableId)
                return ($"Discord can't see {feed.CableMic} yet. Restart Discord, then reconnect.", false);

            string device   = input["device_id"]?.GetValue<string>() ?? "default";
            var    original = new Original(device == cableId ? "default" : device,
                                           current["noise_suppression"]?.GetValue<bool>() ?? true);

            var result = await _discord.SetVoiceSettingsAsync(Settings(cableId, noiseSuppression: false));
            if (result?["input"]?["device_id"]?.GetValue<string>() != cableId)
                return ("Discord refused the change. Set it by hand using the values below.", false);
            _original = original;
            current   = await _discord.GetVoiceSettingsAsync();
            if (current?["input"] is not { } switched)
                return ("Discord didn't answer. Try Reauthorize Discord on the DISCORD tab.", false);
            input = switched;
        }

        string? selected = input["device_id"]?.GetValue<string>();
        string  name     = input["available_devices"]?.AsArray()
                               .FirstOrDefault(d => d?["id"]?.GetValue<string>() == selected)?["name"]?.GetValue<string>() ?? "another input";
        if (!name.StartsWith(feed.CableMic, StringComparison.OrdinalIgnoreCase))
            return ($"Discord is listening to {name}, so sounds won't be heard. Set Input Device to {feed.CableMic}.", false);

        if (current["noise_suppression"]?.GetValue<bool>() == true)
            return ("Discord's noise suppression is filtering out the sounds. Set Input Profile to Studio in Discord.", false);

        // Discord doesn't tell other apps which Input Profile is in use, so this can't be checked
        return ($"Discord is using {feed.CableMic}. If sounds don't come through, set Input Profile to Studio in Discord.", true);
    }

    private static JsonObject Settings(string deviceId, bool noiseSuppression) => new()
    {
        ["input"]             = new JsonObject { ["device_id"] = deviceId },
        ["noise_suppression"] = noiseSuppression,
    };

    public void Dispose()
    {
        _discord.VoiceReady             -= ApplyAsync;
        _discord.VoiceSettingsChanged   -= ApplyAsync;
        _discord.ConnectionStateChanged -= OnConnectionChanged;
        _soundboard.StatusChanged       -= ApplyAsync;
    }
}
