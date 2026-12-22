using System.Diagnostics;
using WinUIAudioMixer.Models;
using WinUIAudioMixer.Services;

namespace WinUIAudioMixer.Controls;

/// <summary>
/// Settings → AUDIO FUN: walks through connecting the soundboard to Discord. Each step checks
/// itself and shows a tick once it is right. Changes take effect at once, without Save.
/// </summary>
internal sealed class SoundboardSetupPanel : UserControl
{
    private const string CableUrl = "https://vb-audio.com/Cable/";
    private const int    X = 16, W = 688, TextX = 54, ButtonW = 170;

    private readonly SoundboardService  _svc;
    private readonly DiscordMicSwitcher _discordMic;
    private readonly AudioDeviceService _deviceSvc = new();

    private readonly Step         _micStep, _cableStep, _speakerStep, _feedStep, _discordStep;
    private readonly DevicePicker _micPicker, _speakerPicker;
    private readonly Button       _cableButton, _feedButton, _discordButton;
    private readonly Label        _discordValues;
    private readonly LevelMeter   _meter;

    private readonly System.Windows.Forms.Timer _deviceTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer _meterTimer  = new() { Interval = 60 };
    private bool _checking;

    public SoundboardSetupPanel(SoundboardService svc, DiscordMicSwitcher discordMic)
    {
        _svc        = svc;
        _discordMic = discordMic;
        BackColor   = AppTheme.BgDeep;

        AddLabel("Play sounds into your mic on Discord. Steps BaumDash can check get a tick when they're right. Changes apply straight away.",
                 X, 8, W, 18, AppTheme.FontSmall, AppTheme.TextMuted);

        _micStep   = AddStep(1, "Pick your microphone", 34);
        _micPicker = new DevicePicker("No microphone found") { Bounds = new Rectangle(TextX, 76, W + X - TextX, 30) };
        _micPicker.Picked += SetDefault;

        _speakerStep   = AddStep(2, "Pick your speakers or headphones", 118);
        _speakerPicker = new DevicePicker("No speakers found") { Bounds = new Rectangle(TextX, 160, W + X - TextX, 30) };
        _speakerPicker.Picked += SetDefault;

        _cableStep   = AddStep(3, "Install the virtual cable (VB-CABLE, free)", 202, detailHeight: 50, button: true);
        _cableButton = AddButton("DOWNLOAD", 206);
        _cableButton.BackColor = AppTheme.Accent;
        _cableButton.Click += (_, _) => OpenUrl(CableUrl);

        _feedStep   = AddStep(4, "Turn on the mic feed", 284, button: true);
        _feedButton = AddButton("", 288);
        _feedButton.Click += (_, _) =>
        {
            _svc.Config.FeedOn = !_svc.Config.FeedOn;
            Apply();
        };

        _discordStep   = AddStep(5, "Set up Discord", 338, detailHeight: 34, button: true);
        _discordButton = AddButton("", 342);
        _discordButton.Click += (_, _) =>
        {
            _svc.Config.SwitchDiscord = !_svc.Config.SwitchDiscord;
            Apply();
            _discordMic.ApplyAsync();
        };
        _discordValues = AddLabel("", TextX, 396, W + X - TextX, 76, AppTheme.FontLabel, AppTheme.TextPrimary);
        _discordValues.BackColor = AppTheme.BgCard;
        _discordValues.Padding   = new Padding(10, 0, 10, 0);
        _discordValues.TextAlign = ContentAlignment.MiddleLeft;

        AddLabel("What Discord hears. Talk, or play a test sound, and the bar should move.",
                 TextX, 486, W + X - TextX - ButtonW - 12, 18, AppTheme.FontSmall, AppTheme.TextSecondary);
        _meter = new LevelMeter { Bounds = new Rectangle(TextX, 508, W + X - TextX - ButtonW - 12, 12) };
        var testButton = AddButton("PLAY TEST SOUND", 486);
        testButton.Click += async (_, _) =>
        {
            try { await _svc.PlayAsync(SoundboardLibrary.Starters.First(s => s.Id == "correct")); }
            catch (Exception ex) { CrashLogger.Error("Soundboard test sound failed", ex); }
        };

        Controls.AddRange(new Control[] { _micPicker, _speakerPicker, _meter });

        _deviceTimer.Tick        += (_, _) => CheckDevices();
        _meterTimer .Tick        += (_, _) => _meter.Level = _svc.TakeFeedPeak() ?? 0;
        _svc.StatusChanged        += OnStatusChanged;
        _discordMic.StatusChanged += OnStatusChanged;
        VisibleChanged += (_, _) =>
        {
            _deviceTimer.Enabled = _meterTimer.Enabled = Visible;
            if (Visible) CheckDevices();
        };

        ShowFeedAndDiscord();
    }

