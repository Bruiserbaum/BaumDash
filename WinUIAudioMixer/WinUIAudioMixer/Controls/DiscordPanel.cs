using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.WinForms;
using WinUIAudioMixer.Services;

namespace WinUIAudioMixer.Controls;

/// <summary>
/// Right panel – togglable between Discord voice/chat view and BaumAI chat.
/// Tab bar sits at the top; toggle buttons switch the active view.
/// </summary>
public sealed class DiscordPanel : UserControl
{
    private readonly DiscordService       _discord;
    private readonly BaumAIService        _aiSvc;

    // State
    private DiscordConnectionState _connState  = DiscordConnectionState.Disconnected;
    private List<DiscordMember>    _members    = new();
    private enum                   ActiveTab   { Discord, Ai, ChatGpt, Pc, Calendar, Ha, Apps, Status, Fun }
    private ActiveTab              _activeTab  = ActiveTab.Discord;
    private bool                   _aiWelcomed = false;

    // Tab buttons
    private readonly Button _tabDiscord;
    private readonly Button _tabAi;
    private readonly Button _tabChatGpt;
    private readonly Button _tabPc;
    private readonly Button _tabCalendar;
    private readonly Button _tabHa;
    private readonly Button _tabApps;
    private readonly Button _tabStatus;
    private readonly Button _tabFun;
    // Tracked here because Button.Visible also reads false while the window itself is hidden
    private readonly HashSet<Button> _hiddenTabs = new();

    // Status panel
    private readonly Panel    _statusPanel;
    private readonly WebView2 _statusWebView;
    private          string   _statusUrl = "";

    // Home Assistant panel
    private readonly HomeAssistantService?               _haSvc;
    private readonly Panel                               _haPanel;
    private readonly List<Label>                         _haSensorLabels  = new();
    private readonly List<(Button btn, string entityId)> _haLightButtons  = new();
    private readonly List<(Button btn, string entityId)> _haSwitchButtons = new();
    private Label? _haSensorsHeader;
    private Panel? _haSensorsSep;
    private Label? _haLightsHeader;
    private Panel? _haLightsSep;
    private Label? _haSwitchesHeader;
    private Panel? _haSwitchesSep;
    private System.Windows.Forms.Timer?                  _haTimer;
    private bool                                         _haConnected;
    private FlowLayoutPanel?                             _haLightsFlow;
    private FlowLayoutPanel?                             _haSwitchesFlow;

    // Discord controls
    private readonly Button      _connectButton;
    private readonly Button      _refreshButton;
    private readonly Button      _micButton;
    private readonly Button      _streamButton;
    private bool                 _manualStreaming;
    private readonly Panel       _memberListPanel;
    private readonly Label       _statusLabel;
    private readonly RichTextBox _chatBox;

    // AI chat controls (inside _aiPanel)
    private readonly Panel       _aiPanel;
    private readonly RichTextBox _aiHistory;
    private readonly TextBox     _aiInput;
    private readonly Button      _aiMic;
    private readonly Button      _aiSend;
    private bool                     _aiBusy;        // waiting on BaumAI
    private CancellationTokenSource? _aiRecording;   // non-null while the mic is open

    // ChatGPT controls (inside _chatGptPanel)
    private readonly ChatGptService? _chatGptSvc;
    private readonly Panel           _chatGptPanel;
    private readonly RichTextBox     _chatGptHistory;
    private readonly TextBox         _chatGptInput;
    private readonly Button          _chatGptMic;
    private readonly Button          _chatGptSend;
    private bool                     _chatGptWelcomed;
    private bool                     _isListening;

    // PC performance controls
    private readonly Panel                _pcPanel;
    private readonly PcPerformanceService _pcSvc    = new();
    private System.Windows.Forms.Timer?   _pcTimer;
    private readonly List<PerfMeter>      _pcMeters = new();
    private readonly List<PerfMeter>      _btMeters = new();
    private Label?                        _btHeader;
    private Panel?                        _btSep;
    private int                           _lastBtCount = -1;
    private Label?                        _pcInfoLabel;

    // Google Calendar panel
    private readonly GoogleCalendarPanel _calendarPanel;
    private bool                         _calendarLoaded;

    // App shortcuts panel
    private readonly AppShortcutsPanel _appsPanel;

    // Audio Fun soundboard panel (null when no soundboard service was supplied)
    private readonly SoundboardPanel? _funPanel;
    public event Action? SoundboardSetupRequested;

    // Layout constants
    private const int TabBarH     = 54;
    private const int VoiceListY  = 108 + TabBarH;              // 162
    private const int VoiceListH  = 160;
    private const int ChatHeaderY = VoiceListY + VoiceListH + 12; // 334
    private const int ChatY       = ChatHeaderY + 30;             // 364

    public DiscordPanel(DiscordService discord, BaumAIService aiSvc, ChatGptService? chatGptSvc = null, GoogleCalendarService? calSvc = null, HomeAssistantService? haSvc = null, string? statusUrl = null, SoundboardService? soundboardSvc = null)
    {
        _discord     = discord;
        _aiSvc       = aiSvc;
        _chatGptSvc  = chatGptSvc;
        _haSvc       = haSvc;
        _discord.PreferredServer = DiscordServerPreference.Load();

        BackColor = AppTheme.BgPanel;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint, true);

        // ── Tab buttons ───────────────────────────────────────────────────────
        _tabDiscord = MakeTabButton("Discord", active: true);
        _tabDiscord.Click += (_, _) => SwitchTab(ActiveTab.Discord);

        _tabAi = MakeTabButton("AI Chat", active: false);
        _tabAi.Click += (_, _) => SwitchTab(ActiveTab.Ai);

        _tabChatGpt = MakeTabButton("ChatGPT", active: false);
        _tabChatGpt.Click += (_, _) => SwitchTab(ActiveTab.ChatGpt);

        _tabPc = MakeTabButton("PC Perf", active: false);
        _tabPc.Click += (_, _) => SwitchTab(ActiveTab.Pc);

        _tabCalendar = MakeTabButton("Calendar", active: false);
        _tabCalendar.Click += (_, _) => SwitchTab(ActiveTab.Calendar);

        _tabHa = MakeTabButton("Home Asst", active: false);
        _tabHa.Click += (_, _) => SwitchTab(ActiveTab.Ha);

        _tabApps = MakeTabButton("Apps", active: false);
        _tabApps.Click += (_, _) => SwitchTab(ActiveTab.Apps);

        _tabStatus = MakeTabButton("Status", active: false);
        _tabStatus.Click += (_, _) => SwitchTab(ActiveTab.Status);

        _tabFun = MakeTabButton("Audio Fun", active: false);
        _tabFun.Click += (_, _) => SwitchTab(ActiveTab.Fun);

