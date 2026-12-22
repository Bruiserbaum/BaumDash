using System.Runtime.InteropServices;
using WinUIAudioMixer.Controls;
using WinUIAudioMixer.Services;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer;

/// <summary>
/// Root 1920 × 720 window.  Layout:
///   [AudioDevicePanel 300px] [AppVolumePanel 500px] [MediaPanel 400px] [DiscordPanel fill]
/// </summary>
public sealed class MainForm : Form
{
    // Services
    private readonly AudioDeviceService       _audioDeviceSvc  = new();
    private readonly AudioSessionService      _audioSessionSvc = new();
    private readonly AudioNotificationService _audioNotifySvc;
    private readonly DiscordService           _discordSvc;
    private readonly DiscordMicSwitcher       _discordMicSwitcher;
    private readonly HomeAssistantService?    _haSvc;
    private readonly AnythingLLMService?      _aiSvc;
    private readonly ChatGptService?          _chatGptSvc;
    private readonly GoogleCalendarService?   _calSvc;
    private readonly WeatherService?          _weatherSvc;
    private readonly SoundboardService        _soundboardSvc   = new();
    private MediaSessionService?              _mediaSvc;

    // Panels
    private AudioDevicePanel?  _devicePanel;
    private AppVolumePanel?    _volumePanel;
    private MediaPanel?        _mediaPanel;
    private DiscordPanel?      _discordPanel;
    private TableLayoutPanel?  _contentLayout;

    // Layout profile: "auto" / "1920" / "2560"
    private string _layoutProfile = "auto";
    // Status tab URL (from general-config.json)
    private string _statusUrl = "";

    // Drag support (borderless move)
    private Point   _dragStart;
    private bool    _dragging;
    private Button? _btnMax;
    private Button? _btnSettings, _btnHelp, _btnUpdate; // overlay buttons — brought to front in OnLoad
    private bool _exitRequested;

    // Saved window placement — kept so we can re-apply it when the target
    // monitor (small touchscreen) enumerates late after boot or sleep.
    private Rectangle _savedBounds = Rectangle.Empty;
    private bool _savedMaximized;
    private bool _placementRestorePending;

    // Media (SMTC) watchdog — retries bootstrap and re-syncs stale sessions
    private System.Windows.Forms.Timer? _mediaWatchdog;
    private bool _mediaSvcCreating;

    // Audio change debounce — coalesces the burst of COM notifications that
    // Windows fires when switching devices so we only reload once things settle.
    private System.Windows.Forms.Timer? _audioChangeDebounce;

    /// <summary>Set by SettingsDialog.OnImport — Program.cs restarts the app after Application.Run returns.</summary>
    internal static bool PendingImportRestart;
    /// <summary>Set by Program.cs ThreadException handler — restarts after Application.Run returns so the mutex is released first.</summary>
    internal static bool PendingCrashRestart;

    private static readonly string _windowStatePath =
        Path.Combine(AppContext.BaseDirectory, "window-state.json");

