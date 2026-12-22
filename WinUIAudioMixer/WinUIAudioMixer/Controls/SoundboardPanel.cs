using System.Diagnostics;
using System.Drawing.Drawing2D;
using WinUIAudioMixer.Models;
using WinUIAudioMixer.Services;

namespace WinUIAudioMixer.Controls;

/// <summary>
/// "Audio Fun" tab – tap a tile to play a reaction sound into the mic feed.
/// </summary>
public sealed class SoundboardPanel : UserControl
{
    private const string CableUrl = "https://vb-audio.com/Cable/";

    private readonly SoundboardService _svc;

    private readonly Label           _statusLabel;
    private readonly Button          _feedButton;
    private readonly Button          _stopButton;
    private readonly Button          _hearButton;
    private readonly Button          _cableButton;
    private readonly DarkSlider      _volumeSlider;
    private readonly DeviceRow       _micRow;
    private readonly DeviceRow       _cableRow;
    private readonly FlowLayoutPanel _grid;
    private readonly ToolTip         _tips = new();

    // Moves the progress fill on tiles while something is playing
    private readonly System.Windows.Forms.Timer _progressTimer = new() { Interval = 60 };
    // A failed tap or import shows here until the next status change
    private string? _notice;

    public SoundboardPanel(SoundboardService svc)
    {
        _svc = svc;
        BackColor = AppTheme.BgPanel;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.UserPaint             |
                 ControlStyles.ResizeRedraw, true);

        _statusLabel = new Label
        {
            Font         = AppTheme.FontMediaSub,
            BackColor    = Color.Transparent,
            AutoEllipsis = true,
            TextAlign    = ContentAlignment.MiddleLeft,
        };

        _feedButton = MakeButton("", AppTheme.BgCard);
        _feedButton.Click += (_, _) =>
        {
            _svc.Config.FeedOn = !_svc.Config.FeedOn;
            _notice = null;
            Apply();
        };

        _stopButton = MakeButton("■  STOP", AppTheme.BgCard);
        _stopButton.Click += (_, _) => _svc.StopAll();

        _hearButton = MakeButton("", AppTheme.BgCard);
        _hearButton.Click += (_, _) =>
        {
            _svc.Config.HearIt = !_svc.Config.HearIt;
            Apply();
        };
        _tips.SetToolTip(_hearButton, "Play sounds on your own speakers too while the mic feed is on");

        _cableButton = MakeButton("GET VB-CABLE", AppTheme.Accent);
        _cableButton.Click += (_, _) => OpenUrl(CableUrl);

        _volumeSlider = new DarkSlider { Value = _svc.Config.Volume };
        _volumeSlider.ValueChanged += (_, _) => _svc.SetVolume(_volumeSlider.Value);
        _volumeSlider.MouseUp      += (_, _) => _svc.SaveConfig();

        _micRow   = new DeviceRow("Your mic", "No microphone found");
        _cableRow = new DeviceRow("Send to",  "No virtual cable found");
        _micRow  .Picked += id => { _svc.Config.MicId    = id; Apply(); };
        _cableRow.Picked += id => { _svc.Config.OutputId = id; Apply(); };

        _grid = new FlowLayoutPanel { BackColor = Color.Transparent, AutoScroll = true, WrapContents = true };
        AppTheme.ApplyDarkScrollBar(_grid);

        Controls.AddRange(new Control[]
        {
            _statusLabel, _feedButton, _stopButton, _hearButton, _cableButton,
            _volumeSlider, _micRow, _cableRow, _grid,
        });

        _progressTimer.Tick += (_, _) => UpdateProgress();
        _svc.StatusChanged  += OnStatusChanged;
        Resize              += (_, _) => LayoutAll();
        VisibleChanged      += (_, _) => { if (Visible) RefreshDevices(); };