    // ── Checks ────────────────────────────────────────────────────────────────

    private async void CheckDevices()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var (mics, speakers) = await Task.Run(() => (_deviceSvc.GetInputDevices(), _deviceSvc.GetOutputDevices()));
            if (IsDisposed) return;

            var mic = mics.FirstOrDefault(d => d.IsDefault);
            _micStep.Set(mic != null && !SoundboardService.IsCableMic(mic.Name),
                mic == null                               ? "Plug in a microphone."
                : SoundboardService.IsCableMic(mic.Name)  ? "This is the virtual cable. Use the arrows to pick your real microphone."
                : "The same one as in the Audio Devices panel. Changing it here changes it there too.");
            _micPicker.SetDevices(mics.Where(d => d.IsDefault || !SoundboardService.IsCableMic(d.Name)));

            // Other virtual outputs (SteelSeries Sonar, for example) are fine to listen through
            var speaker = speakers.FirstOrDefault(d => d.IsDefault);
            _speakerStep.Set(speaker != null && !SoundboardService.IsCableMic(speaker.Name),
                speaker == null                              ? "No speakers or headphones found."
                : SoundboardService.IsCableMic(speaker.Name) ? "This is the virtual cable, so everything on your PC would play into Discord. Pick your real ones."
                : "Where you hear everything. Installing the cable can change this, so check it again after step 3.");
            _speakerPicker.SetDevices(speakers.Where(d => d.IsDefault || !SoundboardService.IsCableMic(d.Name)));