    public MainForm()
    {
        // Audio notification service needs the UI sync context – capture it after handle created
        _audioNotifySvc = new AudioNotificationService(
            SynchronizationContext.Current ?? new SynchronizationContext(),
            OnAudioChanged);

        // One-time migration: move secrets from plaintext files into DPAPI-encrypted store
        Services.SecureStorage.MigrateFromPlaintext();
        // Every startup: remove any lingering plaintext secret artifacts
        Services.SecureStorage.CleanupLegacyFiles();

        // Discord: client ID loaded from secure storage
        var clientId = LoadDiscordClientId();
        _discordSvc = new DiscordService(clientId);
        _discordMicSwitcher = new DiscordMicSwitcher(_discordSvc, _soundboardSvc);

        // Home Assistant: ha-config.json next to the exe (optional)
        var haConfig = HomeAssistantService.LoadConfig();
        _haSvc = haConfig != null ? new HomeAssistantService(haConfig) : null;

        // AnythingLLM: anythingllm-config.json next to the exe (optional)
        var aiConfig = AnythingLLMService.LoadConfig();
        _aiSvc = aiConfig != null ? new AnythingLLMService(aiConfig) : null;

        // ChatGPT: chatgpt-config.json next to the exe (optional)
        var gptConfig = ChatGptService.LoadConfig();
        _chatGptSvc = gptConfig != null ? new ChatGptService(gptConfig) : null;

        // Google Calendar: gcalendar-config.json next to the exe (optional)
        var calConfig = GoogleCalendarService.LoadConfig();
        _calSvc = calConfig != null ? new GoogleCalendarService(calConfig) : null;

        // Weather: weather-config.json next to the exe (optional)
        _weatherSvc = WeatherService.LoadAndCreate();

        // General settings — apply theme + background image BEFORE building any UI
        try
        {
            var genPath = Path.Combine(AppContext.BaseDirectory, "general-config.json");
            if (File.Exists(genPath))
            {
                var cfg = System.Text.Json.JsonSerializer.Deserialize<Models.GeneralConfig>(
                    File.ReadAllText(genPath),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg != null)
                {
                    _layoutProfile = cfg.LayoutProfile ?? "auto";
                    _statusUrl     = cfg.StatusUrl ?? "";
                    Services.UpdateService.Channel = cfg.ReleaseChannel ?? "stable";
                    AppTheme.Apply(cfg.Theme, cfg.CustomAccentHex);
                    if (!string.IsNullOrEmpty(cfg.BgImagePath) && File.Exists(cfg.BgImagePath))
                    {
                        try
                        {
                            AppTheme.BgImage        = Image.FromFile(cfg.BgImagePath);
                            AppTheme.BgImageMode    = cfg.BgImageMode;
                            AppTheme.BgOverlayAlpha = cfg.BgOverlayAlpha;
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }

        InitForm();
        CreatePanels();

        // Wire DWM dark title bar + save window state on close
        Load        += OnLoad;
        FormClosing += OnFormClosing;

        // Log power state changes (sleep / wake) which are a known crash trigger
        Microsoft.Win32.SystemEvents.PowerModeChanged     += OnPowerModeChanged;
        // Re-position window when monitors reconnect after sleep / dock change
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    // ── Initialisation ────────────────────────────────────────────────────────

    private void InitForm()
    {
        Text            = "BaumDash";
        Icon            = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.None;
        BackColor       = AppTheme.BgDeep;
        MinimumSize     = new Size(1280, 540);

        // Restore last saved position, or fall back to working area
        StartPosition = FormStartPosition.Manual;
        TryRestoreWindowState(Screen.PrimaryScreen!.WorkingArea);

        // Custom title bar area for dragging / close
        var titleBar = new Panel
        {
            Height    = 32,
            Dock      = DockStyle.Top,
            BackColor = AppTheme.BgDeep,
        };
        titleBar.MouseDown  += (_, e) => { if (e.Button == MouseButtons.Left) { _dragging = true; _dragStart = e.Location; } };
        titleBar.MouseMove  += (_, e) => { if (_dragging) Location = new Point(Location.X + e.X - _dragStart.X, Location.Y + e.Y - _dragStart.Y); };
        titleBar.MouseUp    += (_, _) => _dragging = false;
        titleBar.DoubleClick += (_, _) => ToggleMaximize();

        // App title in the bar
        var titleLabel = new Label
        {
            Text      = "BaumDash",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
        };
        titleLabel.Location = new Point(12, (32 - titleLabel.PreferredHeight) / 2);
        // Forward drag events through the label so the whole bar is draggable
        titleLabel.MouseDown  += (_, e) => { if (e.Button == MouseButtons.Left) { _dragging = true; _dragStart = e.Location; } };
        titleLabel.MouseMove  += (_, e) => { if (_dragging) Location = new Point(Location.X + e.X - _dragStart.X, Location.Y + e.Y - _dragStart.Y); };
        titleLabel.MouseUp    += (_, _) => _dragging = false;

        // Close / Maximise / Minimise buttons (far right)
        var btnClose = MakeTitleBarButton("✕", AppTheme.Danger);
        btnClose.Click += (_, _) => Close(); // confirmation handled in OnFormClosing

        var btnMin = MakeTitleBarButton("─", AppTheme.TextMuted);
        btnMin.Click += (_, _) => WindowState = FormWindowState.Minimized;

        _btnMax = MakeTitleBarButton("⬜", AppTheme.TextMuted);
        _btnMax.Click += (_, _) => ToggleMaximize();

        // Right-docked container keeps buttons at the right edge regardless of window width
        var winBtnPanel = new Panel { Width = 132, Dock = DockStyle.Right, BackColor = AppTheme.BgDeep };
        btnClose.Location = new Point(88, 0);
        btnMin  .Location = new Point(44, 0);
        _btnMax .Location = new Point(0,  0);
        winBtnPanel.Controls.AddRange(new Control[] { _btnMax, btnMin, btnClose });

        // 1px bottom border so the title bar is visually distinct from panel content
        var titleBorder = new Panel { Height = 1, Dock = DockStyle.Bottom, BackColor = AppTheme.Border };

        titleBar.Controls.AddRange(new Control[] { titleLabel, winBtnPanel, titleBorder });
        Controls.Add(titleBar);

        // Settings button (⚙) and Help button (?) — bottom-left overlay
        var btnSettings = new Button
        {
            Text      = "⚙",
            Font      = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = AppTheme.TextSecondary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(54, 54),
            Cursor    = Cursors.Hand,
            Anchor    = AnchorStyles.Bottom | AnchorStyles.Left,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border,
                               MouseOverBackColor = AppTheme.BgPanel },
        };
        btnSettings.Location = new Point(8, ClientSize.Height - btnSettings.Height - 8);
        btnSettings.Click   += OnSettingsClick;
        Controls.Add(btnSettings);
        _btnSettings = btnSettings; // brought to front in OnLoad

        var btnHelp = new Button
        {
            Text      = "?",
            Font      = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = AppTheme.TextSecondary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(54, 54),
            Cursor    = Cursors.Hand,
            Anchor    = AnchorStyles.Bottom | AnchorStyles.Left,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border,
                               MouseOverBackColor = AppTheme.BgPanel },
        };
        btnHelp.Location = new Point(70, ClientSize.Height - btnHelp.Height - 8);
        btnHelp.Click   += (_, _) => ShowHelpDialog();
        Controls.Add(btnHelp);
        _btnHelp = btnHelp; // brought to front in OnLoad

        // Update-available button (hidden until a newer release is found)
        var btnUpdate = new Button
        {
            Text      = "⬆ Update",
            Font      = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = AppTheme.Warning,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(72, 28),
            Cursor    = Cursors.Hand,
            Anchor    = AnchorStyles.Bottom | AnchorStyles.Left,
            Visible   = false,
            FlatAppearance = { BorderSize = 0,
                               MouseOverBackColor = ControlPaint.Dark(AppTheme.Warning, 0.12f) },
        };
        btnUpdate.Location = new Point(132, ClientSize.Height - btnUpdate.Height - 8);
        btnUpdate.Click   += OnUpdateButtonClick;
        Controls.Add(btnUpdate);
        _btnUpdate = btnUpdate;
    }

    /// <summary>
    /// Called (via BeginInvoke) when a second launch attempt signals the
    /// running instance — bring the window back instead of doing nothing.
    /// </summary>
    public void ActivateFromSecondInstance()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = _savedMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
        Activate();
        // Nudge past the foreground-lock so it actually surfaces over a game
        TopMost = true;
        TopMost = false;
    }

    /// <summary>
    /// Large touch-friendly "are you sure?" dialog — easy to hit on the small
    /// touchscreen, hard to trigger accidentally mid-game.
    /// </summary>
    private bool ConfirmClose()
    {
        using var dlg = new Form
        {
            Text            = "Close BaumDash",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            BackColor       = AppTheme.BgDeep,
            ForeColor       = AppTheme.TextPrimary,
            ClientSize      = new Size(440, 200),
            StartPosition   = FormStartPosition.CenterParent,
            MaximizeBox     = false,
            MinimizeBox     = false,
            ShowInTaskbar   = false,
        };

        var lbl = new Label
        {
            Text      = "Are you sure you want to close BaumDash?",
            Font      = new Font("Segoe UI", 13f, FontStyle.Bold),
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleCenter,
            Location  = new Point(16, 18),
            Size      = new Size(408, 64),
        };

        var btnYes = new Button
        {
            Text         = "CLOSE",
            Font         = new Font("Segoe UI", 14f, FontStyle.Bold),
            ForeColor    = Color.White,
            BackColor    = AppTheme.Danger,
            FlatStyle    = FlatStyle.Flat,
            Size         = new Size(190, 84),
            Location     = new Point(20, 96),
            Cursor       = Cursors.Hand,
            DialogResult = DialogResult.Yes,
            FlatAppearance = { BorderSize = 0,
                MouseOverBackColor = ControlPaint.Dark(AppTheme.Danger, 0.12f) },
        };

        var btnNo = new Button
        {
            Text         = "CANCEL",
            Font         = new Font("Segoe UI", 14f, FontStyle.Bold),
            ForeColor    = AppTheme.TextPrimary,
            BackColor    = AppTheme.BgCard,
            FlatStyle    = FlatStyle.Flat,
            Size         = new Size(190, 84),
            Location     = new Point(230, 96),
            Cursor       = Cursors.Hand,
            DialogResult = DialogResult.No,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border,
                MouseOverBackColor = AppTheme.BgPanel },
        };

        dlg.Controls.AddRange(new Control[] { lbl, btnYes, btnNo });
        dlg.AcceptButton = btnNo;  // Enter = safe default
        dlg.CancelButton = btnNo;

        return dlg.ShowDialog(this) == DialogResult.Yes;
    }

    // ── Layout profiles ───────────────────────────────────────────────────────

    private static (int c0, int c1, int c2, int formW) ResolveLayout(string profile, Control? reference = null)
    {
        string resolved = profile;
        if (profile == "auto")
        {
            var screen = reference != null ? Screen.FromControl(reference) : Screen.PrimaryScreen;
            resolved = (screen?.WorkingArea.Width ?? 1920) >= 2500 ? "2560" : "1920";
        }
        return resolved == "2560"
            ? (320, 700, 500, 2560)   // 2560×720: wider AppVolume + Media for ultrawide
            : (300, 500, 400, 1920);  // 1920×720: default
    }

    private void ApplyLayout(string profile)
    {
        _layoutProfile = profile;
        var (c0, c1, c2, formW) = ResolveLayout(profile, this);

        if (_contentLayout != null)
        {
            _contentLayout.SuspendLayout();
            _contentLayout.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, c0);
            _contentLayout.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, c1);
            _contentLayout.ColumnStyles[2] = new ColumnStyle(SizeType.Absolute, c2);
            _contentLayout.ResumeLayout(true);
        }

