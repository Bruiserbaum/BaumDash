using System.Text.Json;
using Microsoft.Win32;
using WinUIAudioMixer.Models;
using WinUIAudioMixer.Services;

namespace WinUIAudioMixer.Controls;

/// <summary>Dark-themed settings dialog for all API / config entries.</summary>
public sealed class SettingsDialog : Form
{
    // ── Field references ──────────────────────────────────────────────────────

    private readonly TextBox _discordClientId;
    private readonly TextBox _discordClientSecret;
    private readonly Services.DiscordService _discordSvc;
    private readonly ComboBox _discordServerCombo;

    private readonly TextBox _aiUrl, _aiToken;

    private readonly TextBox _gptKey, _gptModel;

    private readonly TextBox _haUrl, _haToken, _haLights, _haSensors, _haSwitches;
    private TextBox? _haThresholds;

    private Panel? _calEntriesContainer;
    private readonly List<(TextBox Name, TextBox Url)> _calEntries = new();

    private readonly Label _statusLabel;
    private readonly CheckBox _chkAutoStart;

    // GPU platform
    private RadioButton? _rbGpuAmd, _rbGpuNvidia;

    // Layout profile
    private RadioButton? _rbLayoutAuto, _rbLayout1920, _rbLayout2560;

    // Appearance
    private RadioButton? _rbDark, _rbLight;
    private Button?      _btnAccentPicker;
    private Color        _customAccent = AppTheme.DefaultAccent;

    // Release channel
    private RadioButton? _rbChannelStable, _rbChannelDev;

    // Discord tab visibility
    private static readonly string[] DiscordTabNames = { "Discord", "AI Chat", "ChatGPT", "PC Perf", "Calendar", "Home Asst", "Apps", "Status", "Audio Fun" };
    private CheckBox[]? _discordTabCheckboxes;
    private TextBox?    _statusUrlBox;
    private TextBox?     _bgPathBox;
    private ComboBox?    _bgModeCombo;
    private TrackBar?    _bgAlphaSlider;
    private Label?       _bgAlphaValueLabel;

    // Weather
    private TextBox?  _weatherCity;
    private Label?    _weatherGeoStatus;
    private TextBox?  _weatherLat;
    private TextBox?  _weatherLon;
    private ComboBox? _weatherUnit;

    // Calendar scroll view
    private WideScrollPanel? _calScrollView;

    // ── Tab state ─────────────────────────────────────────────────────────────

    private readonly Button[] _tabBtns;
    private readonly Panel[]  _tabPanels;

    // ── Layout constants ──────────────────────────────────────────────────────

    private const int DlgW      = 720;  // dialog client width
    private const int VsbW      = 28;   // touch-friendly vertical scrollbar width
    private const int FieldW    = 676;  // width of a full-row text field (DlgW - 16*2 - 12)
    private const int FieldX    = 16;   // left margin for controls
    private const int TabCount  = 8;
    public  const int AudioFunTab = 7;
    private const int CalEntryContentW = DlgW - 12 - VsbW; // usable width inside calendar scroll panel

    // ── Touch-friendly scroll panel ───────────────────────────────────────────

    /// <summary>
    /// A Panel with a wide (28 px) vertical scrollbar instead of the system default (17 px).
    /// Handles mouse wheel via Application.AddMessageFilter so wheel events on child
    /// TextBoxes / ComboBoxes are still routed to this container.
    /// </summary>
    private sealed class WideScrollPanel : Panel, IMessageFilter
    {
        private readonly Panel      _content;
        private readonly VScrollBar _vsb;

        public Panel Content => _content;

        // Tracks whether the cursor is physically over this panel (set via Enter/Leave on all children).
        private bool _mouseIsOver;

        public WideScrollPanel(int width, int height)
        {
            Size      = new Size(width, height);
            BackColor = Color.Transparent;

            _content = new Panel
            {
                Location  = new Point(0, 0),
                Size      = new Size(width - VsbW, height),
                BackColor = Color.Transparent,
            };

            _vsb = new VScrollBar
            {
                Location    = new Point(width - VsbW, 0),
                Size        = new Size(VsbW, height),
                SmallChange = 30,
                LargeChange = Math.Max(1, height),
                Minimum     = 0,
                Maximum     = Math.Max(1, height),   // valid placeholder; real value set by SetContentHeight
                Enabled     = false,
            };
            AppTheme.ApplyDarkScrollBar(_vsb);
            _vsb.ValueChanged += (_, _) => _content.Top = -_vsb.Value;

            // Subscribe mouse-wheel and hover tracking to the content panel;
            // ControlAdded propagates to every child that is added later.
            _content.MouseWheel  += OnMouseWheel;
            _content.MouseEnter  += OnEnter;
            _content.MouseLeave  += OnLeave;
            _content.ControlAdded += (_, e) => { if (e.Control != null) SubscribeChild(e.Control); };
            MouseEnter += OnEnter;
            MouseLeave += OnLeave;

            Controls.Add(_content);
            Controls.Add(_vsb);
            Application.AddMessageFilter(this);
            Disposed += (_, _) => Application.RemoveMessageFilter(this);
        }

        private void OnEnter(object? sender, EventArgs e) => _mouseIsOver = true;
        private void OnLeave(object? sender, EventArgs e)
        {
            // Only clear when the cursor has truly left the whole panel.
            _mouseIsOver = IsHandleCreated &&
                           ClientRectangle.Contains(PointToClient(Cursor.Position));
        }

        private void SubscribeChild(Control c)
        {
            // Multiline text boxes scroll their own content — don't intercept their wheel.
            bool selfScrolls = c is TextBox { Multiline: true } or ListBox or ComboBox;
            if (!selfScrolls)
                c.MouseWheel += OnMouseWheel;
            c.MouseEnter  += OnEnter;
            c.MouseLeave  += OnLeave;
            c.ControlAdded += (_, e) => { if (e.Control != null) SubscribeChild(e.Control); };
            foreach (Control child in c.Controls)
                SubscribeChild(child);
        }

        private void OnMouseWheel(object? sender, MouseEventArgs e) => ScrollBy(e.Delta);

        /// <summary>Call once after adding all child controls to set the scrollable range.</summary>
        public void SetContentHeight(int h)
        {
            _content.Height = Math.Max(h, Height);
            int maxScroll = Math.Max(0, h - Height);
            if (maxScroll <= 0)
            {
                _vsb.Value   = 0;
                _vsb.Maximum = _vsb.LargeChange;  // keep Maximum >= LargeChange so VScrollBar stays valid
                _vsb.Enabled = false;
            }
            else
            {
                _vsb.Maximum = maxScroll + _vsb.LargeChange - 1;
                _vsb.Enabled = true;
            }
        }

        private void ScrollBy(int delta)
        {
            if (!_vsb.Enabled) return;
            int step   = _vsb.SmallChange * 3;
            int newVal = Math.Clamp(_vsb.Value + (delta > 0 ? -step : step),
                                    _vsb.Minimum,
                                    _vsb.Maximum - _vsb.LargeChange + 1);
            _vsb.Value = newVal;
        }

        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            const int WM_MOUSEWHEEL   = 0x020A;
            const int WM_POINTERWHEEL = 0x024E;  // touch / stylus wheel equivalent
            bool isWheel = m.Msg == WM_MOUSEWHEEL || m.Msg == WM_POINTERWHEEL;
            if (!isWheel || !_vsb.Enabled) return false;

            // Check 1: focused control is a descendant of this panel.
            var target = Control.FromHandle(m.HWnd);
            for (Control? c = target; c != null; c = c.Parent)
            {
                if (ReferenceEquals(c, this)) { ScrollBy((short)(m.WParam.ToInt64() >> 16)); return true; }
            }

            // Check 2: cursor was tracked as being over this panel via MouseEnter/Leave.
            if (_mouseIsOver) { ScrollBy((short)(m.WParam.ToInt64() >> 16)); return true; }