        // ── Discord controls ──────────────────────────────────────────────────
        bool configured = discord.IsConfigured;
        _statusLabel = new Label
        {
            Text      = configured ? "Not connected" : "Add your Client ID to discord-client-id.txt",
            Font      = AppTheme.FontSmall,
            ForeColor = configured ? AppTheme.TextMuted : AppTheme.Warning,
            BackColor = Color.Transparent,
            AutoSize  = false,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        _connectButton = MakeFlatButton("Connect to Discord", AppTheme.Accent, 220, 34);
        _connectButton.Enabled = configured;
        _connectButton.Click  += OnConnectClick;

        _refreshButton = MakeFlatButton("↻  Refresh", AppTheme.BgCard, 120, 34);
        _refreshButton.Visible = false;
        _refreshButton.Click  += async (_, _) =>
        {
            _refreshButton.Enabled = false;
            _refreshButton.Text    = "Refreshing…";
            try { await _discord.RefreshVoiceAsync(); }
            catch { }
            finally
            {
                _refreshButton.Enabled = true;
                _refreshButton.Text    = "↻  Refresh";
            }
        };

        _micButton = MakeFlatButton("🎙  DISCORD MUTE", AppTheme.Accent, 170, 40);
        _micButton.Click += OnMicClick;

        _streamButton = MakeFlatButton("📺  STREAM IN DISCORD", AppTheme.BgCard, 190, 40);
        _streamButton.Click += OnStreamClick;

        _memberListPanel = new Panel { AutoScroll = true, BackColor = Color.Transparent };

        _chatBox = new RichTextBox
        {
            ReadOnly    = true,
            BackColor   = AppTheme.BgCard,
            ForeColor   = AppTheme.TextPrimary,
            Font        = new Font("Segoe UI", 12f),
            BorderStyle = BorderStyle.None,
            ScrollBars  = RichTextBoxScrollBars.Vertical,
            WordWrap    = true,
            DetectUrls  = false,
        };

        // ── AI chat panel ─────────────────────────────────────────────────────
        _aiPanel = new Panel { BackColor = Color.Transparent, Visible = false };

        _aiHistory = new RichTextBox
        {
            ReadOnly    = true,
            BackColor   = AppTheme.BgCard,
            ForeColor   = AppTheme.TextPrimary,
            Font        = new Font("Segoe UI", 12f),
            BorderStyle = BorderStyle.None,
            ScrollBars  = RichTextBoxScrollBars.Vertical,
            WordWrap    = true,
            DetectUrls  = false,
        };

        _aiInput = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.None,
            PlaceholderText = "Ask BaumAI…",
        };
        _aiInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                _ = OnAiSendAsync();
            }
        };

        _aiMic = MakeFlatButton("MIC", AppTheme.BgCard, 42, 38);
        _aiMic.Click += async (_, _) => await OnAiMicClickAsync();

        _aiSend = MakeFlatButton("Send", AppTheme.Accent, 72, 38);
        _aiSend.Click += async (_, _) => await OnAiSendAsync();

        _aiPanel.Controls.AddRange(new Control[] { _aiHistory, _aiInput, _aiMic, _aiSend });

        // ── ChatGPT panel ─────────────────────────────────────────────────────
        _chatGptPanel = new Panel { BackColor = Color.Transparent, Visible = false };

        _chatGptHistory = new RichTextBox
        {
            ReadOnly    = true,
            BackColor   = AppTheme.BgCard,
            ForeColor   = AppTheme.TextPrimary,
            Font        = new Font("Segoe UI", 12f),
            BorderStyle = BorderStyle.None,
            ScrollBars  = RichTextBoxScrollBars.Vertical,
            WordWrap    = true,
            DetectUrls  = false,
        };

        _chatGptInput = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.None,
            PlaceholderText = "Ask ChatGPT…",
        };
        _chatGptInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                _ = OnChatGptSendAsync();
            }
        };

        _chatGptMic = MakeFlatButton("MIC", AppTheme.BgCard, 42, 38);
        _chatGptMic.Click += async (_, _) => await OnMicClickAsync(_chatGptInput, _chatGptMic);

        _chatGptSend = MakeFlatButton("Send", AppTheme.Accent, 72, 38);
        _chatGptSend.Click += async (_, _) => await OnChatGptSendAsync();

        _chatGptPanel.Controls.AddRange(new Control[] { _chatGptHistory, _chatGptInput, _chatGptMic, _chatGptSend });

        // PC performance panel
        _pcPanel = new Panel { BackColor = Color.Transparent, Visible = false };

        // Google Calendar panel
        _calendarPanel = new GoogleCalendarPanel(calSvc) { Visible = false };

        // App shortcuts panel
        _appsPanel = new AppShortcutsPanel { Visible = false };

        // Audio Fun soundboard panel
        if (soundboardSvc != null)
        {
            _funPanel = new SoundboardPanel(soundboardSvc) { Visible = false };
            _funPanel.SetupRequested += () => SoundboardSetupRequested?.Invoke();
        }
        else
            HideTab(_tabFun, true);

        // ── Status panel ──────────────────────────────────────────────────────
        _statusUrl    = statusUrl ?? "";
        _statusWebView = new WebView2
        {
            // Do NOT set Visible = false here — the control must be visible within
            // its parent panel so WinForms creates its HWND when the panel shows.
            // Parent panel (_statusPanel) visibility controls whether the tab is shown.
            DefaultBackgroundColor = AppTheme.BgPanel,
        };
        _statusPanel = new Panel { BackColor = Color.Transparent, Visible = false };
        _statusPanel.Controls.Add(_statusWebView);

        // ── Home Assistant panel ───────────────────────────────────────────────
        _haPanel = new Panel { BackColor = Color.Transparent, AutoScroll = true, Visible = false };
        BuildHaPanel();

        // ── Add everything ────────────────────────────────────────────────────
        Controls.AddRange(new Control[]
        {
            _statusLabel, _connectButton, _refreshButton, _micButton, _streamButton,
            _memberListPanel, _chatBox,
            _tabDiscord, _tabAi, _tabChatGpt, _tabPc, _tabCalendar, _tabHa, _tabApps, _tabStatus, _tabFun,
            _aiPanel, _chatGptPanel, _pcPanel, _calendarPanel, _haPanel, _appsPanel, _statusPanel,
        });
        if (_funPanel != null) Controls.Add(_funPanel);

        if (configured)
            HandleCreated += (_, _) => BeginInvoke(OnConnectClick, this, EventArgs.Empty);

        // Pre-initialize the WebView2 as soon as the panel has a window handle
        // so it's ready before the user ever clicks the Status tab.
        if (!string.IsNullOrWhiteSpace(_statusUrl))
            HandleCreated += (_, _) => BeginInvoke(async () => await EnsureWebView2InitAsync());

        _discord.ConnectionStateChanged += OnConnectionChanged;
        _discord.VoiceStateChanged      += OnVoiceStateChanged;
        _discord.MicMuteChanged         += OnMicMuteChanged;
        _discord.MessageReceived        += OnMessageReceived;
        _discord.GuildChanged           += OnGuildChanged;
        _discord.StreamingStateChanged  += OnStreamingStateChanged;

        Resize += (_, _) => LayoutAll();
        LayoutAll();
    }

    // ── Layout ────────────────────────────────────────────────────────────────

    private void LayoutAll()
    {
        int w  = ClientSize.Width;
        int h  = ClientSize.Height;
        int x  = 16;
        int cw = w - 32;

        // Tab buttons — only position visible tabs (hidden ones are suppressed)
        {
            int tx = x;
            var tabDefs = new (Button btn, int width)[]
            {
                (_tabDiscord,  84), (_tabAi,      80), (_tabChatGpt, 84),
                (_tabPc,       80), (_tabCalendar, 90), (_tabHa,     102), (_tabApps, 62), (_tabStatus, 68), (_tabFun, 92),
            };

            // At 1920 wide the full set of tabs is wider than the panel — shrink to fit
            var   shown = tabDefs.Where(t => !_hiddenTabs.Contains(t.btn)).ToArray();
            int   gaps  = 6 * Math.Max(0, shown.Length - 1);
            float scale = Math.Min(1f, (float)Math.Max(1, cw - gaps) / Math.Max(1, shown.Sum(t => t.width)));
            var   font  = scale < 1f ? AppTheme.FontButton : AppTheme.FontPanelSub;
            foreach (var (btn, width) in shown)
            {
                int bw = (int)(width * scale);
                btn.Font = font;
                btn.SetBounds(tx, 8, bw, 38);
                tx += bw + 6;
            }
        }

        // Discord controls
        _statusLabel   .SetBounds(x, TabBarH + 6,  cw, 20);
        _connectButton .SetBounds(x, TabBarH + 28, 180, 34);
        _refreshButton .SetBounds(x, TabBarH + 28, 120, 34);
        _memberListPanel.SetBounds(x, VoiceListY,  cw, VoiceListH);

        int chatH = Math.Max(60, h - 60 - ChatY);
        _chatBox.SetBounds(x, ChatY, cw, chatH);

        int by = h - 52;
        _micButton   .SetBounds(x,       by, 170, 40);
        _streamButton.SetBounds(x + 178, by, 190, 40);

        // AI / ChatGPT / PC / Calendar / HA / Apps / Status panels
        _aiPanel       .SetBounds(0, TabBarH, w, h - TabBarH);
        _chatGptPanel  .SetBounds(0, TabBarH, w, h - TabBarH);
        _pcPanel       .SetBounds(0, TabBarH, w, h - TabBarH);
        _calendarPanel .SetBounds(0, TabBarH, w, h - TabBarH);
        _haPanel       .SetBounds(0, TabBarH, w, h - TabBarH);
        _appsPanel     .SetBounds(0, TabBarH, w, h - TabBarH);
        _statusPanel   .SetBounds(0, TabBarH, w, h - TabBarH);
        _funPanel     ?.SetBounds(0, TabBarH, w, h - TabBarH);
        _statusWebView .SetBounds(0, 0, w, h - TabBarH);
        LayoutPcPanel();

        const int inputH = 38, sendW = 80, micW = 42, pad = 8;
        int aiW = Math.Max(1, w);
        int aiH = Math.Max(1, h - TabBarH);

        _aiHistory.SetBounds(pad, pad, aiW - pad * 2, aiH - inputH - pad * 3);
        _aiInput  .SetBounds(pad, aiH - inputH - pad, aiW - sendW - micW - pad * 2 - 8, inputH);
        _aiMic    .SetBounds(aiW - sendW - micW - pad - 4, aiH - inputH - pad, micW, inputH);
        _aiSend   .SetBounds(aiW - sendW - pad, aiH - inputH - pad, sendW, inputH);

        _chatGptHistory.SetBounds(pad, pad, aiW - pad * 2, aiH - inputH - pad * 3);
        _chatGptInput  .SetBounds(pad, aiH - inputH - pad, aiW - sendW - micW - pad * 2 - 8, inputH);
        _chatGptMic    .SetBounds(aiW - sendW - micW - pad - 4, aiH - inputH - pad, micW, inputH);
        _chatGptSend   .SetBounds(aiW - sendW - pad, aiH - inputH - pad, sendW, inputH);

        RebuildMemberList();
    }

    // ── Tab switching ─────────────────────────────────────────────────────────

    private void SwitchTab(ActiveTab tab)
    {
        _activeTab = tab;
        bool discord  = tab == ActiveTab.Discord;
        bool ai       = tab == ActiveTab.Ai;
        bool gpt      = tab == ActiveTab.ChatGpt;
        bool pc       = tab == ActiveTab.Pc;
        bool calendar = tab == ActiveTab.Calendar;
        bool ha       = tab == ActiveTab.Ha;
        bool apps     = tab == ActiveTab.Apps;
        bool status   = tab == ActiveTab.Status;
        bool fun      = tab == ActiveTab.Fun;

        _aiPanel       .Visible = ai;
        _chatGptPanel  .Visible = gpt;
        _pcPanel       .Visible = pc;
        _calendarPanel .Visible = calendar;
        _haPanel       .Visible = ha;
        _appsPanel     .Visible = apps;
        _statusPanel   .Visible = status;
        if (_funPanel != null) _funPanel.Visible = fun;

        bool connected = _connState == DiscordConnectionState.Connected;
        _statusLabel    .Visible = discord;
        _connectButton  .Visible = discord && !connected;
        _refreshButton  .Visible = discord && connected;
        _memberListPanel.Visible = discord;
        _chatBox        .Visible = discord;
        _micButton      .Visible = discord && connected;
        _streamButton   .Visible = discord && connected;

        foreach (var (btn, active) in new[]
        {
            (_tabDiscord,  discord),
            (_tabAi,       ai),
            (_tabChatGpt,  gpt),
            (_tabPc,       pc),
            (_tabCalendar, calendar),
            (_tabHa,       ha),
            (_tabApps,     apps),
            (_tabStatus,   status),
            (_tabFun,      fun),
        })
        {
            btn.BackColor = active ? AppTheme.BgCard     : Color.Transparent;
            btn.ForeColor = active ? AppTheme.TextPrimary : AppTheme.TextMuted;
        }

        if (ai && !_aiWelcomed)
        {
            _aiWelcomed = true;
            if (_aiSvc.IsConfigured)
                AppendAiMessage("System", "Ready. Press MIC and talk, or type a message.", AppTheme.Success);
            else
                ShowAiNotConfigured();
        }

        if (gpt && !_chatGptWelcomed)
        {
            _chatGptWelcomed = true;
            if (_chatGptSvc == null || !_chatGptSvc.IsConfigured)
                AppendChatGptMessage("System",
                    "ChatGPT is not configured.\n" +
                    "Edit chatgpt-config.json next to the exe:\n" +
                    "  • apiKey — your OpenAI API key\n" +
                    "  • model  — e.g. gpt-4o, gpt-4o-mini, gpt-3.5-turbo\n" +
                    "Then restart BaumDash.",
                    AppTheme.Warning);
            else
                AppendChatGptMessage("System",
                    $"Ready — using model \"{_chatGptSvc.Model}\".",
                    AppTheme.Success);
        }

        if (pc)
        {
            if (_pcTimer == null)
            {
                var snap = _pcSvc.GetSnapshot();
                BuildPcControls(snap);
                _pcTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                _pcTimer.Tick += (_, _) => RefreshPcPanel();
            }
            _pcTimer.Start();
        }
        else
        {
            _pcTimer?.Stop();
        }

        if (calendar && !_calendarLoaded)
        {
            _calendarLoaded = true;
            _ = _calendarPanel.LoadAsync();
        }

        if (ha)
        {
            if (_haTimer == null && _haSvc?.IsConfigured == true)
            {
                _haTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
                _haTimer.Tick += (_, _) => _ = Task.Run(RefreshHaAsync);
            }
            _haTimer?.Start();
            _ = Task.Run(RefreshHaAsync);
        }
        else
        {
            _haTimer?.Stop();
        }

        if (status && !string.IsNullOrWhiteSpace(_statusUrl))
            BeginInvoke(async () => await NavigateStatusAsync(_statusUrl, forceReload: true));

        Invalidate();
    }

    /// <summary>Updates the status page URL at runtime (called after settings save).</summary>
    public void SetStatusUrl(string url)
    {
        _statusUrl = url ?? "";
        if (string.IsNullOrWhiteSpace(_statusUrl)) return;

        // Navigate immediately if the Status tab is already showing,
        // otherwise pre-initialize the WebView2 in the background so it's
        // ready by the time the user clicks the tab.
        BeginInvoke(async () =>
        {
            if (_activeTab == ActiveTab.Status)
                await NavigateStatusAsync(_statusUrl, forceReload: false);
            else
                await EnsureWebView2InitAsync();
        });
    }

    private async Task EnsureWebView2InitAsync()
    {
        try
        {
            if (_statusWebView.CoreWebView2 != null) return;
            if (!_statusWebView.IsHandleCreated) return;

            await _statusWebView.EnsureCoreWebView2Async(null);

            if (_statusWebView.CoreWebView2 != null)
                _statusWebView.CoreWebView2.ServerCertificateErrorDetected += (_, e) =>
                    e.Action = Microsoft.Web.WebView2.Core.CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        }
        catch (Exception ex)
        {
            Services.CrashLogger.Error("WebView2 pre-init failed", ex);
        }
    }

    private async Task NavigateStatusAsync(string url, bool forceReload)
    {
        try
        {
            if (!_statusWebView.IsHandleCreated)
            {
                Services.CrashLogger.Warn($"StatusWebView handle not created — deferring. url={url}");
                return;
            }

            // Normalise URL: fix missing colon (https// → https://) or missing scheme entirely
            if (url.StartsWith("https//", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url[7..];
            else if (url.StartsWith("http//", StringComparison.OrdinalIgnoreCase))
                url = "http://" + url[6..];
            else if (!url.Contains("://"))
                url = "https://" + url;

            if (_statusWebView.CoreWebView2 == null)
            {
                await _statusWebView.EnsureCoreWebView2Async(null);

                if (_statusWebView.CoreWebView2 == null)
                {
                    Services.CrashLogger.Error("EnsureCoreWebView2Async returned but CoreWebView2 is still null");
                    return;
                }

                _statusWebView.CoreWebView2.ServerCertificateErrorDetected += (_, e) =>
                    e.Action = Microsoft.Web.WebView2.Core.CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
            }

            var uri = new Uri(url);
            if (forceReload && _statusWebView.Source == uri)
                _statusWebView.CoreWebView2.Reload();
            else
                _statusWebView.Source = uri;
        }
        catch (Exception ex)
        {
            Services.CrashLogger.Error($"NavigateStatusAsync failed. url={url}", ex);
        }
    }

    // ── Speech-to-text ────────────────────────────────────────────────────────

    private async Task OnMicClickAsync(TextBox inputBox, Button micBtn)
    {
        if (_isListening) return;
        _isListening     = true;
        micBtn.Text      = "●REC";
        micBtn.BackColor = AppTheme.Danger;

        try
        {
            var tcs = new TaskCompletionSource<string?>();

            await Task.Run(() =>
            {
                try
                {
                    using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(
                        System.Globalization.CultureInfo.CurrentCulture);
                    engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
                    engine.SetInputToDefaultAudioDevice();

                    engine.SpeechRecognized   += (_, e) => tcs.TrySetResult(e.Result.Text);
                    engine.RecognizeCompleted += (_, e) => tcs.TrySetResult(e.Result?.Text);
                    engine.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Single);

                    tcs.Task.Wait(TimeSpan.FromSeconds(15));
                    engine.RecognizeAsyncCancel();
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });

            var text = tcs.Task.IsCompletedSuccessfully ? tcs.Task.Result : null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var existing  = inputBox.Text.TrimEnd();
                inputBox.Text = existing.Length > 0 ? $"{existing} {text}" : text;
                inputBox.SelectionStart = inputBox.Text.Length;
            }
        }
        catch { /* microphone unavailable or not configured in Windows speech settings */ }
        finally
        {
            _isListening     = false;
            micBtn.Text      = "MIC";
            micBtn.BackColor = AppTheme.BgCard;
        }
    }

    // ── AI chat ───────────────────────────────────────────────────────────────

    private void ShowAiNotConfigured() =>
        AppendAiMessage("System",
            "BaumAI is not set up yet.\n" +
            "Open Settings → BAUM AI, enter your server URL and pair this PC.",
            AppTheme.Warning);

    private async Task OnAiSendAsync()
    {
        var q = _aiInput.Text.Trim();
        if (string.IsNullOrEmpty(q) || _aiBusy || _aiRecording != null) return;

        if (!_aiSvc.IsConfigured) { ShowAiNotConfigured(); return; }

        _aiInput.Clear();
        SetAiBusy(true);
        try     { await AskAiAsync(q); }
        finally { SetAiBusy(false); }
        if (!IsDisposed) _aiInput.Focus();
    }

    /// <summary>
    /// Records a message, transcribes it and sends it. Recording ends when the
    /// speaker pauses, or when the button is pressed again.
    /// </summary>
    private async Task OnAiMicClickAsync()
    {
        if (_aiRecording != null) { _aiRecording.Cancel(); return; }
        if (_aiBusy || _isListening) return;

        if (!_aiSvc.IsConfigured) { ShowAiNotConfigured(); return; }

        byte[]? wav;
        _isListening     = true;
        _aiRecording     = new CancellationTokenSource();
        _aiSend.Enabled  = false;
        _aiMic.Text      = "●REC";
        _aiMic.BackColor = AppTheme.Danger;
        try
        {
            wav = await VoiceRecorder.RecordAsync(_aiRecording.Token);
        }
        catch (Exception ex)
        {
            CrashLogger.Error("Microphone recording failed", ex);
            AppendAiMessage("Error",
                $"Couldn't record from the microphone: {ex.Message}\n" +
                "Check the Windows input device and microphone privacy settings.",
                AppTheme.Danger);
            return;
        }
        finally
        {
            _aiRecording.Dispose();
            _aiRecording = null;
            _isListening = false;
            if (!IsDisposed)
            {
                _aiMic.Text      = "MIC";
                _aiMic.BackColor = AppTheme.BgCard;
                _aiSend.Enabled  = true;
            }
        }

        SetAiBusy(true);
        try
        {
            var text = wav == null ? "" : await _aiSvc.TranscribeAsync(wav);
            if (text.Length == 0)
                AppendAiMessage("System", "I didn't hear anything. Press MIC to try again.", AppTheme.Warning);
            else
                await AskAiAsync(text);
        }
        catch (Exception ex)
        {
            AppendAiMessage("Error", ex.Message, AppTheme.Danger);
        }
        finally { SetAiBusy(false); }
    }

    private async Task AskAiAsync(string question)
    {
        AppendAiMessage("You", question, AppTheme.Accent);
        try
        {
            AppendAiMessage("BaumAI", await _aiSvc.ChatAsync(question), AppTheme.TextPrimary);
        }
        catch (Exception ex)
        {
            AppendAiMessage("Error", ex.Message, AppTheme.Danger);
        }
    }

    private void SetAiBusy(bool busy)
    {
        _aiBusy = busy;
        if (IsDisposed) return;
        _aiSend.Enabled = !busy;
        _aiMic .Enabled = !busy;
        _aiSend.Text    = busy ? "…" : "Send";
    }

    private async Task OnChatGptSendAsync()
    {
        var q = _chatGptInput.Text.Trim();
        if (string.IsNullOrEmpty(q)) return;

        if (_chatGptSvc == null || !_chatGptSvc.IsConfigured)
        {
            AppendChatGptMessage("System", "ChatGPT not configured — see chatgpt-config.json.", AppTheme.Warning);
            return;
        }

        _chatGptInput.Clear();
        _chatGptSend.Enabled = false;
        _chatGptSend.Text    = "…";
        AppendChatGptMessage("You", q, AppTheme.Accent);

        try
        {
            var answer = await _chatGptSvc.ChatAsync(q);
            AppendChatGptMessage("ChatGPT", answer, AppTheme.TextPrimary);
        }
        catch (Exception ex)
        {
            AppendChatGptMessage("Error", ex.Message, AppTheme.Danger);
        }
        finally
        {
            _chatGptSend.Enabled = true;
            _chatGptSend.Text    = "Send";
            _chatGptInput.Focus();
        }
    }

    private void AppendChatGptMessage(string role, string text, Color color)
    {
        _chatGptHistory.SelectionStart  = _chatGptHistory.TextLength;
        _chatGptHistory.SelectionLength = 0;
        _chatGptHistory.SelectionColor  = color;
        _chatGptHistory.SelectionFont   = AppTheme.FontBold;
        _chatGptHistory.AppendText($"{role}:\n");
        _chatGptHistory.SelectionColor  = AppTheme.TextPrimary;
        _chatGptHistory.SelectionFont   = new Font("Segoe UI", 12f);
        _chatGptHistory.AppendText($"{text}\n\n");
        _chatGptHistory.SelectionStart  = _chatGptHistory.TextLength;
        _chatGptHistory.ScrollToCaret();
    }

    private void AppendAiMessage(string role, string text, Color color)
    {
        if (IsDisposed) return;
        _aiHistory.SelectionStart  = _aiHistory.TextLength;
        _aiHistory.SelectionLength = 0;
        _aiHistory.SelectionColor  = color;
        _aiHistory.SelectionFont   = AppTheme.FontBold;
        _aiHistory.AppendText($"{role}:\n");
        _aiHistory.SelectionColor  = AppTheme.TextPrimary;
        _aiHistory.SelectionFont   = new Font("Segoe UI", 12f);
        _aiHistory.AppendText($"{text}\n\n");
        _aiHistory.SelectionStart  = _aiHistory.TextLength;
        _aiHistory.ScrollToCaret();
    }

    // ── Discord event handlers ────────────────────────────────────────────────

    private void OnConnectionChanged(DiscordConnectionState state)
    {
        if (InvokeRequired) { BeginInvoke(() => OnConnectionChanged(state)); return; }
        _connState = state;
        UpdateStatusLabel();
        if (_activeTab == ActiveTab.Discord)
        {
            bool con = state == DiscordConnectionState.Connected;
            _connectButton.Visible = !con;
            _refreshButton.Visible = con;
            _micButton    .Visible = con;
            _streamButton .Visible = con;
        }
        if (state == DiscordConnectionState.Connected)
        {
            // Apply current service state to buttons immediately (don't wait for events)
            OnMicMuteChanged(_discord.IsMicMuted);
            OnStreamingStateChanged(_discord.IsStreaming);
            PopulateChatHistory(maxMessages: 10);
        }
        Invalidate();
    }

    // Appending text to a ReadOnly RichTextBox triggers a system beep on Windows
    // (EM_REPLACESEL on a read-only control). Temporarily lifting ReadOnly suppresses it.
    private void ChatAppend(Action appendAction)
    {
        _chatBox.ReadOnly = false;
        try   { appendAction(); }
        finally { _chatBox.ReadOnly = true; }
    }

    private void PopulateChatHistory(int maxMessages)
    {
        var recent = _discord.RecentMessages
            .Where(_discord.IsFromShownServer)
            .TakeLast(maxMessages)
            .ToList();
        if (recent.Count == 0) return;

        ChatAppend(() =>
        {
            _chatBox.SelectionStart  = _chatBox.TextLength;
            _chatBox.SelectionLength = 0;
            _chatBox.SelectionColor  = AppTheme.TextMuted;
            _chatBox.AppendText("── Previous messages ──\n");

            foreach (var msg in recent)
            {
                _chatBox.SelectionColor = AppTheme.TextMuted;
                _chatBox.AppendText($"  ");
                _chatBox.SelectionColor = AppTheme.Accent;
                _chatBox.AppendText($"{msg.Author}: ");
                _chatBox.SelectionColor = AppTheme.TextPrimary;
                _chatBox.AppendText($"{msg.Content}\n");
            }

            _chatBox.SelectionColor = AppTheme.TextMuted;
            _chatBox.AppendText("────────────────────────\n");
            _chatBox.SelectionStart = _chatBox.TextLength;
            _chatBox.ScrollToCaret();
        });
    }

    private void UpdateStatusLabel()
    {
        _statusLabel.Text = _connState switch
        {
            DiscordConnectionState.Connecting => "Connecting…",
            DiscordConnectionState.Connected  => string.IsNullOrEmpty(_discord.DisplayServerName)
                                                    ? "Connected"
                                                    : $"● {_discord.DisplayServerName}",
            DiscordConnectionState.Error      => "Failed – Discord not running?",
            _                                 => "Not connected",
        };
        _statusLabel.ForeColor = _connState switch
        {
            DiscordConnectionState.Connected  => AppTheme.Success,
            DiscordConnectionState.Error      => AppTheme.Danger,
            DiscordConnectionState.Connecting => AppTheme.Warning,
            _                                 => AppTheme.TextMuted,
        };
    }

    private void OnVoiceStateChanged(List<DiscordMember> members)
    {
        if (InvokeRequired) { BeginInvoke(() => OnVoiceStateChanged(members)); return; }
        _members = members;
        // Reset manual streaming flag when we leave the voice channel
        if (members.Count == 0 && _manualStreaming)
        {
            _manualStreaming = false;
            ApplyStreamingVisual(false);
        }
        RebuildMemberList();
        Invalidate();
    }

    private void OnMicMuteChanged(bool muted)
    {
        if (InvokeRequired) { BeginInvoke(() => OnMicMuteChanged(muted)); return; }
        _micButton.Text      = muted ? "🔇  DISCORD MUTED" : "🎙  DISCORD MUTE";
        _micButton.BackColor = muted ? AppTheme.Accent     : AppTheme.BgCard;
        _micButton.ForeColor = muted ? Color.White         : AppTheme.TextMuted;
        _micButton.FlatAppearance.MouseOverBackColor =
            muted ? AppTheme.AccentHover : AppTheme.BgPanel;
    }

    private void OnGuildChanged(string? guildName)
    {
        if (InvokeRequired) { BeginInvoke(() => OnGuildChanged(guildName)); return; }
        UpdateStatusLabel();
        Invalidate();
    }

    private void OnStreamingStateChanged(bool streaming)
    {
        if (InvokeRequired) { BeginInvoke(() => OnStreamingStateChanged(streaming)); return; }
        _manualStreaming = streaming;
        ApplyStreamingVisual(streaming);
    }

    private void ApplyStreamingVisual(bool streaming)
    {
        _streamButton.Text      = streaming ? "🔴  STREAMING"         : "📺  STREAM IN DISCORD";
        _streamButton.BackColor = streaming ? AppTheme.Accent          : AppTheme.BgCard;
        _streamButton.ForeColor = streaming ? Color.White               : AppTheme.TextMuted;
        _streamButton.FlatAppearance.MouseOverBackColor =
            streaming ? AppTheme.AccentHover : AppTheme.BgPanel;
    }

    private void OnMessageReceived(DiscordMessage msg)
    {
        if (InvokeRequired) { BeginInvoke(() => OnMessageReceived(msg)); return; }

        if (!_discord.IsFromShownServer(msg)) return;

        ChatAppend(() =>
        {
            _chatBox.SelectionStart  = _chatBox.TextLength;
            _chatBox.SelectionLength = 0;
            _chatBox.SelectionColor  = AppTheme.TextMuted;
            _chatBox.AppendText($"[{DateTime.Now:HH:mm}] ");
            _chatBox.SelectionColor = AppTheme.Accent;
            _chatBox.AppendText($"{msg.Author}: ");
            _chatBox.SelectionColor = AppTheme.TextPrimary;
            _chatBox.AppendText($"{msg.Content}\n");

            const int maxLines = 200;
            var lines = _chatBox.Lines;
            if (lines.Length > maxLines)
            {
                _chatBox.Select(0, _chatBox.GetFirstCharIndexFromLine(lines.Length - maxLines));
                _chatBox.SelectedText = "";
            }

            _chatBox.SelectionStart = _chatBox.TextLength;
            _chatBox.ScrollToCaret();
        });
    }

    // ── Member list ───────────────────────────────────────────────────────────

    private void RebuildMemberList()
    {
        _memberListPanel.SuspendLayout();
        _memberListPanel.Controls.Clear();
        int y = 0;
        foreach (var m in _members)
        {
            var row = new MemberRowPanel(m)
                { Left = 0, Top = y, Width = Math.Max(_memberListPanel.ClientSize.Width, 100) };
            _memberListPanel.Controls.Add(row);
            y += row.Height;
        }
        _memberListPanel.ResumeLayout(true);
    }

    // ── Button handlers ───────────────────────────────────────────────────────

    private async void OnConnectClick(object? sender, EventArgs e)
    {
        _connectButton.Enabled = false;
        _connectButton.Text    = "Connecting…";
        try { await _discord.ConnectAsync(); }
        catch { }
        finally
        {
            if (_connState != DiscordConnectionState.Connected)
            {
                _connectButton.Enabled = true;
                _connectButton.Text    = "Connect to Discord";
            }
        }
    }

    private void OnMicClick(object? sender, EventArgs e) =>
        Task.Run(NativeMethods.ToggleDiscordMute);

    private void OnStreamClick(object? sender, EventArgs e)
    {
        // Discord's local RPC doesn't expose Go Live state, so toggle manually.
        _manualStreaming = !_manualStreaming;
        ApplyStreamingVisual(_manualStreaming);

        // Focus Discord so the user can start/stop the stream there.
        try
        {
            var proc = System.Diagnostics.Process.GetProcessesByName("Discord").FirstOrDefault();
            if (proc != null) NativeMethods.SetForegroundWindow(proc.MainWindowHandle);
        }
        catch { }
    }

    // ── Painting ──────────────────────────────────────────────────────────────

    protected override void OnPaintBackground(PaintEventArgs e)
        => AppTheme.PaintBackground(e.Graphics, this, AppTheme.BgPanel);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int x = 16, w = ClientSize.Width - 32;

        using var sepPen    = new Pen(AppTheme.Border);
        using var mutedBrush = new SolidBrush(AppTheme.TextMuted);

        // Separator below tab bar
        g.DrawLine(sepPen, x, TabBarH, x + w, TabBarH);

        if (_activeTab == ActiveTab.Discord)
        {
            // Voice members header
            if (_members.Count > 0 || _connState == DiscordConnectionState.Connected)
            {
                using var secBrush = new SolidBrush(AppTheme.TextSecondary);
                g.DrawString($"VOICE MEMBERS  ({_members.Count})",
                    AppTheme.FontPanelHeader, secBrush, x, VoiceListY - 18);
            }

            // Chat section
            g.DrawLine(sepPen, x, ChatHeaderY - 2, x + w, ChatHeaderY - 2);
            g.DrawString("MESSAGES", AppTheme.FontPanelHeader, mutedBrush, x, ChatHeaderY + 2);

            // Bottom separator above buttons
            g.DrawLine(sepPen, x, ClientSize.Height - 60, x + w, ClientSize.Height - 60);
        }
        else if (_activeTab == ActiveTab.Ai || _activeTab == ActiveTab.ChatGpt)
        {
            // Separator above input row
            int aiSepY = ClientSize.Height - 54;
            g.DrawLine(sepPen, x, aiSepY, x + w, aiSepY);
        }
    }

    // ── PC Performance ────────────────────────────────────────────────────────

    private void BuildPcControls(PcSnapshot snap)
    {
        _pcPanel.Controls.Clear();
        _pcMeters.Clear();

        // [0] CPU
        var cpu = new PerfMeter("CPU", GetBarColor(snap.CpuPercent));
        cpu.Update(snap.CpuPercent, FormatCpuLabel(snap));
        _pcMeters.Add(cpu);

        // [1] RAM
        var ram = new PerfMeter("MEMORY", AppTheme.Accent);
        ram.Update(snap.RamPercent, $"{snap.RamUsedGb:F1} / {snap.RamTotalGb:F0} GB");
        _pcMeters.Add(ram);

        // [2] GPU utilisation — label shows model name if known
        var gpu = new PerfMeter(GpuSectionLabel(snap.GpuName), GetBarColor(snap.GpuPercent));
        gpu.Update(snap.GpuPercent, FormatGpuLabel(snap));
        _pcMeters.Add(gpu);

        // [3] GPU VRAM
        int gpuMemPct = snap.GpuMemTotalGb > 0 ? (int)(snap.GpuMemUsedGb / snap.GpuMemTotalGb * 100) : 0;
        string gpuMemLabel = snap.GpuMemTotalGb > 0
            ? $"{snap.GpuMemUsedGb:F1} / {snap.GpuMemTotalGb:F0} GB"
            : $"{snap.GpuMemUsedGb:F1} GB";
        var gpuMem = new PerfMeter("GPU VRAM", AppTheme.Accent);
        gpuMem.Update(gpuMemPct, gpuMemLabel);
        _pcMeters.Add(gpuMem);

        // [4] Network
        double netMb = snap.NetBytesPerSec / (1024.0 * 1024);
        var net = new PerfMeter("NETWORK", AppTheme.TextSecondary);
        net.Update((int)Math.Min(netMb, 100), $"{netMb:F1} MB/s");
        _pcMeters.Add(net);

        // [5] Disk I/O activity
        var diskIo = new PerfMeter("DISK I/O", GetBarColor(snap.DiskActivityPercent));
        diskIo.Update(snap.DiskActivityPercent, $"{snap.DiskActivityPercent:F0}%");
        _pcMeters.Add(diskIo);

        // [6+] Drive space
        foreach (var d in snap.Drives)
        {
            var dm = new PerfMeter($"DISK  {d.Name}", AppTheme.TextSecondary);
            dm.Update(d.Percent, $"{d.UsedGb:F0} / {d.TotalGb:F0} GB");
            _pcMeters.Add(dm);
        }

        _pcInfoLabel = new Label
        {
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            Font      = AppTheme.FontSmall,
            AutoSize  = false,
            Text      = FormatPcInfo(snap),
        };

        // ── Bluetooth battery section ──────────────────────────────────────
        _btMeters.Clear();
        _btHeader = null;
        _btSep    = null;
        _lastBtCount = snap.BtDevices?.Count ?? 0;

        if (snap.BtDevices != null && snap.BtDevices.Count > 0)
        {
            _btHeader = MakeHaSectionLabel("BLUETOOTH");
            _btSep    = new Panel { BackColor = AppTheme.Border };
            foreach (var bt in snap.BtDevices)
            {
                var bm = new PerfMeter($"BT  {bt.Name}", GetBatteryColor(bt.BatteryPercent));
                bm.Update(Math.Max(bt.BatteryPercent, 0),
                           bt.BatteryPercent >= 0 ? $"{bt.BatteryPercent}%" : "N/A");
                _btMeters.Add(bm);
            }
        }

        foreach (var m in _pcMeters) _pcPanel.Controls.Add(m);
        if (_btHeader != null) _pcPanel.Controls.Add(_btHeader);
        if (_btSep    != null) _pcPanel.Controls.Add(_btSep);
        foreach (var m in _btMeters) _pcPanel.Controls.Add(m);
        _pcPanel.Controls.Add(_pcInfoLabel);
        LayoutPcPanel();
    }

    private void RefreshPcPanel()
    {
        if (_pcMeters.Count == 0) return;
        var snap = _pcSvc.GetSnapshot();

        // Rebuild everything if BT device count changed
        int btCount = snap.BtDevices?.Count ?? 0;
        if (btCount != _lastBtCount)
        {
            BuildPcControls(snap);
            return;
        }

        // [0] CPU
        _pcMeters[0].BarColor = GetBarColor(snap.CpuPercent);
        _pcMeters[0].Update(snap.CpuPercent, FormatCpuLabel(snap));

        // [1] RAM
        if (_pcMeters.Count > 1)
            _pcMeters[1].Update(snap.RamPercent, $"{snap.RamUsedGb:F1} / {snap.RamTotalGb:F0} GB");

        // [2] GPU utilisation
        if (_pcMeters.Count > 2)
        {
            _pcMeters[2].BarColor = GetBarColor(snap.GpuPercent);
            _pcMeters[2].Update(snap.GpuPercent, FormatGpuLabel(snap));
        }

        // [3] GPU VRAM
        if (_pcMeters.Count > 3)
        {
            int gpuMemPct = snap.GpuMemTotalGb > 0 ? (int)(snap.GpuMemUsedGb / snap.GpuMemTotalGb * 100) : 0;
            string gpuMemLabel = snap.GpuMemTotalGb > 0
                ? $"{snap.GpuMemUsedGb:F1} / {snap.GpuMemTotalGb:F0} GB"
                : $"{snap.GpuMemUsedGb:F1} GB";
            _pcMeters[3].Update(gpuMemPct, gpuMemLabel);
        }

        // [4] Network
        if (_pcMeters.Count > 4)
        {
            double netMb = snap.NetBytesPerSec / (1024.0 * 1024);
            _pcMeters[4].Update((int)Math.Min(netMb, 100), $"{netMb:F1} MB/s");
        }

        // [5] Disk I/O
        if (_pcMeters.Count > 5)
        {
            _pcMeters[5].BarColor = GetBarColor(snap.DiskActivityPercent);
            _pcMeters[5].Update(snap.DiskActivityPercent, $"{snap.DiskActivityPercent:F0}%");
        }

        // [6+] Drive space
        for (int i = 0; i < snap.Drives.Count && i + 6 < _pcMeters.Count; i++)
        {
            var d = snap.Drives[i];
            _pcMeters[i + 6].Update(d.Percent, $"{d.UsedGb:F0} / {d.TotalGb:F0} GB");
        }

        if (_pcInfoLabel != null)
            _pcInfoLabel.Text = FormatPcInfo(snap);

        // BT battery
        if (snap.BtDevices != null)
        {
            for (int i = 0; i < snap.BtDevices.Count && i < _btMeters.Count; i++)
            {
                var bt = snap.BtDevices[i];
                _btMeters[i].BarColor = GetBatteryColor(bt.BatteryPercent);
                _btMeters[i].Update(Math.Max(bt.BatteryPercent, 0),
                                    bt.BatteryPercent >= 0 ? $"{bt.BatteryPercent}%" : "N/A");
            }
        }
    }

    private void LayoutPcPanel()
    {
        if (_pcMeters.Count == 0) return;
        int x = 16, cw = Math.Max(1, _pcPanel.Width - 32);
        int y = 8;
        foreach (var m in _pcMeters)
        {
            m.SetBounds(x, y, cw, m.Height);
            y += m.Height + 4;
        }
        if (_btMeters.Count > 0)
        {
            y += 8;
            _btHeader?.SetBounds(x, y, cw, 18); y += 22;
            _btSep   ?.SetBounds(x, y, cw, 1);  y += 8;
            foreach (var m in _btMeters)
            {
                m.SetBounds(x, y, cw, m.Height);
                y += m.Height + 4;
            }
        }
        _pcInfoLabel?.SetBounds(x, y + 8, cw, 40);
    }

    private static Color GetBarColor(double pct) =>
        pct >= 90 ? AppTheme.Danger  :
        pct >= 70 ? AppTheme.Warning :
        AppTheme.Success;

    private static Color GetBatteryColor(int pct) =>
        pct < 0  ? AppTheme.TextMuted :
        pct <= 20 ? AppTheme.Danger   :
        pct <= 40 ? AppTheme.Warning  :
        AppTheme.Success;

    private static string FormatCpuLabel(PcSnapshot snap)
    {
        string pct = $"{snap.CpuPercent:F0}%";
        return snap.CpuTempC >= 0
            ? $"{pct}  ·  {snap.CpuTempC:F0}°C"
            : pct;
    }

    private static string FormatGpuLabel(PcSnapshot snap)
    {
        string pct = $"{snap.GpuPercent:F0}%";
        return snap.GpuTempC >= 0
            ? $"{pct}  ·  {snap.GpuTempC:F0}°C"
            : pct;
    }

    /// <summary>GPU section label: "GPU" or "GPU  AMD Radeon RX 9070 XT" (truncated at 32 chars).</summary>
    private static string GpuSectionLabel(string gpuName)
    {
        if (string.IsNullOrWhiteSpace(gpuName)) return "GPU";
        string name = gpuName.Length > 32 ? gpuName[..32].TrimEnd() : gpuName;
        return $"GPU  {name}";
    }

    private static string FormatPcInfo(PcSnapshot snap)
    {
        var up = snap.Uptime;
        string upStr = up.TotalDays >= 1
            ? $"{(int)up.TotalDays}d {up.Hours}h {up.Minutes}m"
            : $"{up.Hours}h {up.Minutes}m {up.Seconds}s";
        return $"Processes: {snap.ProcessCount}     Uptime: {upStr}";
    }

    // ── Home Assistant ────────────────────────────────────────────────────────

    private void BuildHaPanel()
    {
        if (_haSvc?.IsConfigured != true)
        {
            var lbl = new Label
            {
                Text      = "Home Assistant is not configured.\nEdit ha-config.json next to the exe.",
                Font      = AppTheme.FontLabel,
                ForeColor = AppTheme.TextMuted,
                BackColor = Color.Transparent,
                AutoSize  = false,
                TextAlign = ContentAlignment.TopLeft,
            };
            lbl.SetBounds(16, 16, 400, 60);
            _haPanel.Controls.Add(lbl);
            return;
        }

        int x = 16, y = 12;
        int w = 400; // will be re-laid out on resize; use a reasonable default

        if (_haSvc.Config.Sensors.Count > 0)
        {
            _haSensorsHeader = MakeHaSectionLabel("SENSORS");
            _haSensorsHeader.SetBounds(x, y, w, 18);
            _haPanel.Controls.Add(_haSensorsHeader);
            y += 22;
            _haSensorsSep = new Panel { BackColor = AppTheme.Border };
            _haSensorsSep.SetBounds(x, y, w, 1);
            _haPanel.Controls.Add(_haSensorsSep);
            y += 9;
        }

        foreach (var sensor in _haSvc.Config.Sensors)
        {
            var lbl = new Label
            {
                Text      = $"{sensor.Name}: …",
                Font      = new Font("Segoe UI", 13f),
                ForeColor = AppTheme.TextPrimary,
                BackColor = Color.Transparent,
                AutoSize  = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Tag       = sensor,
            };
            lbl.SetBounds(x, y, w, 30);
            _haSensorLabels.Add(lbl);
            _haPanel.Controls.Add(lbl);
            y += 32;
        }

        if (_haSensorLabels.Count > 0) y += 12;

        if (_haSvc.Config.Lights.Count > 0)
        {
            _haLightsHeader = MakeHaSectionLabel("LIGHTS");
            _haLightsHeader.SetBounds(x, y, w, 18);
            _haPanel.Controls.Add(_haLightsHeader);
            y += 22;
            _haLightsSep = new Panel { BackColor = AppTheme.Border };
            _haLightsSep.SetBounds(x, y, w, 1);
            _haPanel.Controls.Add(_haLightsSep);
            y += 9;
        }

        _haLightsFlow = new FlowLayoutPanel
        {
            BackColor    = Color.Transparent,
            WrapContents = true,
            AutoSize     = true,
            Margin       = new Padding(0),
            Padding      = new Padding(0),
        };
        _haLightsFlow.SetBounds(x, y, w, 1);
        _haPanel.Controls.Add(_haLightsFlow);

        foreach (var light in _haSvc.Config.Lights)
        {
            var btn = MakeHaSquareButton($"💡\n{light.Name}");
            var eid = light.Id;
            btn.Click += async (_, _) =>
            {
                try
                {
                    await _haSvc.ToggleLightAsync(eid);
                    await Task.Delay(400);
                    await RefreshHaLightAsync(btn, eid);
                }
                catch { }
            };
            _haLightButtons.Add((btn, eid));
            _haLightsFlow.Controls.Add(btn);
        }
        y += 96 + 12; // initial estimate; LayoutHaPanel corrects this

        if (_haSvc.Config.Switches.Count > 0)
        {
            _haSwitchesHeader = MakeHaSectionLabel("SWITCHES");
            _haSwitchesHeader.SetBounds(x, y, w, 18);
            _haPanel.Controls.Add(_haSwitchesHeader);
            y += 22;
            _haSwitchesSep = new Panel { BackColor = AppTheme.Border };
            _haSwitchesSep.SetBounds(x, y, w, 1);
            _haPanel.Controls.Add(_haSwitchesSep);
            y += 9;
        }

        _haSwitchesFlow = new FlowLayoutPanel
        {
            BackColor    = Color.Transparent,
            WrapContents = true,
            AutoSize     = true,
            Margin       = new Padding(0),
            Padding      = new Padding(0),
        };
        _haSwitchesFlow.SetBounds(x, y, w, 1);
        _haPanel.Controls.Add(_haSwitchesFlow);

        foreach (var sw in _haSvc.Config.Switches)
        {
            var btn = MakeHaSquareButton($"🔌\n{sw.Name}");
            var eid = sw.Id;
            btn.Click += async (_, _) =>
            {
                try
                {
                    await _haSvc.ToggleSwitchAsync(eid);
                    await Task.Delay(400);
                    await RefreshHaSwitchAsync(btn, eid);
                }
                catch { }
            };
            _haSwitchButtons.Add((btn, eid));
            _haSwitchesFlow.Controls.Add(btn);
        }

        _haPanel.Resize += (_, _) => LayoutHaPanel();
    }

    private void LayoutHaPanel()
    {
        int x = 16, w = Math.Max(100, _haPanel.ClientSize.Width - 32);
        int y = 12;

        if (_haSensorsHeader != null)
        {
            _haSensorsHeader.SetBounds(x, y, w, 18); y += 22;
            _haSensorsSep?.SetBounds(x, y, w, 1);    y += 9;
        }
        foreach (var lbl in _haSensorLabels)
        {
            lbl.SetBounds(x, y, w, 30);
            y += 32;
        }
        if (_haSensorLabels.Count > 0) y += 12;

        if (_haLightsHeader != null)
        {
            _haLightsHeader.SetBounds(x, y, w, 18); y += 22;
            _haLightsSep?.SetBounds(x, y, w, 1);    y += 9;
        }
        if (_haLightsFlow != null)
        {
            var fh = _haLightsFlow.GetPreferredSize(new Size(w, 0)).Height;
            _haLightsFlow.SetBounds(x, y, w, Math.Max(fh, 1));
            y += fh + 12;
        }

        if (_haSwitchesHeader != null)
        {
            _haSwitchesHeader.SetBounds(x, y, w, 18); y += 22;
            _haSwitchesSep?.SetBounds(x, y, w, 1);    y += 9;
        }
        if (_haSwitchesFlow != null)
        {
            var fh = _haSwitchesFlow.GetPreferredSize(new Size(w, 0)).Height;
            _haSwitchesFlow.SetBounds(x, y, w, Math.Max(fh, 1));
            y += fh;
        }
    }

    private static Label MakeHaSectionLabel(string title) => new()
    {
        Text      = title,
        Font      = AppTheme.FontSectionHeader,
        ForeColor = AppTheme.TextMuted,
        BackColor = Color.Transparent,
        AutoSize  = false,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private async Task RefreshHaAsync()
    {
        if (_haSvc == null) return;
        bool anySuccess = false;

        for (int i = 0; i < _haSvc.Config.Sensors.Count && i < _haSensorLabels.Count; i++)
        {
            var sensor        = _haSvc.Config.Sensors[i];
            var (state, unit) = await _haSvc.GetSensorAsync(sensor.Id);
            if (state != "?") anySuccess = true;
            var text  = state == "?" ? $"{sensor.Name}: –" : $"{sensor.Name}: {state}{unit}";
            var color = GetSensorColour(sensor.Name, state, _haSvc.Config.SensorThresholds);
            var lbl   = _haSensorLabels[i];
            if (lbl.InvokeRequired) lbl.BeginInvoke(() => { lbl.Text = text; lbl.ForeColor = color; });
            else                    { lbl.Text = text; lbl.ForeColor = color; }
        }

        for (int i = 0; i < _haLightButtons.Count; i++)
        {
            var (btn, eid) = _haLightButtons[i];
            await RefreshHaLightAsync(btn, eid);
            anySuccess = true;
        }

        for (int i = 0; i < _haSwitchButtons.Count; i++)
        {
            var (btn, eid) = _haSwitchButtons[i];
            await RefreshHaSwitchAsync(btn, eid);
            anySuccess = true;
        }

        if (_haConnected != anySuccess)
        {
            _haConnected = anySuccess;
            if (InvokeRequired) BeginInvoke(Invalidate);
            else                Invalidate();
        }
    }

    private async Task RefreshHaLightAsync(Button btn, string entityId)
    {
        if (_haSvc == null) return;
        var isOn  = await _haSvc.GetLightStateAsync(entityId);
        var color = isOn ? AppTheme.Accent : AppTheme.BgCard;
        if (btn.InvokeRequired) btn.BeginInvoke(() => btn.BackColor = color);
        else                    btn.BackColor = color;
    }

    private async Task RefreshHaSwitchAsync(Button btn, string entityId)
    {
        if (_haSvc == null) return;
        var isOn  = await _haSvc.GetSwitchStateAsync(entityId);
        var color = isOn ? AppTheme.Accent : AppTheme.BgCard;
        if (btn.InvokeRequired) btn.BeginInvoke(() => btn.BackColor = color);
        else                    btn.BackColor = color;
    }

    /// <summary>
    /// Returns green, red, or the default text colour for a sensor reading.
    /// Matches the first threshold rule whose NameContains is a case-insensitive
    /// substring of <paramref name="sensorName"/>.
    /// </summary>
    private static Color GetSensorColour(
        string sensorName,
        string stateStr,
        IReadOnlyList<WinUIAudioMixer.Models.HaSensorThreshold> thresholds)
    {
        if (thresholds.Count == 0) return AppTheme.TextPrimary;
        if (!double.TryParse(stateStr,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double value))
            return AppTheme.TextPrimary;

        // Check longest (most specific) NameContains first so "Ice Bath" beats "Temp"
        foreach (var t in thresholds.OrderByDescending(t => t.NameContains.Length))
        {
            if (string.IsNullOrEmpty(t.NameContains)) continue;
            if (!sensorName.Contains(t.NameContains, StringComparison.OrdinalIgnoreCase)) continue;
            bool aboveMin = !t.GreenMin.HasValue || value >= t.GreenMin.Value;
            bool belowMax = !t.GreenMax.HasValue || value <= t.GreenMax.Value;
            return (aboveMin && belowMax) ? AppTheme.Success : AppTheme.Danger;
        }
        return AppTheme.TextPrimary;
    }

    private static Button MakeHaButton(string text) => new()
    {
        Text      = text,
        Font      = AppTheme.FontButton,
        BackColor = AppTheme.BgCard,
        ForeColor = Color.White,
        FlatStyle = FlatStyle.Flat,
        Cursor    = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 },
    };

    private static Button MakeHaSquareButton(string text) => new()
    {
        Text      = text,
        Font      = AppTheme.FontSmall,
        BackColor = AppTheme.BgCard,
        ForeColor = Color.White,
        FlatStyle = FlatStyle.Flat,
        Cursor    = Cursors.Hand,
        Size      = new Size(168, 84),
        TextAlign = ContentAlignment.MiddleCenter,
        Margin    = new Padding(4),
        FlatAppearance = { BorderSize = 0 },
    };

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Applies the saved Discord server choice at runtime (called after settings save).</summary>
    public void ApplyServerPreference()
    {
        var preference = DiscordServerPreference.Load();
        if (preference.Id == _discord.PreferredServer.Id) return;

        _discord.PreferredServer = preference;   // raises GuildChanged, which updates the header
        ChatAppend(_chatBox.Clear);
        PopulateChatHistory(maxMessages: int.MaxValue);
    }

    /// <summary>
    /// Shows/hides Discord panel tabs based on the supplied list of names to hide.
    /// Tab names: "Discord", "AI Chat", "ChatGPT", "PC Perf", "Calendar", "Home Asst", "Apps", "Status", "Audio Fun"
    /// </summary>
    public void ApplyTabVisibility(IReadOnlyList<string> hiddenTabs)
    {
        var map = new (string name, Button btn, ActiveTab tab)[]
        {
            ("Discord",   _tabDiscord,  ActiveTab.Discord),
            ("AI Chat",   _tabAi,       ActiveTab.Ai),
            ("ChatGPT",   _tabChatGpt,  ActiveTab.ChatGpt),
            ("PC Perf",   _tabPc,       ActiveTab.Pc),
            ("Calendar",  _tabCalendar, ActiveTab.Calendar),
            ("Home Asst", _tabHa,       ActiveTab.Ha),
            ("Apps",      _tabApps,     ActiveTab.Apps),
            ("Status",    _tabStatus,   ActiveTab.Status),
            ("Audio Fun", _tabFun,      ActiveTab.Fun),
        };

        foreach (var (name, btn, _) in map)
            HideTab(btn, hiddenTabs.Contains(name) || (btn == _tabFun && _funPanel == null));

        // If the active tab was hidden, switch to the first visible tab
        var current = map.FirstOrDefault(m => m.tab == _activeTab);
        if (current != default && _hiddenTabs.Contains(current.btn))
        {
            var first = map.FirstOrDefault(m => !_hiddenTabs.Contains(m.btn));
            if (first != default) SwitchTab(first.tab);
        }

        LayoutAll();
    }

    private void HideTab(Button tab, bool hide)
    {
        tab.Visible = !hide;
        if (hide) _hiddenTabs.Add(tab);
        else      _hiddenTabs.Remove(tab);
    }

    private static Button MakeTabButton(string text, bool active) =>
        new()
        {
            Text      = text,
            Font      = AppTheme.FontPanelSub,
            ForeColor = active ? AppTheme.TextPrimary : AppTheme.TextMuted,
            BackColor = active ? AppTheme.BgCard       : Color.Transparent,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.BgCard },
        };

    private static Button MakeFlatButton(string text, Color bg, int width, int height) =>
        new()
        {
            Text      = text,
            Font      = AppTheme.FontButton,
            BackColor = bg,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(width, height),
            Cursor    = Cursors.Hand,
            FlatAppearance = { BorderSize = 0 },
        };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aiRecording?.Cancel();
            _pcTimer?.Stop();
            _pcTimer?.Dispose();
            _haTimer?.Stop();
            _haTimer?.Dispose();
            _pcSvc.Dispose();
            _statusWebView.Dispose();
            _discord.ConnectionStateChanged -= OnConnectionChanged;
            _discord.VoiceStateChanged      -= OnVoiceStateChanged;
            _discord.MicMuteChanged         -= OnMicMuteChanged;
            _discord.MessageReceived        -= OnMessageReceived;
            _discord.GuildChanged           -= OnGuildChanged;
            _discord.StreamingStateChanged  -= OnStreamingStateChanged;
        }
        base.Dispose(disposing);
    }
}