        if (Width != formW)
            Width = formW;
    }

    private void CreatePanels()
    {
        var (c0, c1, c2, _) = ResolveLayout(_layoutProfile, this);

        _contentLayout = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            ColumnCount = 4,
            RowCount    = 1,
            BackColor   = AppTheme.BgDeep,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Margin      = new Padding(0),
            Padding     = new Padding(0),
        };
        var layout = _contentLayout;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, c0));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, c1));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, c2));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,  100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _devicePanel  = new AudioDevicePanel(_audioDeviceSvc) { Dock = DockStyle.Fill };
        _volumePanel  = new AppVolumePanel(_audioSessionSvc, _weatherSvc) { Dock = DockStyle.Fill };
        _mediaPanel   = new MediaPanel()                                 { Dock = DockStyle.Fill };
        _discordPanel = new DiscordPanel(_discordSvc, _aiSvc, _chatGptSvc, _calSvc, _haSvc, _statusUrl, _soundboardSvc) { Dock = DockStyle.Fill };

        _discordPanel.SoundboardSetupRequested += () => OpenSettings(SettingsDialog.AudioFunTab);

        // Media control event wiring
        _mediaPanel.PlayPauseRequested += async () => { if (_mediaSvc != null) await _mediaSvc.TogglePlayPauseAsync(); };
        _mediaPanel.NextRequested      += async () => { if (_mediaSvc != null) await _mediaSvc.NextAsync(); };
        _mediaPanel.PreviousRequested  += async () => { if (_mediaSvc != null) await _mediaSvc.PreviousAsync(); };

        // Vertical dividers
        var div1 = MakeDivider();
        var div2 = MakeDivider();
        var div3 = MakeDivider();

        // Wrap panels in divider-bearing containers
        var col1 = WrapWithRightDivider(_devicePanel,  div1);
        var col2 = WrapWithRightDivider(_volumePanel,  div2);
        var col3 = WrapWithRightDivider(_mediaPanel,   div3);

        layout.Controls.Add(col1,         0, 0);
        layout.Controls.Add(col2,         1, 0);
        layout.Controls.Add(col3,         2, 0);
        layout.Controls.Add(_discordPanel, 3, 0);

        Controls.Add(layout);
        layout.BringToFront(); // must be front for correct Dock=Fill layout under Dock=Top titleBar
    }

    private async void OnLoad(object? sender, EventArgs e)
    {
        Services.CrashLogger.Info("MainForm loaded — starting services");
        // Register auto-start by default if not already set
        EnsureAutoStart();

        // Apply dark title bar via DWM
        ApplyDarkMode();

        // Bring overlay buttons in front of layout without triggering a dock recalculation
        SuspendLayout();
        _btnSettings?.BringToFront();
        _btnHelp    ?.BringToFront();
        _btnUpdate  ?.BringToFront();
        ResumeLayout(false);

        // Start audio notification listener
        _audioNotifySvc.Start();

        // Check for updates silently in the background
        _ = Task.Run(async () =>
        {
            var release = await Services.UpdateService.CheckAsync();
            if (release != null)
                BeginInvoke(() => ShowUpdateButton(release));
        });

        // Bootstrap SMTC media service, then keep it healthy with a watchdog:
        // retries creation if SMTC wasn't ready at startup and re-syncs the
        // session periodically in case change notifications were missed.
        await InitMediaServiceAsync();
        _mediaWatchdog = new System.Windows.Forms.Timer { Interval = 5000 };
        _mediaWatchdog.Tick += async (_, _) =>
        {
            if (_mediaSvc == null) await InitMediaServiceAsync();
            else { try { await _mediaSvc.RefreshAsync(); } catch { } }
        };
        _mediaWatchdog.Start();
    }

    private async Task InitMediaServiceAsync()
    {
        if (_mediaSvc != null || _mediaSvcCreating) return;
        _mediaSvcCreating = true;
        try
        {
            var svc = await MediaSessionService.CreateAsync();
            svc.MediaChanged += info =>
            {
                if (InvokeRequired) BeginInvoke(() => _mediaPanel?.UpdateMedia(info));
                else                _mediaPanel?.UpdateMedia(info);
            };
            _mediaSvc = svc;
            await svc.RefreshAsync();
        }
        catch (Exception ex)
        {
            Services.CrashLogger.Error("SMTC media service init failed — will retry", ex);
        }
        finally { _mediaSvcCreating = false; }
    }

    // ── Audio changed callback ────────────────────────────────────────────────

    private void OnSettingsClick(object? sender, EventArgs e) => OpenSettings();

    private void OpenSettings(int tab = 0)
    {
        using var dlg = new SettingsDialog(_soundboardSvc, _discordMicSwitcher, tab);
        dlg.ShowDialog(this);
        ApplySettingsRefresh();
    }

    /// <summary>
    /// Re-reads all config files after the Settings dialog closes and hot-applies
    /// any changes to the running panels — no restart needed.
    /// </summary>
    private void ApplySettingsRefresh()
    {
        // ── General config ────────────────────────────────────────────────────
        try
        {
            var genPath = Path.Combine(AppContext.BaseDirectory, "general-config.json");
            if (File.Exists(genPath))
            {
                var cfg = System.Text.Json.JsonSerializer.Deserialize<Models.GeneralConfig>(
                    File.ReadAllText(genPath),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg != null)
                {
                    _devicePanel?.ApplyGpuPlatform(cfg.GpuPlatform);
                    ApplyLayout(cfg.LayoutProfile ?? "auto");
                    _discordPanel?.ApplyTabVisibility(cfg.HiddenDiscordTabs ?? new List<string>());
                    _discordPanel?.SetStatusUrl(cfg.StatusUrl ?? "");
                }
            }
        }
        catch { }

        // ── Weather config ────────────────────────────────────────────────────
        // Reload the service from disk and hand the new instance to MediaPanel.
        try
        {
            var newWeather = Services.WeatherService.LoadAndCreate();
            _volumePanel?.UpdateWeatherService(newWeather);
        }
        catch { }

        // ── Audio devices ─────────────────────────────────────────────────────
        _devicePanel?.LoadDevices();
        _volumePanel?.LoadSessions();
    }

    private void OnAudioChanged()
    {
        // SynchronizationContext captured in the constructor may be null (before
        // Application.Run), so callbacks can arrive on a ThreadPool MTA thread.
        // COM audio objects are STA-bound — always marshal to the UI thread.
        if (InvokeRequired) { BeginInvoke(OnAudioChanged); return; }

        // Debounce: switching a device fires a burst of COM notifications
        // (OnDefaultDeviceChanged + OnDeviceStateChanged × 2 + OnSessionCreated …).
        // Reacting to each one individually causes rapid-fire LoadSessions() calls
        // that can hit the COM audio stack while it is mid-transition, resulting in
        // an AccessViolationException.  Restart the timer on every notification so
        // the actual reload only happens once the storm settles (~400 ms of quiet).
        if (_audioChangeDebounce == null)
        {
            _audioChangeDebounce = new System.Windows.Forms.Timer { Interval = 400 };
            _audioChangeDebounce.Tick += OnAudioChangedDebounced;
        }
        _audioChangeDebounce.Stop();
        _audioChangeDebounce.Start();
    }

    private void OnAudioChangedDebounced(object? sender, EventArgs e)
    {
        _audioChangeDebounce?.Stop();
        Services.CrashLogger.Info("Audio device/session change — reloading panels");
        try
        {
            _devicePanel?.LoadDevices();
            _volumePanel?.LoadSessions();
            _soundboardSvc.ApplyAsync();
        }
        catch (Exception ex)
        {
            Services.CrashLogger.Error("Exception in OnAudioChanged", ex);
        }
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        Services.CrashLogger.Info($"Power mode changed: {e.Mode}");
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            Services.CrashLogger.Info("System resumed from sleep — scheduling audio refresh");
            // Delay the audio refresh: the Windows audio engine takes a couple of
            // seconds to reinitialize after wake, and querying COM too early causes
            // COMExceptions that can crash the app. 2 s gives it time to settle.
            Task.Delay(2000).ContinueWith(_ =>
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(OnAudioChanged);
                _soundboardSvc.RestartAsync();
            });
            // Give monitors time to re-enumerate, then fix window position
            Task.Delay(3000).ContinueWith(_ =>
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(EnsureOnScreen);
            });
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Monitor added/removed (sleep, dock/undock) — re-check position after OS settles
        Task.Delay(2000).ContinueWith(_ =>
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(EnsureOnScreen);
        });
    }

    private void EnsureOnScreen()
    {
        if (WindowState == FormWindowState.Minimized || !Visible) return;

        // If the saved position couldn't be applied at startup (touchscreen not
        // enumerated yet), apply it now that its monitor is available.
        if (_placementRestorePending && _savedBounds != Rectangle.Empty &&
            Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(_savedBounds)))
        {
            _placementRestorePending = false;
            WindowState = FormWindowState.Normal;
            Bounds      = _savedBounds;
            if (_savedMaximized)
            {
                WindowState = FormWindowState.Maximized;
                if (_btnMax != null) _btnMax.Text = "❐";
            }
            Services.CrashLogger.Info($"Deferred window placement applied: {_savedBounds}");
            return;
        }

        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(b)))
        {
            var work = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(work.X, work.Y);
        }
    }

    private void ShowUpdateButton(Services.UpdateReleaseInfo release)
    {
        if (_btnUpdate == null) return;
        _btnUpdate.Text    = $"⬆ v{release.Version}";
        _btnUpdate.Visible = true;
        _btnUpdate.BringToFront();
    }

    private void OnUpdateButtonClick(object? sender, EventArgs e)
    {
        var release = Services.UpdateService.AvailableRelease;
        if (release == null) return;

        var result = MessageBox.Show(this,
            $"BaumDash {release.Version} is available  (current: {Services.UpdateService.CurrentVersion}).\n\n" +
            "Download and install now?\n" +
            "BaumDash will close and relaunch automatically after updating.",
            "Update Available",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (result != DialogResult.Yes) return;

        // Show a simple progress dialog while downloading
        using var dlg = new Form
        {
            Text            = "Downloading Update…",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            BackColor       = AppTheme.BgDeep,
            ForeColor       = AppTheme.TextPrimary,
            ClientSize      = new Size(360, 90),
            StartPosition   = FormStartPosition.CenterParent,
            MaximizeBox     = false,
            MinimizeBox     = false,
            ShowInTaskbar   = false,
            ControlBox      = false,
        };
        var lbl = new Label
        {
            Text      = $"Downloading BaumDash {release.Version}…",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(16, 14),
            Size      = new Size(328, 20),
        };
        var bar = new ProgressBar
        {
            Style    = ProgressBarStyle.Continuous,
            Location = new Point(16, 44),
            Size     = new Size(328, 22),
            Minimum  = 0,
            Maximum  = 100,
        };
        dlg.Controls.AddRange(new Control[] { lbl, bar });

        var cts      = new CancellationTokenSource();
        var progress = new Progress<int>(pct =>
        {
            if (!dlg.IsDisposed)
            {
                bar.Value    = Math.Min(pct, 100);
                lbl.Text     = $"Downloading BaumDash {release.Version}…  {pct}%";
            }
        });

        dlg.Shown += async (_, _) =>
        {
            try
            {
                _exitRequested = true; // skip the close-confirmation prompt during update exit
                await Services.UpdateService.DownloadAndInstallAsync(release, progress, cts.Token);
            }
            catch (OperationCanceledException) { dlg.Close(); }
            catch (Exception ex)
            {
                dlg.Close();
                MessageBox.Show(this, $"Download failed:\n{ex.Message}",
                    "Update Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };

        dlg.ShowDialog(this);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => AppTheme.PaintBackground(e.Graphics, this, AppTheme.BgDeep);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
        if (_btnMax != null)
            _btnMax.Text = WindowState == FormWindowState.Maximized ? "❐" : "⬜";
    }

    private void TryRestoreWindowState(Rectangle fallback)
    {
        try
        {
            if (!File.Exists(_windowStatePath)) { Bounds = fallback; return; }
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(_windowStatePath));
            var r = doc.RootElement;
            var b = new Rectangle(
                r.GetProperty("X").GetInt32(), r.GetProperty("Y").GetInt32(),
                r.GetProperty("W").GetInt32(), r.GetProperty("H").GetInt32());

            _savedBounds    = b;
            _savedMaximized = r.GetProperty("Maximized").GetBoolean();

            // Only restore if the rect is actually visible on some screen
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(b)))
            {
                Bounds = b;
                if (_savedMaximized)
                {
                    WindowState = FormWindowState.Maximized;
                    if (_btnMax != null) _btnMax.Text = "❐";
                }
                return;
            }

            // Target monitor isn't available yet (e.g. touchscreen enumerates late
            // at boot) — start on the fallback screen and re-apply the saved
            // placement from EnsureOnScreen once the display appears.
            _placementRestorePending = true;
            Services.CrashLogger.Info($"Saved window placement {b} off-screen — deferred until its monitor appears");
        }
        catch { }
        Bounds = fallback;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        SaveWindowState();

        // Confirm user-initiated closes (✕ button, Alt+F4). Skip the prompt for
        // Windows shutdown, Application.Exit (update flow), or import restart.
        if (!_exitRequested && !PendingImportRestart &&
            e.CloseReason == CloseReason.UserClosing && !ConfirmClose())
        {
            e.Cancel = true;
            return;
        }

        Services.CrashLogger.Info($"Application exiting (reason={e.CloseReason}, exitRequested={_exitRequested})");
    }

    private void SaveWindowState()
    {
        try
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            File.WriteAllText(_windowStatePath, System.Text.Json.JsonSerializer.Serialize(new
            {
                X = b.X, Y = b.Y, W = b.Width, H = b.Height,
                Maximized = WindowState == FormWindowState.Maximized
            }));
        }
        catch { }
    }

    private static Button MakeTitleBarButton(string text, Color hoverColor) =>
        new()
        {
            Text      = text,
            Font      = new Font("Segoe UI", 11f),
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(44, 32),
            Cursor    = Cursors.Hand,
            FlatAppearance = { BorderSize = 0,
                MouseOverBackColor = hoverColor,
                MouseDownBackColor = ControlPaint.Dark(hoverColor, 0.3f) },
        };

    private static Panel MakeDivider() =>
        new() { Width = 1, BackColor = AppTheme.Border, Dock = DockStyle.Right };

    private static Panel WrapWithRightDivider(Control content, Panel divider)
    {
        var wrapper = new Panel { Dock = DockStyle.Fill };
        content.Dock = DockStyle.Fill;
        wrapper.Controls.Add(content);
        wrapper.Controls.Add(divider);
        divider.BringToFront();
        return wrapper;
    }

    private static string LoadDiscordClientId()
    {
        var id = Services.SecureStorage.Load().DiscordClientId;
        return string.IsNullOrEmpty(id) ? "YOUR_DISCORD_CLIENT_ID" : id;
    }

    private static void EnsureAutoStart()
    {
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey, writable: true)!;
            // Always sync the value — fixes stale entries (old install path or
            // the legacy --tray flag, which made startup launches invisible).
            var desired = $"\"{Application.ExecutablePath}\"";
            if (key.GetValue("BaumDash") is string existing && existing == desired)
                return;
            key.SetValue("BaumDash", desired);
        }
        catch { }
    }

    private void ApplyDarkMode()
    {
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, 4);
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    // ── Help dialog ───────────────────────────────────────────────────────────

    private void ShowHelpDialog()
    {
        var installPath = AppContext.BaseDirectory.TrimEnd('\\', '/');

        var dlg = new Form
        {
            Text            = "BaumDash – Setup Help",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            BackColor       = AppTheme.BgDeep,
            ForeColor       = AppTheme.TextPrimary,
            Size            = new Size(580, 620),
            StartPosition   = FormStartPosition.CenterParent,
            MaximizeBox     = false,
            MinimizeBox     = false,
            ShowInTaskbar   = false,
        };

        var txt = new RichTextBox
        {
            Dock        = DockStyle.Fill,
            BackColor   = AppTheme.BgDeep,
            ForeColor   = AppTheme.TextPrimary,
            Font        = new Font("Segoe UI", 10f),
            ReadOnly    = true,
            BorderStyle = BorderStyle.None,
            Padding     = new Padding(16),
            ScrollBars  = RichTextBoxScrollBars.Vertical,
        };

        txt.Text =
            "BAUMDASH SETUP GUIDE\r\n" +
            "═════════════════════════════════════════════════\r\n" +
            "All settings are configured through the ⚙ Settings button\r\n" +
            "in the top-right corner of the app. Click Save after each change,\r\n" +
            "then restart BaumDash to apply.\r\n" +
            "\r\n" +
            "GENERAL SETTINGS\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "• Launch on startup — adds BaumDash to Windows startup.\r\n" +
            "  The window reopens at its last position and size.\r\n" +
            "• The ✕ button closes BaumDash completely after a\r\n" +
            "  confirmation prompt. The ─ button minimizes to the taskbar.\r\n" +
            "\r\n" +
            "DISCORD SETUP\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "1. Go to discord.com/developers → New Application.\r\n" +
            "2. In Settings → General, copy the Application (Client) ID.\r\n" +
            "3. In Settings → OAuth2, copy the Client Secret.\r\n" +
            "4. Open BaumDash → ⚙ Settings → DISCORD tab.\r\n" +
            "5. Paste both values, click Save.\r\n" +
            "6. Restart BaumDash. On first connect, Discord will show an\r\n" +
            "   authorization popup — click Authorize.\r\n" +
            "   A token is saved so future launches skip the popup.\r\n" +
            "\r\n" +
            "DISCORD — VOICE MEMBERS / TROUBLESHOOTING\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "• Voice members, mute state, and streaming state update\r\n" +
            "  automatically when you join/leave a voice channel.\r\n" +
            "• Use the ↻ Refresh button on the Discord tab to force a\r\n" +
            "  manual re-query of voice members and mic state.\r\n" +
            "• If voice members show 0 or state is wrong, open\r\n" +
            "  Settings → DISCORD → click Reauthorize Discord, then\r\n" +
            "  reconnect and click Authorize in the Discord popup.\r\n" +
            "• The MESSAGES box shows incoming notifications (DMs,\r\n" +
            "  mentions) and voice-channel text chat in real time.\r\n" +
            "  History is kept for the current session only.\r\n" +
            "\r\n" +
            "HOME ASSISTANT SETUP\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "1. Open Settings → HOME ASST tab.\r\n" +
            "2. SERVER URL — your Nabu Casa or local address:\r\n" +
            "   e.g. https://xxxxx.ui.nabu.casa\r\n" +
            "3. LONG-LIVED ACCESS TOKEN:\r\n" +
            "   HA → Profile → Long-Lived Access Tokens → Create Token\r\n" +
            "4. LIGHTS — one per line: entity_id = Display Name\r\n" +
            "   e.g.  light.living_room = Living Room\r\n" +
            "5. SWITCHES — one per line: entity_id = Display Name\r\n" +
            "   e.g.  switch.desk_power = Desk Power\r\n" +
            "6. SENSORS — one per line: entity_id = Display Name\r\n" +
            "   e.g.  sensor.room_temperature = Room Temp\r\n" +
            "7. Click Save and restart BaumDash.\r\n" +
            "   Light and switch buttons appear in the left panel.\r\n" +
            "   Sensor readings refresh every 30 seconds.\r\n" +
            "\r\n" +
            "ANYTHINGLLM SETUP\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "1. Install AnythingLLM from anythingllm.com.\r\n" +
            "2. Open Settings → ANYTHING LLM tab.\r\n" +
            "3. SERVER URL:\r\n" +
            "   • Local:   http://localhost:3001\r\n" +
            "   • Remote:  http://<host>:<port>\r\n" +
            "4. API KEY: AnythingLLM → ⚙ Settings → Security → API Keys\r\n" +
            "5. WORKSPACE SLUG: from the URL of your workspace\r\n" +
            "   e.g. localhost:3001/workspace/general → \"general\"\r\n" +
            "6. Click Save, restart, then use the AI CHAT tab.\r\n" +
            "\r\n" +
            "CHATGPT SETUP\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "1. Get an API key from platform.openai.com → API Keys.\r\n" +
            "2. Open Settings → CHATGPT tab.\r\n" +
            "3. Paste your API key and choose a model:\r\n" +
            "   • gpt-4o        — most capable\r\n" +
            "   • gpt-4o-mini   — faster, cheaper\r\n" +
            "   • gpt-3.5-turbo — budget option\r\n" +
            "4. Click Save, restart, then use the CHATGPT tab.\r\n" +
            "\r\n" +
            "GOOGLE CALENDAR SETUP\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "1. Open Settings → CALENDAR tab.\r\n" +
            "2. Click '+ Add Calendar' for each calendar.\r\n" +
            "3. In Google Calendar: ⋮ → Settings → Integrate calendar\r\n" +
            "   → copy the 'Secret address in iCal format' URL.\r\n" +
            "4. Paste the URL and give the calendar a name.\r\n" +
            "5. Click Save, restart, then use the CALENDAR tab.\r\n" +
            "\r\n" +
            "AUDIO FUN — SOUNDS IN YOUR MIC\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "Open Settings → AUDIO FUN and follow the steps. They cover\r\n" +
            "your mic, the free VB-CABLE driver and Discord, and show\r\n" +
            "which ones are done.\r\n" +
            "• Your mic is the one picked in the AUDIO DEVICES panel.\r\n" +
            "• If you set Discord up by hand, switch it back to your\r\n" +
            "  real mic when BaumDash isn't running.\r\n" +
            "• Tap + to add MP3 or WAV files. Right-click (or press and\r\n" +
            "  hold) a sound to remove it.\r\n" +
            "\r\n" +
            "BACKUP & RESTORE\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "Use Export… / Import… buttons at the bottom of Settings\r\n" +
            "to back up or restore all settings at once.\r\n" +
            "The backup is a .baumdash-backup file (JSON archive) and\r\n" +
            "includes all API keys — store it somewhere safe.\r\n" +
            "Importing restarts BaumDash automatically.\r\n" +
            "\r\n" +
            "SECURITY — API KEY STORAGE\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            "API keys and tokens are stored encrypted using Windows\r\n" +
            "DPAPI (baum-secure.dat). They can only be decrypted by\r\n" +
            "your Windows user account on this machine.\r\n" +
            "Non-sensitive settings (URLs, entity IDs, layout) remain\r\n" +
            "in their JSON files for easy manual editing.\r\n" +
            "\r\n" +
            "INSTALL LOCATION\r\n" +
            "─────────────────────────────────────────────────\r\n" +
            installPath + "\r\n";

        var btnClose = new Button
        {
            Text      = "Close",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(90, 30),
            Cursor    = Cursors.Hand,
            Anchor    = AnchorStyles.Bottom | AnchorStyles.Right,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border },
        };
        btnClose.Location = new Point(dlg.ClientSize.Width - 106, dlg.ClientSize.Height - 46);
        btnClose.Click   += (_, _) => dlg.Close();

        var btnOpenFolder = new Button
        {
            Text      = "Open Folder",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(100, 30),
            Cursor    = Cursors.Hand,
            Anchor    = AnchorStyles.Bottom | AnchorStyles.Right,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border },
        };
        btnOpenFolder.Location = new Point(dlg.ClientSize.Width - 214, dlg.ClientSize.Height - 46);
        btnOpenFolder.Click   += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", installPath); } catch { }
        };

        dlg.Controls.Add(txt);
        dlg.Controls.Add(btnClose);
        dlg.Controls.Add(btnOpenFolder);
        btnClose.BringToFront();
        btnOpenFolder.BringToFront();

        dlg.ShowDialog(this);
    }

    // ── Disposal ──────────────────────────────────────────────────────────────

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.PowerModeChanged      -= OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _audioChangeDebounce?.Stop();
            _audioChangeDebounce?.Dispose();
            _mediaWatchdog?.Stop();
            _mediaWatchdog?.Dispose();
            _audioNotifySvc.Dispose();
            _discordMicSwitcher.Dispose();
            _discordSvc    .Dispose();
            _haSvc         ?.Dispose();
            _aiSvc         ?.Dispose();
            _chatGptSvc    ?.Dispose();
            _weatherSvc    ?.Dispose();
            _mediaSvc      ?.Dispose();
            _soundboardSvc .Dispose();
        }
        base.Dispose(disposing);
    }
}