        RebuildGrid();
        ShowStatus();
        LayoutAll();
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    private void LayoutAll()
    {
        const int x = 12, gap = 8;
        int w = Math.Max(1, ClientSize.Width - x * 2);

        _statusLabel .SetBounds(x, 42, w, 24);
        _feedButton  .SetBounds(x, 70, 180, 44);
        _stopButton  .SetBounds(x + 180 + gap, 70, 110, 44);
        _hearButton  .SetBounds(x + 290 + gap * 2, 70, 150, 44);
        _cableButton .SetBounds(x + 440 + gap * 3, 70, 150, 44);
        _volumeSlider.SetBounds(x + 74, 122, Math.Max(1, w - 74), 30);
        _micRow      .SetBounds(x, 156, w, 34);
        _cableRow    .SetBounds(x, 194, w, 34);
        _grid        .SetBounds(x - 4, 238, w + 8, Math.Max(1, ClientSize.Height - 244));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var muted = new SolidBrush(AppTheme.TextMuted);
        using var sub   = new SolidBrush(AppTheme.TextSecondary);
        using var pen   = new Pen(AppTheme.Border);
        g.DrawString("AUDIO FUN", AppTheme.FontSectionHeader, muted, 12, 14);
        g.DrawLine(pen, 12, 36, ClientSize.Width - 12, 36);
        g.DrawString("Volume", AppTheme.FontLabel, sub, 12, 128);
    }

    // ── Status and devices ────────────────────────────────────────────────────

    private void Apply()
    {
        _svc.SaveConfig();
        _svc.ApplyAsync();
        ShowStatus();
    }