/// <summary>Double-buffered panel that paints a single Discord voice member row.</summary>
internal sealed class MemberRowPanel : Panel
{
    private readonly DiscordMember _member;

    public MemberRowPanel(DiscordMember member)
    {
        _member   = member;
        Height    = 44;
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Green row highlight when speaking
        if (_member.IsSpeaking)
        {
            using var glow = new SolidBrush(Color.FromArgb(35, AppTheme.Success.R, AppTheme.Success.G, AppTheme.Success.B));
            g.FillRectangle(glow, 0, 0, Width, Height);
        }

        var dotColor = _member.IsMuted    ? AppTheme.Danger
                     : _member.IsSpeaking ? AppTheme.Success
                     : AppTheme.TextMuted;
        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(dotBrush, 4, (Height - 10) / 2, 10, 10);

        var nameColor = _member.IsSpeaking ? AppTheme.Success
                      : _member.IsMuted    ? AppTheme.TextMuted
                      : AppTheme.TextPrimary;
        using var nameBrush = new SolidBrush(nameColor);
        g.DrawString(_member.DisplayName, AppTheme.FontLabel, nameBrush, 20, (Height - 16) / 2);

        if (_member.IsStreaming)
        {
            using var sb = new SolidBrush(AppTheme.Accent);
            g.DrawString("📺", AppTheme.FontSmall, sb, Width - 52, (Height - 14) / 2);
        }

        if (_member.IsDeafened || _member.IsMuted)
        {
            string icon = _member.IsDeafened ? "🔇" : "🎙";
            using var ib = new SolidBrush(AppTheme.Danger);
            g.DrawString(icon, AppTheme.FontSmall, ib, Width - 26, (Height - 14) / 2);
        }

        using var pen = new Pen(AppTheme.Border);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>Owner-drawn control showing a labelled progress bar with a value string.</summary>
internal sealed class PerfMeter : Control
{
    private readonly string _label;
    private double _value;
    private string _text = "";
    public Color BarColor { get; set; }

    public PerfMeter(string label, Color barColor)
    {
        _label    = label;
        BarColor  = barColor;
        Height    = 54;
        BackColor = AppTheme.BgPanel;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.UserPaint, true);
    }

    public void Update(double value, string text)
    {
        _value = value;
        _text  = text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g   = e.Graphics;
        int pad = 8, barY = 32, barH = 10;
        int barW = Math.Max(1, Width - pad * 2);

        using var mutedBrush = new SolidBrush(AppTheme.TextMuted);
        using var textBrush  = new SolidBrush(AppTheme.TextPrimary);

        g.DrawString(_label, AppTheme.FontSectionHeader, mutedBrush, pad, 10);

        var sz = g.MeasureString(_text, AppTheme.FontLabel);
        g.DrawString(_text, AppTheme.FontLabel, textBrush, Width - pad - sz.Width, 10);

        using var bgBrush   = new SolidBrush(AppTheme.BgCard);
        g.FillRectangle(bgBrush, pad, barY, barW, barH);

        int fillW = (int)Math.Round(barW * Math.Clamp(_value / 100.0, 0, 1));
        if (fillW > 0)
        {
            using var fillBrush = new SolidBrush(BarColor);
            g.FillRectangle(fillBrush, pad, barY, fillW, barH);
        }
    }
}

internal static class NativeMethods
{
    [DllImport("user32.dll")] internal static extern bool  SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private  static extern uint  SendInput(uint n, INPUT[] inputs, int cbSize);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint       Type;
        [FieldOffset(8)] public KEYBDINPUT Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint   dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    private const uint   INPUT_KEYBOARD  = 1;
    private const uint   KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_CTRL = 0x11, VK_SHIFT = 0x10, VK_ALT = 0x12, VK_M = 0x4D, VK_S = 0x53, VK_F10 = 0x79;