            return false;
        }
    }

    // ── Constructor ───────────────────────────────────────────────────────────

    public SettingsDialog(Services.DiscordService discordSvc, SoundboardService soundboard, DiscordMicSwitcher discordMic, int startTab = 0)
    {
        _discordSvc = discordSvc;

        Text            = "BaumDash – Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        BackColor       = AppTheme.BgDeep;
        ForeColor       = AppTheme.TextPrimary;
        ClientSize      = new Size(DlgW, 646);
        StartPosition   = FormStartPosition.CenterParent;
        MaximizeBox     = false;
        MinimizeBox     = false;
        ShowInTaskbar   = false;
        Load           += (_, _) => AppTheme.ApplyDarkTitleBar(Handle);

        // ── Tab buttons ───────────────────────────────────────────────────────
        string[] labels = { "GENERAL", "WEATHER", "DISCORD", "BAUM AI", "CHATGPT", "HOME ASST", "CALENDAR", "AUDIO FUN" };
        int[]    widths = { 74, 78, 78, 108, 78, 92, 82, 88 };
        _tabBtns   = new Button[TabCount];
        _tabPanels = new Panel[TabCount];

        int tx = 8;
        for (int i = 0; i < TabCount; i++)
        {
            int idx = i; // capture for lambda
            _tabBtns[i] = new Button
            {
                Text      = labels[i],
                Font      = AppTheme.FontBold,
                ForeColor = i == 0 ? AppTheme.TextPrimary : AppTheme.TextMuted,
                BackColor = i == 0 ? AppTheme.BgCard : Color.Transparent,
                FlatStyle = FlatStyle.Flat,
                Cursor    = Cursors.Hand,
                FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.BgCard },
            };
            _tabBtns[i].SetBounds(tx, 6, widths[i], 26);
            _tabBtns[i].Click += (_, _) => ShowTab(idx);
            tx += widths[i] + 3;

            _tabPanels[i] = new Panel
            {
                BackColor = Color.Transparent,
                Visible   = i == 0,
            };
            _tabPanels[i].SetBounds(0, 40, DlgW, 560);
        }

        // ── Build tab content ─────────────────────────────────────────────────
        _chkAutoStart = BuildGeneralPanel(_tabPanels[0]);
        (_weatherLat, _weatherLon, _weatherUnit) = BuildWeatherPanel(_tabPanels[1]);
        (_discordClientId, _discordClientSecret) = BuildDiscordPanel(_tabPanels[2]);
        AddDiscordAuthSection(_tabPanels[2]);
        _discordServerCombo = BuildDiscordServerSection(_tabPanels[2]);
        (_aiUrl, _aiToken) = BuildAiPanel(_tabPanels[3]);
        (_gptKey, _gptModel) = BuildGptPanel(_tabPanels[4]);
        (_haUrl, _haToken, _haLights, _haSensors, _haSwitches) = BuildHaPanel(_tabPanels[5]);
        // _haThresholds stored inside BuildHaPanel via instance field
        BuildCalendarPanel(_tabPanels[6]);
        _tabPanels[AudioFunTab].Controls.Add(new SoundboardSetupPanel(soundboard, discordMic) { Dock = DockStyle.Fill });

        // ── Separator lines ───────────────────────────────────────────────────
        var sep1 = new Panel { BackColor = AppTheme.Border };
        sep1.SetBounds(0, 38, DlgW, 1);

        var sep2 = new Panel { BackColor = AppTheme.Border };
        sep2.SetBounds(0, 602, DlgW, 1);

        // ── Buttons ───────────────────────────────────────────────────────────
        var btnExport = MakeButton("Export…", AppTheme.BgCard);
        btnExport.SetBounds(12, 608, 88, 30);
        btnExport.Click += OnExport;

        var btnImport = MakeButton("Import…", AppTheme.BgCard);
        btnImport.SetBounds(106, 608, 88, 30);
        btnImport.Click += OnImport;

        var btnSave = MakeButton("Save", AppTheme.Accent);
        btnSave.SetBounds(DlgW - 204, 608, 88, 30);
        btnSave.Click += OnSave;

        var btnCancel = MakeButton("Cancel", AppTheme.BgCard);
        btnCancel.SetBounds(DlgW - 108, 608, 88, 30);
        btnCancel.Click += (_, _) => Close();

        // ── Status label ──────────────────────────────────────────────────────
        _statusLabel = new Label
        {
            ForeColor = AppTheme.Success,
            BackColor = AppTheme.BgDeep,
            Font      = AppTheme.FontSmall,
            AutoSize  = false,
            // Sits between the Import button (ends ~206) and the Save button (starts at DlgW-204)
            Location  = new Point(210, 614),
            Size      = new Size(DlgW - 210 - 212, 20),
            Visible   = false,
        };

        // ── Add everything ────────────────────────────────────────────────────
        Controls.AddRange(_tabBtns);
        Controls.AddRange(_tabPanels);
        Controls.Add(sep1);
        Controls.Add(sep2);
        Controls.Add(btnExport);
        Controls.Add(btnImport);
        Controls.Add(btnSave);
        Controls.Add(btnCancel);
        Controls.Add(_statusLabel);
        sep1.BringToFront();
        sep2.BringToFront();

        // ── Load current values ───────────────────────────────────────────────
        LoadAllSettings();
        ShowTab(startTab);
    }

    // ── Tab switching ─────────────────────────────────────────────────────────

    private void ShowTab(int idx)
    {
        for (int i = 0; i < TabCount; i++)
        {
            _tabPanels[i].Visible    = i == idx;
            _tabBtns[i]  .BackColor  = i == idx ? AppTheme.BgCard     : Color.Transparent;
            _tabBtns[i]  .ForeColor  = i == idx ? AppTheme.TextPrimary : AppTheme.TextMuted;
        }
        _statusLabel.Visible = false;
    }

    // ── Panel builders ────────────────────────────────────────────────────────

    private (TextBox lat, TextBox lon, ComboBox unit) BuildWeatherPanel(Panel p)
    {
        int y = 16;

        // ── City / State lookup ───────────────────────────────────────────────
        AddSectionLabel(p, "CITY LOOKUP", ref y);
        AddHint(p, "Enter a city name (and optionally state/country) to auto-fill coordinates.", ref y);

        var cityLbl = new Label
        {
            Text      = "City:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 5),
        };
        _weatherCity = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "e.g. Seattle, WA   or   London, UK",
            Location        = new Point(FieldX + 42, y),
            Size            = new Size(FieldW - 42 - 90 - 8, 26),
        };
        var btnLookup = new Button
        {
            Text      = "Look Up",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            Location  = new Point(FieldX + 42 + _weatherCity.Width + 8, y),
            Size      = new Size(90, 26),
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.Accent },
        };
        p.Controls.AddRange(new Control[] { cityLbl, _weatherCity, btnLookup });
        y += 32;

        // Geocoding result label
        _weatherGeoStatus = new Label
        {
            Text      = "",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(FieldX, y),
            Size      = new Size(FieldW, 16),
        };
        p.Controls.Add(_weatherGeoStatus);
        y += 24;

        // ── Manual coordinates ────────────────────────────────────────────────
        AddSectionLabel(p, "COORDINATES  (auto-filled by Look Up, or enter manually)", ref y);

        var latLbl = new Label
        {
            Text      = "Latitude:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 5),
        };
        var latBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "e.g. 40.7128",
            Location        = new Point(FieldX + 76, y),
            Size            = new Size(180, 26),
        };

        var lonLbl = new Label
        {
            Text      = "Longitude:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX + 276, y + 5),
        };
        var lonBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "e.g. -74.0060",
            Location        = new Point(FieldX + 364, y),
            Size            = new Size(180, 26),
        };

        p.Controls.AddRange(new Control[] { latLbl, latBox, lonLbl, lonBox });
        y += 32;
        AddHint(p, "Manual lookup: Google Maps → right-click a location → 'What's here?'", ref y);

        // Wire up the Look Up button now that latBox/lonBox exist
        btnLookup.Click += async (_, _) =>
        {
            var query = _weatherCity?.Text.Trim() ?? "";
            if (string.IsNullOrEmpty(query)) return;

            btnLookup.Enabled = false;
            btnLookup.Text    = "…";
            if (_weatherGeoStatus != null)
            {
                _weatherGeoStatus.ForeColor = AppTheme.TextMuted;
                _weatherGeoStatus.Text      = "Looking up…";
            }

            try
            {
                var encoded = Uri.EscapeDataString(query);
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("BaumDash/2.2.1");

                // ── Primary: Nominatim (OpenStreetMap) — full global + small-town coverage ──
                double lat = 0, lon = 0;
                string foundLabel = "";
                bool found = false;

                try
                {
                    var nominatimUrl = $"https://nominatim.openstreetmap.org/search?q={encoded}&format=json&limit=5&addressdetails=1";
                    var json = await http.GetStringAsync(nominatimUrl);
                    using var doc = JsonDocument.Parse(json);
                    var arr = doc.RootElement;
                    if (arr.GetArrayLength() > 0)
                    {
                        var first = arr[0];
                        lat = double.Parse(first.GetProperty("lat").GetString() ?? "0",
                            System.Globalization.CultureInfo.InvariantCulture);
                        lon = double.Parse(first.GetProperty("lon").GetString() ?? "0",
                            System.Globalization.CultureInfo.InvariantCulture);
                        foundLabel = first.TryGetProperty("display_name", out var dn) ? dn.GetString() ?? "" : query;
                        // Trim to first two comma-segments for readability
                        var parts = foundLabel.Split(',');
                        foundLabel = string.Join(", ", parts.Take(Math.Min(3, parts.Length)).Select(s => s.Trim()));
                        found = true;
                    }
                }
                catch { /* Nominatim failed — fall through to Open-Meteo */ }

                // ── Fallback: Open-Meteo geocoding ─────────────────────────────────────────
                if (!found)
                {
                    var omUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={encoded}&count=5&language=en&format=json";
                    var json  = await http.GetStringAsync(omUrl);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
                    {
                        var first  = results[0];
                        lat        = first.GetProperty("latitude").GetDouble();
                        lon        = first.GetProperty("longitude").GetDouble();
                        string nm  = first.TryGetProperty("name",    out var n) ? n.GetString() ?? "" : "";
                        string a1  = first.TryGetProperty("admin1",  out var a) ? a.GetString() ?? "" : "";
                        string co  = first.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
                        foundLabel = string.Join(", ", new[] { nm, a1, co }.Where(s => !string.IsNullOrEmpty(s)));
                        found      = true;
                    }
                }

                if (!found)
                {
                    if (_weatherGeoStatus != null)
                    {
                        _weatherGeoStatus.ForeColor = AppTheme.Danger;
                        _weatherGeoStatus.Text      = $"No results for \"{query}\". Try \"City, State\" or \"City, Country\".";
                    }
                    return;
                }

                latBox.Text = lat.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
                lonBox.Text = lon.ToString("G", System.Globalization.CultureInfo.InvariantCulture);

                if (_weatherGeoStatus != null)
                {
                    _weatherGeoStatus.ForeColor = AppTheme.Success;
                    _weatherGeoStatus.Text      = $"Found: {foundLabel}  ({lat:F4}, {lon:F4})";
                }
            }
            catch (Exception ex)
            {
                if (_weatherGeoStatus != null)
                {
                    _weatherGeoStatus.ForeColor = AppTheme.Danger;
                    _weatherGeoStatus.Text      = $"Lookup failed: {ex.Message}";
                }
            }
            finally
            {
                btnLookup.Enabled = true;
                btnLookup.Text    = "Look Up";
            }
        };

        // ── Temperature unit ──────────────────────────────────────────────────
        y += 4;
        AddSectionLabel(p, "TEMPERATURE UNIT", ref y);

        var unitLbl = new Label
        {
            Text      = "Display temperatures in:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 4),
        };
        var unitCombo = new ComboBox
        {
            DropDownStyle   = ComboBoxStyle.DropDownList,
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            Location        = new Point(FieldX + 192, y),
            Size            = new Size(180, 26),
        };
        unitCombo.Items.AddRange(new object[] { "Fahrenheit (°F)", "Celsius (°C)" });
        unitCombo.SelectedIndex = 0;
        p.Controls.AddRange(new Control[] { unitLbl, unitCombo });
        y += 34;

        AddHint(p, "Save and restart BaumDash for weather changes to take effect.", ref y);

        return (latBox, lonBox, unitCombo);
    }

    private static (TextBox clientId, TextBox clientSecret) BuildDiscordPanel(Panel p)
    {
        int y = 16;
        AddSectionLabel(p, "CLIENT ID", ref y);
        var id = AddField(p, ref y, placeholder: "paste your Application ID here");
        AddHint(p, "discord.com/developers → New Application → copy Application (Client) ID", ref y);

        AddSectionLabel(p, "CLIENT SECRET", ref y);
        var secret = AddField(p, ref y, placeholder: "paste your Client Secret here");
        AddHint(p, "discord.com/developers → your app → OAuth2 → copy Client Secret", ref y);

        return (id, secret);
    }

    private void AddDiscordAuthSection(Panel p)
    {
        int y = 192; // below CLIENT ID + CLIENT SECRET sections
        AddSectionLabel(p, "AUTHENTICATION", ref y);

        var tokenPath = Path.Combine(AppContext.BaseDirectory, "discord-token.txt");
        var tokenLbl = new Label
        {
            Text      = File.Exists(tokenPath)
                            ? "Saved token exists. Use Reauthorize to force a fresh Discord login popup."
                            : "No saved token — Discord will prompt authorization on next connect.",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(FieldX, y),
            Size      = new Size(FieldW, 28),
        };
        p.Controls.Add(tokenLbl);
        y += 32;

        var btnReauth = MakeButton("Reauthorize Discord", AppTheme.Warning);
        btnReauth.SetBounds(FieldX, y, 170, 30);
        btnReauth.Click += (_, _) =>
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "discord-token.txt");
                if (File.Exists(path)) File.Delete(path);
                tokenLbl.Text      = "Token deleted — reconnect Discord to authorize again.";
                tokenLbl.ForeColor = AppTheme.Success;
                ShowStatus("Token removed — reconnect BaumDash to re-authorize.", success: true);
            }
            catch (Exception ex)
            {
                ShowStatus($"Error: {ex.Message}", success: false);
            }
        };
        p.Controls.Add(btnReauth);
        AddHint(p, "Needed after upgrading or if Discord voice members stop showing.", ref y);
    }

    /// <summary>One entry in the Discord server dropdown. An empty Id is the automatic choice.</summary>
    private sealed record ServerChoice(string Id, string Name)
    {
        public override string ToString() =>
            Id.Length == 0 ? "Automatic (follow my voice channel)"
            : string.IsNullOrEmpty(Name) ? $"Server {Id}"
            : Name;
    }

    private ComboBox BuildDiscordServerSection(Panel p)
    {
        int y = 310; // below AUTHENTICATION section
        AddSectionLabel(p, "SERVER TO SHOW", ref y);

        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor     = AppTheme.BgCard,
            ForeColor     = AppTheme.TextPrimary,
            Font          = AppTheme.FontLabel,
            Location      = new Point(FieldX, y),
            Size          = new Size(360, 26),
        };
        p.Controls.Add(combo);
        y += 34;

        AddHint(p, "Sets the server name and messages on the Discord tab. Connect to Discord to list your servers.", ref y);

        var saved = Services.DiscordServerPreference.Load();
        FillServerCombo(combo, new ServerChoice(saved.Id, saved.Name));

        // Pick up servers joined since BaumDash connected
        Shown += async (_, _) =>
        {
            await _discordSvc.RefreshServersAsync();
            if (IsDisposed || combo.DroppedDown) return;
            FillServerCombo(combo, (ServerChoice)combo.SelectedItem!);
        };
        return combo;
    }

    /// <summary>Lists the user's servers, keeping <paramref name="selected"/> even if it isn't among them.</summary>
    private void FillServerCombo(ComboBox combo, ServerChoice selected)
    {
        var choices = _discordSvc.Servers
            .Select(s => new ServerChoice(s.Key, s.Value))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (selected.Id.Length > 0 && choices.All(c => c.Id != selected.Id))
            choices.Insert(0, selected);
        choices.Insert(0, new ServerChoice("", ""));

        combo.BeginUpdate();
        combo.Items.Clear();
        combo.Items.AddRange(choices.ToArray<object>());
        combo.SelectedIndex = choices.FindIndex(c => c.Id == selected.Id);
        combo.EndUpdate();
    }

    private (TextBox url, TextBox token) BuildAiPanel(Panel p)
    {
        int y = 16;
        AddSectionLabel(p, "SERVER URL", ref y);
        var url = AddField(p, ref y, placeholder: "http://<host>:8100");
        AddHint(p, "The address of your BaumAI server", ref y);

        AddSectionLabel(p, "PAIRING CODE", ref y);
        int codeY = y;
        var code = AddField(p, ref y);
        code.Width = FieldW - 98;
        var btnPair = MakeButton("Pair", AppTheme.Accent);
        btnPair.SetBounds(FieldX + FieldW - 90, codeY, 90, 28);
        p.Controls.Add(btnPair);
        AddHint(p, "BaumAI web page → Pair Device → copy the code. It works once and expires after 5 minutes.", ref y);

        AddSectionLabel(p, "DEVICE TOKEN", ref y);
        var token = AddField(p, ref y);
        token.UseSystemPasswordChar = true;
        AddHint(p, "Filled in by pairing. You can also paste an existing token (bat_…).", ref y);

        btnPair.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(code.Text))
            {
                ShowStatus("Enter a pairing code first.", success: false);
                return;
            }

            btnPair.Enabled = false;
            try
            {
                var issued = await BaumAIService.PairAsync(url.Text, code.Text.Trim());
                if (IsDisposed) return;
                token.Text = issued;
                code.Clear();
                ShowStatus("Paired with BaumAI. Click Save to keep it.", success: true);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) ShowStatus($"Pairing failed: {ex.Message}", success: false);
            }
            finally
            {
                if (!IsDisposed) btnPair.Enabled = true;
            }
        };

        return (url, token);
    }

    private static (TextBox key, TextBox model) BuildGptPanel(Panel p)
    {
        int y = 16;
        AddSectionLabel(p, "API KEY", ref y);
        var key = AddField(p, ref y, placeholder: "sk-…");
        AddHint(p, "platform.openai.com → API Keys → Create new secret key", ref y);

        AddSectionLabel(p, "MODEL", ref y);
        var model = AddField(p, ref y, placeholder: "gpt-4o");
        AddHint(p, "Options: gpt-4o  •  gpt-4o-mini  •  gpt-4-turbo  •  gpt-3.5-turbo", ref y);

        return (key, model);
    }

    private (TextBox url, TextBox token, TextBox lights, TextBox sensors, TextBox switches) BuildHaPanel(Panel p)
    {
        int y = 16;
        AddSectionLabel(p, "SERVER URL", ref y);
        var url = AddField(p, ref y, placeholder: "https://xxxxx.ui.nabu.casa");

        AddSectionLabel(p, "LONG-LIVED ACCESS TOKEN", ref y);
        var token = AddField(p, ref y);
        AddHint(p, "HA → Profile → Long-Lived Access Tokens → Create Token", ref y);

        AddSectionLabel(p, "LIGHTS  (entity_id = Display Name, one per line)", ref y);
        var lights = AddField(p, ref y, multiline: true, height: 56);
        y += 4;

        AddSectionLabel(p, "SWITCHES  (entity_id = Display Name, one per line)", ref y);
        var switches = AddField(p, ref y, multiline: true, height: 56);
        y += 4;

        AddSectionLabel(p, "SENSORS  (entity_id = Display Name, one per line)", ref y);
        var sensors = AddField(p, ref y, multiline: true, height: 56);
        y += 4;

        AddSectionLabel(p, "SENSOR COLOUR RANGES  (name_contains: min, max  — one per line)", ref y);
        AddHint(p, "e.g.  Temp: 55, 72   |   Humidity: 40, 55   |   Ice Bath: , 50   (blank = no limit)", ref y);
        _haThresholds = AddField(p, ref y, multiline: true, height: 56);

        return (url, token, lights, sensors, switches);
    }

    private void BuildCalendarPanel(Panel p)
    {
        int y = 16;
        AddSectionLabel(p, "GOOGLE CALENDARS", ref y);
        AddHint(p, "Google Calendar → ⋮ → Settings → Integrate calendar → Secret address in iCal format", ref y);

        // Scrollable container for calendar entry rows
        _calScrollView = new WideScrollPanel(DlgW - 12, 300) { Location = new Point(0, y) };
        _calEntriesContainer = _calScrollView.Content;
        p.Controls.Add(_calScrollView);

        var btnAdd = new Button
        {
            Text      = "+ Add Calendar",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            Location  = new Point(FieldX, y + 308),
            Size      = new Size(140, 28),
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.Accent },
        };
        btnAdd.Click += (_, _) => AddCalendarRow("", "");
        p.Controls.Add(btnAdd);
    }

    private void AddCalendarRow(string name, string url)
    {
        if (_calEntriesContainer == null) return;
        int rowY = _calEntries.Count * 62;

        var nameBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "Name (e.g. Work)",
            Text            = name,
            Location        = new Point(FieldX, rowY),
            Size            = new Size(130, 26),
        };

        var urlBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "https://calendar.google.com/calendar/ical/…/basic.ics",
            Text            = url,
            Location        = new Point(152, rowY),
            Size            = new Size(CalEntryContentW - 152 - 36, 26),
        };

        var btnRemove = new Button
        {
            Text      = "✕",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            Location  = new Point(CalEntryContentW - 32, rowY),
            Size      = new Size(28, 26),
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.Danger },
        };

        var entry = (nameBox, urlBox);
        _calEntries.Add(entry);
        btnRemove.Click += (_, _) =>
        {
            _calEntries.Remove(entry);
            _calEntriesContainer.Controls.Remove(nameBox);
            _calEntriesContainer.Controls.Remove(urlBox);
            _calEntriesContainer.Controls.Remove(btnRemove);
            RelayoutCalendarRows();
        };

        _calEntriesContainer.Controls.AddRange(new Control[] { nameBox, urlBox, btnRemove });
        _calScrollView?.SetContentHeight(_calEntries.Count * 62);
    }

    private void RelayoutCalendarRows()
    {
        if (_calEntriesContainer == null) return;
        for (int i = 0; i < _calEntries.Count; i++)
        {
            int rowY = i * 62;
            _calEntries[i].Name.Location = new Point(FieldX, rowY);
            _calEntries[i].Url .Location = new Point(152, rowY);
            var btn = _calEntriesContainer.Controls
                .OfType<Button>()
                .ElementAtOrDefault(i);
            if (btn != null) btn.Location = new Point(CalEntryContentW - 32, rowY);
        }
        _calScrollView?.SetContentHeight(_calEntries.Count * 62);
    }

    private CheckBox BuildGeneralPanel(Panel p)
    {
        var sv     = new WideScrollPanel(DlgW, 560);
        p.Controls.Add(sv);
        var scroll = sv.Content;

        int y = 8;

        // ── Application / Updates ─────────────────────────────────────────────
        AddSectionLabel(scroll, "APPLICATION", ref y);

        var verLbl = new Label
        {
            Text      = $"Version {Services.UpdateService.CurrentVersion}",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 4),
        };
        scroll.Controls.Add(verLbl);

        var btnCheckUpdate = MakeButton("Check for Updates", AppTheme.BgCard);
        btnCheckUpdate.SetBounds(FieldX + 180, y, 148, 28);
        scroll.Controls.Add(btnCheckUpdate);

        var updateStatusLbl = new Label
        {
            Text      = "",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(FieldX + 336, y + 6),
            Size      = new Size(FieldW - 336, 16),
        };
        scroll.Controls.Add(updateStatusLbl);
        y += 28;

        // Download button — hidden until an update is found
        var btnDownloadUpdate = MakeButton("Download & Install", AppTheme.Warning);
        btnDownloadUpdate.SetBounds(FieldX, y, 160, 28);
        btnDownloadUpdate.Visible = false;
        scroll.Controls.Add(btnDownloadUpdate);

        var updateNotesLbl = new Label
        {
            Text      = "",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(FieldX + 168, y + 6),
            Size      = new Size(FieldW - 168, 16),
        };
        updateNotesLbl.Visible = false;
        scroll.Controls.Add(updateNotesLbl);
        y += 28;

        // If an update was already found (button visible in main form), show it here too
        if (Services.UpdateService.AvailableRelease is { } cached)
        {
            btnDownloadUpdate.Visible = true;
            updateNotesLbl.Visible    = true;
            updateNotesLbl.ForeColor  = AppTheme.Success;
            updateNotesLbl.Text       = $"v{cached.Version} is available!";
        }

        btnCheckUpdate.Click += async (_, _) =>
        {
            btnCheckUpdate.Enabled = false;
            updateStatusLbl.ForeColor = AppTheme.TextMuted;
            updateStatusLbl.Text      = "Checking…";

            var release = await Services.UpdateService.CheckAsync();

            if (release == null)
            {
                updateStatusLbl.ForeColor = AppTheme.Success;
                updateStatusLbl.Text      = "Up to date!";
                btnDownloadUpdate.Visible = false;
                updateNotesLbl.Visible    = false;
            }
            else
            {
                updateStatusLbl.ForeColor    = AppTheme.Warning;
                updateStatusLbl.Text         = "";
                updateNotesLbl.Text          = $"v{release.Version} is available!";
                updateNotesLbl.ForeColor     = AppTheme.Warning;
                updateNotesLbl.Visible       = true;
                btnDownloadUpdate.Visible    = true;
            }

            btnCheckUpdate.Enabled = true;
        };

        btnDownloadUpdate.Click += async (_, _) =>
        {
            var release = Services.UpdateService.AvailableRelease;
            if (release == null) return;

            btnDownloadUpdate.Enabled = false;
            btnDownloadUpdate.Text    = "Downloading…";

            try
            {
                var progress = new Progress<int>(pct =>
                    btnDownloadUpdate.Text = $"Downloading… {pct}%");

                await Services.UpdateService.DownloadAndInstallAsync(release, progress);
            }
            catch (Exception ex)
            {
                btnDownloadUpdate.Text    = "Download & Install";
                btnDownloadUpdate.Enabled = true;
                updateStatusLbl.ForeColor = AppTheme.Danger;
                updateStatusLbl.Text      = $"Error: {ex.Message}";
            }
        };

        AddHint(scroll, "Updates are downloaded from github.com/Bruiserbaum/BaumDash/releases.", ref y, 22);

        // ── Windows Startup ───────────────────────────────────────────────────
        AddSectionLabel(scroll, "WINDOWS STARTUP", ref y);

        var chkAutoStart = new CheckBox
        {
            Text      = "Launch BaumDash when Windows starts",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Cursor    = Cursors.Hand,
            Location  = new Point(FieldX, y),
        };
        scroll.Controls.Add(chkAutoStart);
        y += chkAutoStart.PreferredSize.Height + 4;
        AddHint(scroll, "Adds BaumDash to HKCU\\...\\Run so it starts automatically on login.", ref y, 22);

        // ── GPU Platform ──────────────────────────────────────────────────────
        // Each radio group MUST be in its own container Panel so WinForms
        // treats them as independent groups (all radios in the same parent = one group).
        y += 2;
        AddSectionLabel(scroll, "GPU PLATFORM  (Instant Replay button)", ref y);

        var gpuRow = new Panel { BackColor = Color.Transparent, Location = new Point(0, y), Size = new Size(scroll.Width, 26) };
        _rbGpuAmd    = MakeRadioButton("AMD  (ReLive / Adrenalin — Ctrl+Shift+S)", gpuRow, FieldX,       0);
        _rbGpuNvidia = MakeRadioButton("NVIDIA  (ShadowPlay — Alt+F10)",           gpuRow, FieldX + 310, 0);
        _rbGpuAmd.Checked = true;
        scroll.Controls.Add(gpuRow);
        y += 26;
        AddHint(scroll, "Controls which hotkey the '🎬 SAVE REPLAY' button sends.", ref y, 22);

        // ── Layout Profile ────────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "LAYOUT PROFILE", ref y);

        var layoutRow = new Panel { BackColor = Color.Transparent, Location = new Point(0, y), Size = new Size(scroll.Width, 26) };
        _rbLayoutAuto  = MakeRadioButton("Auto-detect",   layoutRow, FieldX,       0);
        _rbLayout1920  = MakeRadioButton("1920 × 720",    layoutRow, FieldX + 150, 0);
        _rbLayout2560  = MakeRadioButton("2560 × 720",    layoutRow, FieldX + 310, 0);
        _rbLayoutAuto.Checked = true;
        scroll.Controls.Add(layoutRow);
        y += 26;
        AddHint(scroll, "Sets panel column widths and target window width. Applied immediately on Save.", ref y, 22);

        // ── Appearance / Theme ────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "THEME", ref y);

        var themeRow = new Panel { BackColor = Color.Transparent, Location = new Point(0, y), Size = new Size(scroll.Width, 26) };
        _rbDark  = MakeRadioButton("Dark (default)", themeRow, FieldX,       0);
        _rbLight = MakeRadioButton("Light",          themeRow, FieldX + 130, 0);
        _rbDark.Checked = true;
        scroll.Controls.Add(themeRow);
        y += 26;
        AddHint(scroll, "Restart BaumDash after saving to apply theme changes.", ref y, 22);

        // ── Release Channel ───────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "RELEASE CHANNEL", ref y);

        var channelRow = new Panel { BackColor = Color.Transparent, Location = new Point(0, y), Size = new Size(scroll.Width, 26) };
        _rbChannelStable = MakeRadioButton("Stable  (recommended)", channelRow, FieldX,       0);
        _rbChannelDev    = MakeRadioButton("Dev  (preview builds)", channelRow, FieldX + 190, 0);
        _rbChannelStable.Checked = true;
        scroll.Controls.Add(channelRow);
        y += 26;
        AddHint(scroll, "Dev builds may have bugs. Switch to receive pre-release fixes from the Dev branch.", ref y, 22);

        // ── Accent Colour ─────────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "ACCENT COLOUR", ref y);

        var accentRow = new Panel
        {
            BackColor = Color.Transparent,
            Location  = new Point(FieldX, y),
            Size      = new Size(FieldW, 30),
        };

        var accentLbl = new Label
        {
            Text      = "Accent colour:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(0, 6),
        };

        _btnAccentPicker = new Button
        {
            Text      = "",
            BackColor = _customAccent,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(32, 22),
            Location  = new Point(100, 4),
            Cursor    = Cursors.Hand,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border },
        };
        _btnAccentPicker.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = _customAccent, FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _customAccent = dlg.Color;
                _btnAccentPicker.BackColor = _customAccent;
            }
        };

        var btnResetAccent = new Button
        {
            Text      = "Reset",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Size      = new Size(46, 22),
            Location  = new Point(140, 4),
            Cursor    = Cursors.Hand,
            FlatAppearance = { BorderSize = 1, BorderColor = AppTheme.Border,
                               MouseOverBackColor = AppTheme.BgPanel },
        };
        btnResetAccent.Click += (_, _) =>
        {
            _customAccent = AppTheme.DefaultAccent;
            if (_btnAccentPicker != null) _btnAccentPicker.BackColor = _customAccent;
        };

        var accentHexLbl = new Label
        {
            Text      = "  Applies to both Dark and Light themes. Reset = default blue.",
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(192, 8),
        };

        accentRow.Controls.AddRange(new Control[] { accentLbl, _btnAccentPicker, btnResetAccent, accentHexLbl });
        scroll.Controls.Add(accentRow);
        y += 28;

        // ── Discord Panel Tabs ────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "DISCORD PANEL TABS  (uncheck to hide)", ref y);

        _discordTabCheckboxes = new CheckBox[DiscordTabNames.Length];
        const int tabsPerRow = 5;
        int colW = (FieldW - FieldX) / tabsPerRow;

        for (int i = 0; i < DiscordTabNames.Length; i++)
        {
            var chk = new CheckBox
            {
                Text      = DiscordTabNames[i],
                Checked   = true,
                Font      = AppTheme.FontLabel,
                ForeColor = AppTheme.TextPrimary,
                BackColor = Color.Transparent,
                Location  = new Point(FieldX + i % tabsPerRow * colW, y + i / tabsPerRow * 26),
                Size      = new Size(colW, 22),
                Cursor    = Cursors.Hand,
            };
            _discordTabCheckboxes[i] = chk;
            scroll.Controls.Add(chk);
        }
        y += (DiscordTabNames.Length + tabsPerRow - 1) / tabsPerRow * 26;

        // ── Status Page URL ───────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "STATUS PAGE URL", ref y);
        AddHint(scroll, "URL of the BaumLab status page shown in the Status tab.", ref y, 22);
        _statusUrlBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            PlaceholderText = "http://192.168.x.x:port/status",
            Location        = new Point(FieldX, y),
            Size            = new Size(FieldW - FieldX, 26),
        };
        scroll.Controls.Add(_statusUrlBox);
        y += 32;

        // ── Background Image ──────────────────────────────────────────────────
        y += 2;
        AddSectionLabel(scroll, "BACKGROUND IMAGE", ref y);
        AddHint(scroll, "Recommended: 1920×720 px or larger (PNG / JPG / BMP). Visible through all panels.", ref y, 22);

        // Path row
        const int browseW = 68, clearW = 20, gap = 6;
        int pathW = FieldW - browseW - clearW - gap * 2;
        _bgPathBox = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            ReadOnly        = true,
            PlaceholderText = "No image selected",
            Location        = new Point(FieldX, y),
            Size            = new Size(pathW, 26),
        };
        var btnBrowse = new Button
        {
            Text      = "Browse…",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextPrimary,
            BackColor = AppTheme.BgCard,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            Location  = new Point(FieldX + pathW + gap, y),
            Size      = new Size(browseW, 26),
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.Accent },
        };
        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Title  = "Select Background Image",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
            };
            if (!string.IsNullOrEmpty(_bgPathBox.Text) && File.Exists(_bgPathBox.Text))
                ofd.InitialDirectory = Path.GetDirectoryName(_bgPathBox.Text);
            if (ofd.ShowDialog(this) == DialogResult.OK)
                _bgPathBox.Text = ofd.FileName;
        };
        var btnClearBg = new Button
        {
            Text      = "✕",
            Font      = AppTheme.FontBold,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            FlatStyle = FlatStyle.Flat,
            Cursor    = Cursors.Hand,
            Location  = new Point(FieldX + pathW + gap + browseW + gap, y),
            Size      = new Size(clearW, 26),
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = AppTheme.Danger },
        };
        btnClearBg.Click += (_, _) => _bgPathBox.Text = "";
        scroll.Controls.AddRange(new Control[] { _bgPathBox, btnBrowse, btnClearBg });
        y += 26;

        // Image mode row
        var modeLbl = new Label
        {
            Text      = "Fit mode:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 4),
        };
        _bgModeCombo = new ComboBox
        {
            DropDownStyle   = ComboBoxStyle.DropDownList,
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            Location        = new Point(FieldX + 74, y),
            Size            = new Size(130, 26),
        };
        _bgModeCombo.Items.AddRange(new object[] { "stretch", "fill", "fit", "tile", "center" });
        _bgModeCombo.SelectedIndex = 0;
        scroll.Controls.AddRange(new Control[] { modeLbl, _bgModeCombo });
        y += 28;

        // Overlay opacity row
        var alphaLbl = new Label
        {
            Text      = "Panel opacity over image:",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextSecondary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y + 6),
        };
        _bgAlphaSlider = new TrackBar
        {
            Minimum   = 0,
            Maximum   = 255,
            Value     = 190,
            TickStyle = TickStyle.None,
            BackColor = AppTheme.BgDeep,
            Location  = new Point(FieldX + 192, y),
            Size      = new Size(300, 30),
        };
        _bgAlphaValueLabel = new Label
        {
            Text      = "75%",
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX + 498, y + 6),
        };
        _bgAlphaSlider.Scroll += (_, _) =>
        {
            int pct = (int)(_bgAlphaSlider.Value / 255.0 * 100);
            if (_bgAlphaValueLabel != null) _bgAlphaValueLabel.Text = $"{pct}%";
        };
        scroll.Controls.AddRange(new Control[] { alphaLbl, _bgAlphaSlider, _bgAlphaValueLabel });
        y += 28;
        AddHint(scroll, "0% = image fully visible, 100% = panel covers image completely.", ref y, 22);

        sv.SetContentHeight(y + 20);

        return chkAutoStart;
    }

    private RadioButton MakeRadioButton(string text, Panel parent, int x, int y)
    {
        var rb = new RadioButton
        {
            Text      = text,
            Font      = AppTheme.FontLabel,
            ForeColor = AppTheme.TextPrimary,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Cursor    = Cursors.Hand,
            Location  = new Point(x, y),
        };
        parent.Controls.Add(rb);
        return rb;
    }

    // ── UI helpers ────────────────────────────────────────────────────────────

    private static void AddSectionLabel(Panel p, string text, ref int y)
    {
        var lbl = new Label
        {
            Text      = text,
            Font      = AppTheme.FontSectionHeader,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = true,
            Location  = new Point(FieldX, y),
        };
        p.Controls.Add(lbl);
        y += 18;
    }

    private static TextBox AddField(Panel p, ref int y, string placeholder = "",
                                    bool multiline = false, int height = 28)
    {
        var txt = new TextBox
        {
            BackColor       = AppTheme.BgCard,
            ForeColor       = AppTheme.TextPrimary,
            Font            = AppTheme.FontLabel,
            BorderStyle     = BorderStyle.FixedSingle,
            Multiline       = multiline,
            ScrollBars      = multiline ? ScrollBars.Vertical : ScrollBars.None,
            PlaceholderText = placeholder,
            Location        = new Point(FieldX, y),
            Size            = new Size(FieldW, height),
        };
        p.Controls.Add(txt);
        y += height + 6;
        return txt;
    }

    private static void AddHint(Panel p, string text, ref int y, int spacing = 26)
    {
        var lbl = new Label
        {
            Text      = text,
            Font      = AppTheme.FontSmall,
            ForeColor = AppTheme.TextMuted,
            BackColor = Color.Transparent,
            AutoSize  = false,
            Location  = new Point(FieldX, y),
            Size      = new Size(FieldW, 16),
        };
        p.Controls.Add(lbl);
        y += spacing;
    }

    private static Button MakeButton(string text, Color bg) => new()
    {
        Text      = text,
        Font      = AppTheme.FontBold,
        ForeColor = Color.White,
        BackColor = bg,
        FlatStyle = FlatStyle.Flat,
        Cursor    = Cursors.Hand,
        FlatAppearance = { BorderSize = 0 },
    };

    // ── Load / Save ───────────────────────────────────────────────────────────

    private void LoadAllSettings()
    {
        // Secrets — always from secure storage
        var secure = Services.SecureStorage.Load();
        _discordClientId    .Text = secure.DiscordClientId;
        _discordClientSecret.Text = secure.DiscordClientSecret;

        // BaumAI — URL from file, device token from secure storage
        var aiCfg = BaumAIService.LoadConfig();
        _aiUrl  .Text = aiCfg.Url;
        _aiToken.Text = aiCfg.Token;

        // ChatGPT — Model from file, key from secure storage
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "chatgpt-config.json");
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<ChatGptConfig>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg != null)
                    _gptModel.Text = cfg.Model;
            }
            _gptKey.Text = secure.ChatGptApiKey;
        }
        catch { }

        // Home Assistant — URL + entities from file, token from secure storage
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "ha-config.json");
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<HaConfig>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg != null)
                {
                    _haUrl     .Text = cfg.Url;
                    _haLights  .Text = string.Join("\r\n", cfg.Lights  .Select(e => $"{e.Id} = {e.Name}"));
                    _haSwitches.Text = string.Join("\r\n", cfg.Switches.Select(e => $"{e.Id} = {e.Name}"));
                    _haSensors .Text = string.Join("\r\n", cfg.Sensors .Select(e => $"{e.Id} = {e.Name}"));
                    if (_haThresholds != null)
                        _haThresholds.Text = string.Join("\r\n", cfg.SensorThresholds.Select(t =>
                        {
                            var min = t.GreenMin.HasValue ? t.GreenMin.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                            var max = t.GreenMax.HasValue ? t.GreenMax.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                            return $"{t.NameContains}: {min}, {max}";
                        }));
                }
            }
            _haToken.Text = secure.HaToken;
        }
        catch { }

        // Google Calendar — iCal URLs from secure storage
        try
        {
            _calEntries.Clear();
            _calEntriesContainer?.Controls.Clear();
            foreach (var entry in secure.Calendars)
                AddCalendarRow(entry.Name, entry.ICalUrl);
        }
        catch { }

        // Weather
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "weather-config.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var r    = doc.RootElement;
                double lat  = r.TryGetProperty("latitude",  out var lp) ? lp.GetDouble() : 0;
                double lon  = r.TryGetProperty("longitude", out var lo) ? lo.GetDouble() : 0;
                string unit = r.TryGetProperty("unit",      out var up) ? up.GetString() ?? "f" : "f";
                string city = r.TryGetProperty("city",      out var cp) ? cp.GetString() ?? "" : "";

                if (_weatherLat  != null) _weatherLat.Text  = lat == 0 ? "" : lat.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
                if (_weatherLon  != null) _weatherLon.Text  = lon == 0 ? "" : lon.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
                if (_weatherCity != null) _weatherCity.Text = city;
                if (_weatherUnit != null)
                    _weatherUnit.SelectedIndex = unit.StartsWith("c", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

                // Show stored location in geo status
                if (_weatherGeoStatus != null && lat != 0)
                {
                    string label = !string.IsNullOrEmpty(city) ? city : $"{lat:F4}, {lon:F4}";
                    _weatherGeoStatus.ForeColor = AppTheme.TextMuted;
                    _weatherGeoStatus.Text      = $"Current location: {label}";
                }
            }
        }
        catch { }

        // General
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "general-config.json");
            if (File.Exists(path))
            {
                var cfg = System.Text.Json.JsonSerializer.Deserialize<WinUIAudioMixer.Models.GeneralConfig>(
                    File.ReadAllText(path),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (cfg != null)
                {
                    if (cfg.Theme.Equals("light", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_rbLight != null) _rbLight.Checked = true;
                    }
                    else
                    {
                        if (_rbDark != null) _rbDark.Checked = true; // "dark", "custom" (legacy), default
                    }
                    if (!string.IsNullOrEmpty(cfg.CustomAccentHex) && _btnAccentPicker != null)
                    {
                        var c = AppTheme.ParseHex(cfg.CustomAccentHex);
                        if (c.HasValue)
                        {
                            _customAccent = c.Value;
                            _btnAccentPicker.BackColor = _customAccent;
                        }
                    }

                    if (_bgPathBox   != null) _bgPathBox.Text = cfg.BgImagePath;
                    if (_bgModeCombo != null)
                    {
                        int idx = _bgModeCombo.Items.IndexOf(cfg.BgImageMode);
                        _bgModeCombo.SelectedIndex = idx >= 0 ? idx : 0;
                    }
                    if (_bgAlphaSlider != null)
                    {
                        _bgAlphaSlider.Value = Math.Clamp(cfg.BgOverlayAlpha, 0, 255);
                        if (_bgAlphaValueLabel != null)
                            _bgAlphaValueLabel.Text = $"{(int)(_bgAlphaSlider.Value / 255.0 * 100)}%";
                    }

                    if (cfg.GpuPlatform.Equals("nvidia", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_rbGpuNvidia != null) _rbGpuNvidia.Checked = true;
                    }
                    else
                    {
                        if (_rbGpuAmd != null) _rbGpuAmd.Checked = true;
                    }

                    switch ((cfg.LayoutProfile ?? "auto").ToLowerInvariant())
                    {
                        case "1920": if (_rbLayout1920 != null) _rbLayout1920.Checked = true; break;
                        case "2560": if (_rbLayout2560 != null) _rbLayout2560.Checked = true; break;
                        default:     if (_rbLayoutAuto != null) _rbLayoutAuto.Checked = true; break;
                    }

                    if (_discordTabCheckboxes != null)
                    {
                        var hidden = cfg.HiddenDiscordTabs ?? new List<string>();
                        for (int i = 0; i < DiscordTabNames.Length; i++)
                            _discordTabCheckboxes[i].Checked = !hidden.Contains(DiscordTabNames[i]);
                    }

                    if ((cfg.ReleaseChannel ?? "stable") == "dev")
                    {
                        if (_rbChannelDev != null) _rbChannelDev.Checked = true;
                    }
                    else
                    {
                        if (_rbChannelStable != null) _rbChannelStable.Checked = true;
                    }

                    if (_statusUrlBox != null)
                        _statusUrlBox.Text = cfg.StatusUrl ?? "";
                }
            }
        }
        catch { }

        _chkAutoStart.Checked = IsAutoStartEnabled();
    }

    private void OnSave(object? sender, EventArgs e)
    {
        try
        {
            var dir  = AppContext.BaseDirectory;
            var opts = new JsonSerializerOptions { WriteIndented = true };

            // ── Secrets → Windows DPAPI encrypted store ───────────────────────
            var calendars = _calEntries
                .Where(e => !string.IsNullOrWhiteSpace(e.Url.Text))
                .Select(e => new CalendarEntry
                {
                    Name    = string.IsNullOrWhiteSpace(e.Name.Text) ? "Calendar" : e.Name.Text.Trim(),
                    ICalUrl = e.Url.Text.Trim().Replace("webcal://", "https://"),
                })
                .ToList();

            Services.SecureStorage.Save(new Models.SecurePayload
            {
                DiscordClientId     = _discordClientId    .Text.Trim(),
                DiscordClientSecret = _discordClientSecret.Text.Trim(),
                ChatGptApiKey       = _gptKey             .Text.Trim(),
                BaumAIToken         = _aiToken            .Text.Trim(),
                HaToken             = _haToken            .Text.Trim(),
                Calendars           = calendars,
            });

            // ── Non-sensitive config → JSON files ─────────────────────────────

            // BaumAI — URL only (no token)
            File.WriteAllText(Path.Combine(dir, "baumai-config.json"),
                JsonSerializer.Serialize(new { Url = _aiUrl.Text.Trim() }, opts));

            // ChatGPT — Model only (no key)
            File.WriteAllText(Path.Combine(dir, "chatgpt-config.json"),
                JsonSerializer.Serialize(new ChatGptConfig
                {
                    ApiKey = "",   // stored securely
                    Model  = string.IsNullOrWhiteSpace(_gptModel.Text) ? "gpt-4o" : _gptModel.Text.Trim(),
                }, opts));

            // Home Assistant — URL + entities only (no token)
            File.WriteAllText(Path.Combine(dir, "ha-config.json"),
                JsonSerializer.Serialize(new HaConfig
                {
                    Url              = _haUrl    .Text.Trim(),
                    Token            = "",   // stored securely
                    Lights           = ParseEntities(_haLights  .Text),
                    Switches         = ParseEntities(_haSwitches.Text),
                    Sensors          = ParseEntities(_haSensors .Text),
                    SensorThresholds = ParseThresholds(_haThresholds?.Text ?? ""),
                }, opts));

            // Weather
            if (_weatherLat != null && _weatherLon != null && _weatherUnit != null)
            {
                double.TryParse(_weatherLat.Text.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double lat);
                double.TryParse(_weatherLon.Text.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double lon);
                string unitStr = _weatherUnit.SelectedIndex == 1 ? "c" : "f";
                string cityStr = _weatherCity?.Text.Trim() ?? "";
                File.WriteAllText(Path.Combine(dir, "weather-config.json"),
                    JsonSerializer.Serialize(new { latitude = lat, longitude = lon, unit = unitStr, city = cityStr }, opts));
            }

            // General
            string theme = (_rbLight?.Checked == true) ? "light" : "dark";
            int    alpha    = _bgAlphaSlider?.Value ?? 190;
            string bgPath   = _bgPathBox?.Text.Trim() ?? "";
            string bgMode   = _bgModeCombo?.SelectedItem?.ToString() ?? "stretch";
            string accentHx = AppTheme.ToHex(_customAccent);
            string gpuPlat     = (_rbGpuNvidia?.Checked == true) ? "nvidia" : "amd";
            string layoutProf  = (_rbLayout1920?.Checked == true) ? "1920"
                               : (_rbLayout2560?.Checked == true) ? "2560"
                               : "auto";
            string channel = (_rbChannelDev?.Checked == true) ? "dev" : "stable";

            var hiddenTabs = new List<string>();
            if (_discordTabCheckboxes != null)
            {
                for (int i = 0; i < DiscordTabNames.Length; i++)
                    if (!_discordTabCheckboxes[i].Checked)
                        hiddenTabs.Add(DiscordTabNames[i]);
            }

            var discordServer = (ServerChoice)_discordServerCombo.SelectedItem!;

            string statusUrl = _statusUrlBox?.Text.Trim() ?? "";

            File.WriteAllText(Path.Combine(dir, "general-config.json"),
                JsonSerializer.Serialize(new WinUIAudioMixer.Models.GeneralConfig
                {
                    Theme             = theme,
                    CustomAccentHex   = accentHx,
                    BgImagePath       = bgPath,
                    BgImageMode       = bgMode,
                    BgOverlayAlpha    = alpha,
                    GpuPlatform       = gpuPlat,
                    LayoutProfile     = layoutProf,
                    HiddenDiscordTabs = hiddenTabs,
                    ReleaseChannel    = channel,
                    StatusUrl         = statusUrl,
                    DiscordServerId   = discordServer.Id,
                    DiscordServerName = discordServer.Name,
                }, opts));

            // Apply channel immediately without restart
            Services.UpdateService.Channel = channel;

            // Startup
            SetAutoStart(_chkAutoStart.Checked);

            // ── Live theme application ─────────────────────────────────────────
            var oldColors = SnapshotThemeColors();

            AppTheme.Apply(theme, accentHx);
            AppTheme.BgOverlayAlpha = alpha;
            AppTheme.BgImageMode    = bgMode;

            if (!string.IsNullOrEmpty(bgPath) && File.Exists(bgPath))
            {
                try
                {
                    AppTheme.BgImage?.Dispose();
                    AppTheme.BgImage = Image.FromFile(bgPath);
                }
                catch { }
            }
            else if (string.IsNullOrEmpty(bgPath))
            {
                AppTheme.BgImage?.Dispose();
                AppTheme.BgImage = null;
            }

            if (Owner != null)
                ApplyColorMapping(Owner, oldColors);

            AppTheme.RaiseThemeChanged();

            ShowStatus("Settings saved.", success: true);
        }
        catch (Exception ex)
        {
            ShowStatus($"Error: {ex.Message}", success: false);
        }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("BaumDash") != null;
        }
        catch { return false; }
    }

    private static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)!;
            if (enable)
                key.SetValue("BaumDash", $"\"{Application.ExecutablePath}\"");
            else
                key.DeleteValue("BaumDash", throwOnMissingValue: false);
        }
        catch { }
    }

    // ── Export / Import ───────────────────────────────────────────────────────

    // Non-sensitive config files included in backup
    private static readonly string[] BackupFiles =
    {
        "baumai-config.json",
        "chatgpt-config.json",
        "ha-config.json",
        "app-shortcuts.json",
        "general-config.json",
        "weather-config.json",
        "soundboard-config.json",
    };

    // Key used to embed secrets in the backup JSON
    private const string SecretsKey = "__secrets";

    private void OnExport(object? sender, EventArgs e)
    {
        using var dlg = new SaveFileDialog
        {
            Title      = "Export BaumDash Settings",
            Filter     = "BaumDash Backup (*.baumdash-backup)|*.baumdash-backup|JSON files (*.json)|*.json",
            FileName   = $"BaumDash-Backup-{DateTime.Now:yyyy-MM-dd}",
            DefaultExt = "baumdash-backup",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var dir    = AppContext.BaseDirectory;
            var backup = new Dictionary<string, string?>();
            foreach (var file in BackupFiles)
            {
                var path = Path.Combine(dir, file);
                backup[file] = File.Exists(path) ? File.ReadAllText(path) : null;
            }

            // Embed secrets as plaintext JSON — the user chose to export them
            backup[SecretsKey] = JsonSerializer.Serialize(Services.SecureStorage.Load());

            var opts = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(backup, opts));

            ShowStatus($"Exported to {Path.GetFileName(dlg.FileName)}", success: true);
        }
        catch (Exception ex)
        {
            ShowStatus($"Export failed: {ex.Message}", success: false);
        }
    }

    private void OnImport(object? sender, EventArgs e)
    {
        using var dlg = new OpenFileDialog
        {
            Title  = "Import BaumDash Settings",
            Filter = "BaumDash Backup (*.baumdash-backup)|*.baumdash-backup|JSON files (*.json)|*.json",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var json   = File.ReadAllText(dlg.FileName);
            var backup = JsonSerializer.Deserialize<Dictionary<string, string?>>(json)
                         ?? throw new InvalidDataException("Invalid backup file.");

            var dir = AppContext.BaseDirectory;

            // Restore non-sensitive config files
            foreach (var (file, content) in backup)
            {
                if (content == null) continue;
                if (!BackupFiles.Contains(file)) continue;
                File.WriteAllText(Path.Combine(dir, file), content);
            }

            // Restore secrets back into secure storage
            if (backup.TryGetValue(SecretsKey, out var secretsJson) && secretsJson != null)
            {
                // New backup format — __secrets key holds serialised SecurePayload
                var payload = JsonSerializer.Deserialize<Models.SecurePayload>(secretsJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (payload != null)
                {
                    Services.SecureStorage.Save(payload);
                    Services.SecureStorage.Invalidate();
                }
            }
            else
            {
                // Legacy backup format (pre-SecureStorage) — extract secrets from old plaintext entries
                var payload = new Models.SecurePayload();

                // Discord IDs were plain text files
                if (backup.TryGetValue("discord-client-id.txt", out var did) && did != null)
                    payload.DiscordClientId = did.Trim();
                if (backup.TryGetValue("discord-client-secret.txt", out var dsec) && dsec != null)
                    payload.DiscordClientSecret = dsec.Trim();

                // API keys were embedded in the JSON config files
                if (TryExtractJsonSecret(backup, "chatgpt-config.json",     "ApiKey", out var gptKey))
                    payload.ChatGptApiKey = gptKey;
                if (TryExtractJsonSecret(backup, "ha-config.json",          "Token",  out var haToken))
                    payload.HaToken = haToken;

                // Calendar URLs were in gcalendar-config.json
                if (backup.TryGetValue("gcalendar-config.json", out var calJson) && calJson != null)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(calJson);
                        var root = doc.RootElement;

                        // Single-URL legacy format
                        if (root.TryGetProperty("ICalUrl", out var single) || root.TryGetProperty("iCalUrl", out single))
                        {
                            var url = single.GetString();
                            if (!string.IsNullOrEmpty(url))
                                payload.Calendars.Add(new Models.CalendarEntry { Name = "Calendar", ICalUrl = url });
                        }

                        // Multi-calendar format
                        if (root.TryGetProperty("Calendars", out var arr) || root.TryGetProperty("calendars", out arr))
                        {
                            foreach (var el in arr.EnumerateArray())
                            {
                                var name = el.TryGetProperty("Name", out var n) || el.TryGetProperty("name", out n)
                                    ? n.GetString() ?? "Calendar" : "Calendar";
                                var url  = el.TryGetProperty("ICalUrl", out var u) || el.TryGetProperty("iCalUrl", out u)
                                    ? u.GetString() ?? "" : "";
                                if (!string.IsNullOrEmpty(url))
                                    payload.Calendars.Add(new Models.CalendarEntry { Name = name, ICalUrl = url });
                            }
                        }
                    }
                    catch { }
                }

                Services.SecureStorage.Save(payload);
                Services.SecureStorage.Invalidate();
            }

            MainForm.PendingImportRestart = true;
            MessageBox.Show(
                "Settings imported successfully.\n\nBaumDash will now close and restart.",
                "Import Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            Application.Exit();
        }
        catch (Exception ex)
        {
            ShowStatus($"Import failed: {ex.Message}", success: false);
        }
    }

    // ── Live theme helpers ────────────────────────────────────────────────────

    private static Dictionary<string, Color> SnapshotThemeColors() => new()
    {
        ["BgDeep"]        = AppTheme.BgDeep,
        ["BgMain"]        = AppTheme.BgMain,
        ["BgPanel"]       = AppTheme.BgPanel,
        ["BgCard"]        = AppTheme.BgCard,
        ["Accent"]        = AppTheme.Accent,
        ["AccentHover"]   = AppTheme.AccentHover,
        ["TextPrimary"]   = AppTheme.TextPrimary,
        ["TextSecondary"] = AppTheme.TextSecondary,
        ["TextMuted"]     = AppTheme.TextMuted,
        ["Border"]        = AppTheme.Border,
    };

    private static void ApplyColorMapping(Control root, Dictionary<string, Color> snapshot)
    {
        var map = new Dictionary<Color, Color>();
        void Add(string key, Color newVal)
        {
            if (snapshot.TryGetValue(key, out var old) && old != newVal)
                map.TryAdd(old, newVal);
        }
        Add("BgDeep",        AppTheme.BgDeep);
        Add("BgMain",        AppTheme.BgMain);
        Add("BgPanel",       AppTheme.BgPanel);
        Add("BgCard",        AppTheme.BgCard);
        Add("Accent",        AppTheme.Accent);
        Add("AccentHover",   AppTheme.AccentHover);
        Add("TextPrimary",   AppTheme.TextPrimary);
        Add("TextSecondary", AppTheme.TextSecondary);
        Add("TextMuted",     AppTheme.TextMuted);
        Add("Border",        AppTheme.Border);

        if (map.Count > 0)
            WalkAndRemap(root, map);

        root.Invalidate(true);
    }

    private static void WalkAndRemap(Control c, Dictionary<Color, Color> map)
    {
        if (c.BackColor != Color.Transparent && map.TryGetValue(c.BackColor, out var newBg))
            c.BackColor = newBg;
        if (map.TryGetValue(c.ForeColor, out var newFg))
            c.ForeColor = newFg;

        if (c is Button btn)
        {
            if (map.TryGetValue(btn.FlatAppearance.MouseOverBackColor, out var newHover))
                btn.FlatAppearance.MouseOverBackColor = newHover;
            if (map.TryGetValue(btn.FlatAppearance.MouseDownBackColor, out var newDown))
                btn.FlatAppearance.MouseDownBackColor = newDown;
        }

        foreach (Control child in c.Controls)
            WalkAndRemap(child, map);
    }

    private void ShowStatus(string msg, bool success)
    {
        _statusLabel.ForeColor = success ? AppTheme.Success : AppTheme.Danger;
        _statusLabel.Text      = msg;
        _statusLabel.Visible   = true;
    }

    /// <summary>
    /// Extracts a single string field from a JSON file entry in a backup dictionary.
    /// Checks both PascalCase and camelCase variants of <paramref name="fieldName"/>.
    /// Returns true and sets <paramref name="value"/> when found.
    /// </summary>
    private static bool TryExtractJsonSecret(
        Dictionary<string, string?> backup, string fileName, string fieldName, out string value)
    {
        value = "";
        if (!backup.TryGetValue(fileName, out var content) || content == null) return false;
        try
        {
            using var doc  = JsonDocument.Parse(content);
            var camel = char.ToLowerInvariant(fieldName[0]) + fieldName[1..];
            if (doc.RootElement.TryGetProperty(fieldName, out var v) ||
                doc.RootElement.TryGetProperty(camel,     out v))
            {
                value = v.GetString() ?? "";
                return !string.IsNullOrEmpty(value);
            }
        }
        catch { }
        return false;
    }

    private static List<HaEntity> ParseEntities(string text)
    {
        var result = new List<HaEntity>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (string.IsNullOrEmpty(line)) continue;
            var sep = line.IndexOf('=');
            if (sep > 0)
            {
                var id   = line[..sep].Trim();
                var name = line[(sep + 1)..].Trim();
                if (!string.IsNullOrEmpty(id))
                    result.Add(new HaEntity { Id = id, Name = string.IsNullOrEmpty(name) ? id : name });
            }
            else
            {
                result.Add(new HaEntity { Id = line, Name = line });
            }
        }
        return result;
    }

    /// <summary>
    /// Parses lines of the form "name_contains: min, max" into threshold rules.
    /// Either min or max may be blank (no limit on that side).
    /// </summary>
    private static List<HaSensorThreshold> ParseThresholds(string text)
    {
        var result = new List<HaSensorThreshold>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (string.IsNullOrEmpty(line)) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var nameContains = line[..colon].Trim();
            if (string.IsNullOrEmpty(nameContains)) continue;
            var parts = line[(colon + 1)..].Split(',');
            double? greenMin = null, greenMax = null;
            if (parts.Length >= 1 && double.TryParse(parts[0].Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double mn))
                greenMin = mn;
            if (parts.Length >= 2 && double.TryParse(parts[1].Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double mx))
                greenMax = mx;
            result.Add(new HaSensorThreshold { NameContains = nameContains, GreenMin = greenMin, GreenMax = greenMax });
        }
        return result;
    }
}