    private void OnStatusChanged()
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                _notice = null;
                ShowStatus();
                if (Visible) RefreshDevices();
            });
        }
        catch (InvalidOperationException) { /* closing */ }
    }

    private void ShowStatus()
    {
        var status = _svc.Status;
        // The service catches up a moment after a tap, so "off" follows the button straight away
        var state = _svc.Config.FeedOn ? status.State : FeedState.Off;

        (string text, Color color) = state switch
        {
            FeedState.Live when status.Problem != null => (status.Problem, AppTheme.Warning),
            FeedState.Live    => ($"Live. In Discord, set Input Device to {status.CableMic}.", AppTheme.Success),
            FeedState.NoCable => ("Install VB-CABLE (free) and restart the PC to send sounds to Discord.", AppTheme.Warning),
            FeedState.Error   => (status.Problem ?? "The mic feed could not start.", AppTheme.Danger),
            _ when _svc.Config.FeedOn => ("Starting…", AppTheme.TextSecondary),
            _                 => ("Mic feed is off. Sounds only play on your speakers.", AppTheme.TextSecondary),
        };
        if (_notice != null) (text, color) = (_notice, AppTheme.Danger);

        _statusLabel.Text      = text;
        _statusLabel.ForeColor = color;
        _tips.SetToolTip(_statusLabel, text);

        SetToggle(_feedButton, _svc.Config.FeedOn, "MIC FEED ON", "MIC FEED OFF");
        SetToggle(_hearButton, _svc.Config.HearIt, "HEAR IT: ON", "HEAR IT: OFF");
        _cableButton.Visible = state == FeedState.NoCable;
    }

    private static void SetToggle(Button button, bool on, string onText, string offText)
    {
        button.Text      = on ? onText : offText;
        button.BackColor = on ? AppTheme.Accent : AppTheme.BgCard;
        button.ForeColor = on ? Color.White     : AppTheme.TextMuted;
        button.FlatAppearance.MouseOverBackColor = on ? AppTheme.AccentHover : AppTheme.BgPanel;
    }

    private async void RefreshDevices()
    {
        try
        {
            var (mics, cables) = await Task.Run(SoundboardService.GetDevices);
            if (IsDisposed) return;
            _micRow  .SetDevices(mics,   _svc.Config.MicId);
            _cableRow.SetDevices(cables, _svc.Config.OutputId);
        }
        catch (Exception ex) { CrashLogger.Error("Soundboard device list failed", ex); }
    }

    // ── Tiles ─────────────────────────────────────────────────────────────────

    private void RebuildGrid()
    {
        _grid.SuspendLayout();
        foreach (var old in _grid.Controls.Cast<Control>().ToList()) old.Dispose();
        _grid.Controls.Clear();

        foreach (var entry in SoundboardLibrary.Entries(_svc.Config))
        {
            var tile = new SoundTile(entry.Id, entry.Icon, entry.Name);
            tile.Click += (_, _) => Play(entry);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Remove", null, (_, _) => BeginInvoke(() => Remove(entry)));
            tile.ContextMenuStrip = menu;
            _grid.Controls.Add(tile);
        }

        var add = new SoundTile("", "+", "Add sound");
        add.Click += (_, _) => AddSounds();
        if (_svc.Config.HiddenSounds.Count > 0)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Restore starter sounds", null, (_, _) => BeginInvoke(() =>
            {
                _svc.Config.HiddenSounds.Clear();
                _svc.SaveConfig();
                RebuildGrid();
            }));
            add.ContextMenuStrip = menu;
        }
        _grid.Controls.Add(add);
        _grid.ResumeLayout(true);
    }

    private async void Play(SoundEntry entry)
    {
        try
        {
            _progressTimer.Start();
            await _svc.PlayAsync(entry);
        }
        catch (Exception ex)
        {
            CrashLogger.Error($"Soundboard could not play \"{entry.Name}\"", ex);
            Notify($"Couldn't play {entry.Name}: {ex.Message}");
        }
    }

    private void UpdateProgress()
    {
        bool any = false;
        foreach (var tile in _grid.Controls.OfType<SoundTile>())
        {
            tile.Progress = _svc.Progress(tile.SoundId);
            any |= tile.Progress != null;
        }
        if (!any) _progressTimer.Stop();
    }

    private async void AddSounds()
    {
        using var dlg = new OpenFileDialog
        {
            Title       = "Add sounds",
            Filter      = "Audio files|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.flac|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;

        string? problem = null;
        foreach (var path in dlg.FileNames)
        {
            try { _svc.Config.CustomSounds.Add(await Task.Run(() => SoundboardLibrary.Import(path))); }
            catch (Exception ex)
            {
                CrashLogger.Error("Soundboard import failed", ex);
                problem = $"Couldn't add {Path.GetFileName(path)}: {ex.Message}";
            }
        }
        _svc.SaveConfig();
        if (IsDisposed) return;
        RebuildGrid();
        Notify(problem);
    }

    private void Remove(SoundEntry entry)
    {
        if (entry.File == null)
        {
            _svc.Config.HiddenSounds.Add(entry.Id);
        }
        else
        {
            _svc.Config.CustomSounds.RemoveAll(c => c.File == entry.File);
            _svc.Forget(entry.Id);
            // Only ever deletes BaumDash's own copy, never the file the user picked
            try { File.Delete(Path.Combine(SoundboardLibrary.CustomDir, entry.File)); }
            catch (Exception ex) { CrashLogger.Warn($"Soundboard copy not deleted: {ex.Message}"); }
        }
        _svc.SaveConfig();
        RebuildGrid();
    }

    private void Notify(string? message)
    {
        if (IsDisposed) return;
        _notice = message;
        ShowStatus();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    internal static Button MakeButton(string text, Color bg) => new()
    {
        Text      = text,
        Font      = AppTheme.FontMedia,
        BackColor = bg,
        ForeColor = bg == AppTheme.Accent ? Color.White : AppTheme.TextPrimary,
        FlatStyle = FlatStyle.Flat,
        Cursor    = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 },
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _svc.StatusChanged -= OnStatusChanged;
            _progressTimer.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}

// ── Device picker row ─────────────────────────────────────────────────────────

/// <summary>"Label ◀ device name ▶", matching the pickers in the Audio Devices panel.</summary>
internal sealed class DeviceRow : Panel
{
    private readonly Label  _caption, _name;
    private readonly Button _prev, _next;
    private readonly string _emptyText;
    private List<OutputDevice> _devices = new();
    private int _index;

    public event Action<string>? Picked;

    public DeviceRow(string caption, string emptyText)
    {
        _emptyText = emptyText;
        BackColor  = Color.Transparent;

        _caption = MakeLabel(caption, AppTheme.TextSecondary, ContentAlignment.MiddleLeft);
        _name    = MakeLabel("…",     AppTheme.TextPrimary,   ContentAlignment.MiddleCenter);
        _prev    = SoundboardPanel.MakeButton("◀", AppTheme.BgCard);
        _next    = SoundboardPanel.MakeButton("▶", AppTheme.BgCard);
        _prev.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(+1);

        Controls.AddRange(new Control[] { _caption, _prev, _name, _next });
        Resize += (_, _) =>
        {
            _caption.SetBounds(0, 0, 70, Height);
            _prev   .SetBounds(74, 0, 40, Height);
            _name   .SetBounds(118, 0, Math.Max(1, Width - 162), Height);
            _next   .SetBounds(Width - 40, 0, 40, Height);
        };
    }

    public void SetDevices(List<OutputDevice> devices, string selectedId)
    {
        _devices = devices;
        _index   = devices.FindIndex(d => d.Id == selectedId);
        if (_index < 0) _index = Math.Max(0, devices.FindIndex(d => d.IsDefault));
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

    private static Label MakeLabel(string text, Color fg, ContentAlignment align) => new()
    {
        Text         = text,
        Font         = AppTheme.FontLabel,
        ForeColor    = fg,
        BackColor    = Color.Transparent,
        AutoEllipsis = true,
        TextAlign    = align,
    };
}

// ── Sound tile ────────────────────────────────────────────────────────────────

/// <summary>Finger-sized button that fills from left to right while its sound plays.</summary>
file sealed class SoundTile : Control
{
    private static readonly Font IconFont = new("Segoe UI Emoji", 22f);

    private readonly string _icon, _name;
    private bool   _hover;
    private float? _progress;

    public string SoundId { get; }

    public float? Progress
    {
        get => _progress;
        set
        {
            if (_progress == value) return;
            _progress = value;
            Invalidate();
        }
    }

    public SoundTile(string soundId, string icon, string name)
    {
        SoundId   = soundId;
        _icon     = icon;
        _name     = name;
        Size      = new Size(124, 88);
        Margin    = new Padding(4);
        Cursor    = Cursors.Hand;
        BackColor = AppTheme.BgPanel;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.UserPaint, true);
        // Rapid taps should each count, not turn into double-clicks
        SetStyle(ControlStyles.StandardDoubleClick, false);

        MouseEnter += (_, _) => { _hover = true;  Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; Invalidate(); };
    }

    protected override void OnClick(EventArgs e)
    {
        // WinForms raises Click for the right button too, which should only open the menu
        if (e is not MouseEventArgs { Button: not MouseButtons.Left }) base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var card = new SolidBrush(AppTheme.BgCard);
        g.FillRoundedRectangle(card, 0, 0, Width - 1, Height - 1, 10);

        if (_progress is { } p)
        {
            g.SetClip(new RectangleF(0, 0, Width * p, Height));
            using var fill = new SolidBrush(AppTheme.Accent);
            g.FillRoundedRectangle(fill, 0, 0, Width - 1, Height - 1, 10);
            g.ResetClip();
        }
        else if (_hover)
        {
            using var hover = new SolidBrush(Color.FromArgb(60, AppTheme.Accent));
            g.FillRoundedRectangle(hover, 0, 0, Width - 1, Height - 1, 10);
        }

        using var text   = new SolidBrush(AppTheme.TextPrimary);
        using var format = new StringFormat
        {
            Alignment     = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming      = StringTrimming.EllipsisCharacter,
            FormatFlags   = StringFormatFlags.NoWrap,
        };
        g.DrawString(_icon, IconFont,          text, new RectangleF(0, 6, Width, 46), format);
        g.DrawString(_name, AppTheme.FontBold, text, new RectangleF(4, 56, Width - 8, 24), format);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ContextMenuStrip?.Dispose();
        base.Dispose(disposing);
    }
}