    internal static void ToggleDiscordMute()
    {
        try
        {
            var hwnd = System.Diagnostics.Process.GetProcessesByName("Discord")
                             .Select(p => p.MainWindowHandle)
                             .FirstOrDefault(h => h != IntPtr.Zero);
            if (hwnd == IntPtr.Zero) return;
            var prev = GetForegroundWindow();
            SetForegroundWindow(hwnd);
            System.Threading.Thread.Sleep(80);
            SendCtrlShiftM();
            if (prev != IntPtr.Zero) SetForegroundWindow(prev);
        }
        catch { }
    }

    private static void SendCtrlShiftM()
    {
        var inputs = new[]
        {
            Key(VK_CTRL,  0),               Key(VK_SHIFT, 0),               Key(VK_M, 0),
            Key(VK_M,     KEYEVENTF_KEYUP), Key(VK_SHIFT, KEYEVENTF_KEYUP), Key(VK_CTRL, KEYEVENTF_KEYUP),
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    internal static void SaveAmdReplay()
    {
        try
        {
            var inputs = new[]
            {
                Key(VK_CTRL,  0),               Key(VK_SHIFT, 0),               Key(VK_S, 0),
                Key(VK_S,     KEYEVENTF_KEYUP), Key(VK_SHIFT, KEYEVENTF_KEYUP), Key(VK_CTRL, KEYEVENTF_KEYUP),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch { }
    }

    /// <summary>Sends Alt+F10 — GeForce Experience / NVIDIA App ShadowPlay "Save Replay" shortcut.</summary>
    internal static void SaveNvidiaReplay()
    {
        try
        {
            const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
            var inputs = new[]
            {
                Key(VK_ALT,  KEYEVENTF_EXTENDEDKEY),
                Key(VK_F10,  KEYEVENTF_EXTENDEDKEY),
                Key(VK_F10,  KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
                Key(VK_ALT,  KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch { }
    }

    private static INPUT Key(ushort vk, uint flags) => new()
        { Type = INPUT_KEYBOARD, Ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } };
}