            var cable = speakers.Where(d => SoundboardService.IsCable(d.Name))
                                .OrderByDescending(d => d.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase))
                                .FirstOrDefault();
            _cableStep.Set(cable != null, cable != null
                ? $"Installed: {cable.Name}"
                : "Download and unzip it, then right-click VBCABLE_Setup_x64 and choose Run as administrator. " +
                  "Restart the PC afterwards and come back here.");
            _cableButton.Visible = cable == null;

            _discordValues.Text =
                $"Input Device:  {(cable == null ? "CABLE Output (after step 3)" : SoundboardService.FarEnd(cable.Name))}\n" +
                $"Output Device:  {speaker?.Name ?? "your speakers or headphones"}\n" +
                "Noise Suppression:  None (otherwise Discord removes applause as background noise)";
        }
        catch (Exception ex) { CrashLogger.Error("Soundboard setup check failed", ex); }
        finally { _checking = false; }
    }

    private void ShowFeedAndDiscord()
    {
        var  cfg    = _svc.Config;
        var  status = _svc.Status;
        bool live   = cfg.FeedOn && status.State == FeedState.Live;

        _feedStep.Set(live && status.Problem == null,
            !cfg.FeedOn                         ? "Sends your voice and the sounds to the cable. It turns itself on again next time."
            : status.Problem                    ?? (live ? "On. Your voice and the sounds are going to the cable."
            : status.State == FeedState.NoCable ? "Waiting for the cable from step 3."
            : "Starting…"));
        SetToggle(_feedButton, cfg.FeedOn, "MIC FEED ON", "TURN ON");

        var discord = _discordMic.Status;
        _discordStep.Set(cfg.SwitchDiscord && discord is { Ok: true },
            cfg.SwitchDiscord
                ? discord?.Text ?? "Switching…"
                : "BaumDash can switch Discord over whenever the mic feed is on, and back when it's off. " +
                  "Or set these yourself in Discord under Voice & Video:");
        SetToggle(_discordButton, cfg.SwitchDiscord, "AUTOMATIC: ON", "DO IT FOR ME");
    }

    private void Apply()
    {
        _svc.SaveConfig();
        _svc.ApplyAsync();
        ShowFeedAndDiscord();
    }

    private void SetDefault(string deviceId)
    {
        try { _deviceSvc.SetDefaultDevice(deviceId); }
        catch (Exception ex) { CrashLogger.Error("Default device could not be changed", ex); }
        _svc.ApplyAsync();
        CheckDevices();
    }

    private void OnStatusChanged()
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(ShowFeedAndDiscord); }
        catch (InvalidOperationException) { /* closing */ }
    }

    // ── Building blocks ───────────────────────────────────────────────────────

    /// <summary>A numbered badge that turns into a tick, a title and a line of guidance.</summary>
    private sealed class Step
    {
        public required int   Number;
        public required Label Badge, Detail;

        public void Set(bool done, string detail)
        {
            Badge.Text      = done ? "✓" : Number.ToString();
            Badge.BackColor = done ? Color.FromArgb(40, 140, 80) : AppTheme.BgCard;
            Badge.ForeColor = done ? Color.White : AppTheme.TextPrimary;
            Detail.Text     = detail;
        }
    }

    private Step AddStep(int number, string title, int y, int detailHeight = 18, bool button = false)
    {
        int width = W + X - TextX - (button ? ButtonW + 12 : 0);
        var badge = AddLabel(number.ToString(), X, y + 2, 28, 28, AppTheme.FontMedia, AppTheme.TextPrimary);
        badge.TextAlign = ContentAlignment.MiddleCenter;
        badge.BackColor = AppTheme.BgCard;
        AddLabel(title, TextX, y, width, 20, AppTheme.FontMedia, AppTheme.TextPrimary);
        return new Step
        {
            Number = number,
            Badge  = badge,
            Detail = AddLabel("Checking…", TextX, y + 21, width, detailHeight, AppTheme.FontSmall, AppTheme.TextSecondary),
        };
    }

    private Label AddLabel(string text, int x, int y, int w, int h, Font font, Color color)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color, BackColor = Color.Transparent, UseMnemonic = false };
        label.SetBounds(x, y, w, h);
        Controls.Add(label);
        return label;
    }

    private Button AddButton(string text, int y)
    {
        var button = SoundboardPanel.MakeButton(text, AppTheme.BgCard);
        button.Font = AppTheme.FontButton;
        button.SetBounds(X + W - ButtonW, y, ButtonW, 34);
        Controls.Add(button);
        return button;
    }

    private static void SetToggle(Button button, bool on, string onText, string offText)
    {
        SoundboardPanel.SetToggle(button, on, onText, offText);
        button.ForeColor = on ? Color.White : AppTheme.TextPrimary; // the usual grey reads as disabled here
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _svc.StatusChanged        -= OnStatusChanged;
            _discordMic.StatusChanged -= OnStatusChanged;
            _deviceTimer.Dispose();
            _meterTimer .Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>"◀ device name ▶" showing the Windows default, matching the pickers in the Audio Devices panel.</summary>
internal sealed class DevicePicker : Panel
{
    private readonly Label  _name;
    private readonly Button _prev, _next;
    private readonly string _emptyText;
    private List<OutputDevice> _devices = new();
    private int _index;

    public event Action<string>? Picked;

    public DevicePicker(string emptyText)
    {
        _emptyText = emptyText;
        BackColor  = Color.Transparent;
        _name = new Label
        {
            Text         = "…",
            Font         = AppTheme.FontLabel,
            ForeColor    = AppTheme.TextPrimary,
            BackColor    = Color.Transparent,
            AutoEllipsis = true,
            TextAlign    = ContentAlignment.MiddleCenter,
        };
        _prev = SoundboardPanel.MakeButton("◀", AppTheme.BgCard);
        _next = SoundboardPanel.MakeButton("▶", AppTheme.BgCard);
        _prev.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(+1);

        Controls.AddRange(new Control[] { _prev, _name, _next });
        Resize += (_, _) =>
        {
            _prev.SetBounds(0, 0, 40, Height);
            _name.SetBounds(44, 0, Math.Max(1, Width - 88), Height);
            _next.SetBounds(Width - 40, 0, 40, Height);
        };
    }

    public void SetDevices(IEnumerable<OutputDevice> devices)
    {
        // Sorted by name because the services list the default first, which would reshuffle on every step
        _devices = devices.OrderBy(d => d.Name).ThenBy(d => d.Id).ToList();
        _index   = Math.Max(0, _devices.FindIndex(d => d.IsDefault));
        ShowDevice();
    }

    private void Step(int delta)
    {
        _index = (_index + delta + _devices.Count) % _devices.Count;
        ShowDevice();
        Picked?.Invoke(_devices[_index].Id);
    }

    private void ShowDevice()
    {
        _name.Text    = _devices.Count == 0 ? _emptyText : _devices[_index].Name;
        _prev.Enabled = _next.Enabled = _devices.Count > 1;
    }
}

/// <summary>Horizontal bar that jumps to the current level and falls back smoothly.</summary>
internal sealed class LevelMeter : Control
{
    private float _shown;

    public LevelMeter() =>
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

    /// <summary>Linear peak, 0–1. Displayed over a 50 dB range so normal speech fills most of the bar.</summary>
    public float Level
    {
        set
        {
            float level = value <= 0 ? 0 : Math.Clamp(1 + 20 * MathF.Log10(value) / 50, 0, 1);
            float next  = Math.Max(level, _shown - 0.04f);
            if (next < 0.005f) next = 0;
            if (next == _shown) return;
            _shown = next;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var back = new SolidBrush(AppTheme.BgCard);
        using var fill = new SolidBrush(AppTheme.Success);
        e.Graphics.FillRectangle(back, ClientRectangle);
        e.Graphics.FillRectangle(fill, 0, 0, Width * _shown, Height);
    }
}
