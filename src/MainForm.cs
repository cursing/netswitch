using System.Diagnostics;
using System.Net.NetworkInformation;

namespace NetSwitch;

public sealed class MainForm : Form
{
    readonly Settings _cfg = Settings.Load();
    Redirector? _redirector;
    SocksProxy? _proxy;
    bool _defaultMobile;
    static readonly string[] Launchers = { "steam", "steamwebhelper", "EpicGamesLauncher", "Battle.net", "EADesktop", "upc", "RiotClientServices", "GalaxyClient" };
    readonly ComboBox _chromeLine = LineBox(), _torrentLine = LineBox();
    readonly RadioButton _noDriver = new() { Text = "Χωρίς driver (Chrome και torrent)", AutoSize = true };
    readonly RadioButton _driver = new() { Text = "Με WinDivert (όλες οι εφαρμογές της λίστας)", AutoSize = true };
    List<Adapter> _adapters = new();
    bool _loading, _busy;
    long _lastVdsl = -1, _lastMobile = -1;

    readonly ComboBox _vdsl = Combo(), _mobile = Combo();
    readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new(3, 8, 3, 8) };
    readonly Label _speedV = new() { AutoSize = true }, _speedM = new() { AutoSize = true };
    readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        BackgroundColor = SystemColors.Window, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        EditMode = DataGridViewEditMode.EditOnEnter
    };
    readonly CheckBox _startup = new() { Text = "Εκκίνηση με τα Windows", AutoSize = true };
    readonly TextBox _guard = new() { Width = 460, PlaceholderText = "π.χ. cs2, FortniteClient-Win64-Shipping" };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly NotifyIcon _tray = new() { Icon = SystemIcons.Application, Text = "NetSwitch", Visible = true };

    static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };

    static ComboBox LineBox()
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        c.Items.AddRange(new object[] { "VDSL", "Κινητό" });
        return c;
    }

    static Button Btn(string text, EventHandler click)
    {
        var b = new Button { Text = text, AutoSize = true, Padding = new(8, 4, 8, 4) };
        b.Click += click;
        return b;
    }

    static FlowLayoutPanel Row(params Control[] c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        p.Controls.AddRange(c);
        return p;
    }

    public MainForm()
    {
        Text = $"NetSwitch {Updater.Current.ToString(3)}";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(640, 860);
        StartPosition = FormStartPosition.CenterScreen;

        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Εφαρμογή", ReadOnly = true, FillWeight = 65 });
        var choice = new DataGridViewComboBoxColumn { HeaderText = "Γραμμή", FillWeight = 35 };
        choice.Items.AddRange("VDSL", "Κινητό");
        _grid.Columns.Add(choice);
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += OnChoice;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(Control c, bool fill = false)
        {
            layout.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(c, 0, layout.RowCount++ - 1);
        }
        layout.RowCount = 1;
        Add(Row(new Label { Text = "VDSL", Width = 70 }, _vdsl));
        Add(Row(new Label { Text = "Κινητό", Width = 70 }, _mobile));
        Add(_speedV);
        Add(_speedM);
        Add(Row(_noDriver, _driver));
        Add(Row(Btn("Gaming + Download", (_, _) => Dual()),
                Btn("Όλα από VDSL", (_, _) => Single(false)),
                Btn("Όλα από κινητό", (_, _) => Single(true))));
        Add(Row(new Label { Text = "Chrome", Width = 90 }, _chromeLine, Btn("Άνοιγμα παραθύρου downloads", (_, _) => OpenChrome())));
        Add(Row(new Label { Text = "qBittorrent", Width = 90 }, _torrentLine));
        Add(new Label { Text = "qBittorrent (μία φορά): Options, Web UI, ενεργοποίηση στη θύρα 8080 και «Bypass authentication for clients on localhost».", AutoSize = true, MaximumSize = new Size(600, 0) });
        Add(_status);
        Add(_grid, true);
        Add(Row(Btn("Ανανέωση λίστας", (_, _) => { LoadAdapters(); LoadApps(); }),
                Btn("Έλεγχος ενημέρωσης", async (_, _) => await CheckUpdate(true))));
        Add(new Label { Text = "Παιχνίδια που σταματούν τον διαχωρισμό όταν ανοίξουν (ονόματα exe, με κόμμα):", AutoSize = true });
        Add(_guard);
        Add(_startup);
        Controls.Add(layout);

        _chromeLine.SelectedIndex = _cfg.ChromeMobile ? 1 : 0;
        _torrentLine.SelectedIndex = _cfg.TorrentMobile ? 1 : 0;
        _chromeLine.SelectedIndexChanged += (_, _) => SetChrome(_chromeLine.SelectedIndex == 1);
        _torrentLine.SelectedIndexChanged += async (_, _) => await SetTorrent(_torrentLine.SelectedIndex == 1);

        _driver.Checked = _cfg.UseDriver;
        _noDriver.Checked = !_cfg.UseDriver;
        _grid.Enabled = _cfg.UseDriver;
        _driver.CheckedChanged += (_, _) =>
        {
            _cfg.UseDriver = _driver.Checked;
            _cfg.Save();
            _grid.Enabled = _driver.Checked;
            if (!_driver.Checked && _redirector != null) { StopRedirect(); SetStatus("Ο driver ξεφορτώθηκε."); }
        };

        _guard.Text = string.Join(", ", _cfg.GuardGames);
        _guard.Leave += (_, _) => SaveGuard();
        _startup.Checked = Net.Run("schtasks", "/query /tn NetSwitch").Contains("NetSwitch") && !Net.Run("schtasks", "/query /tn NetSwitch").Contains("ERROR");
        _startup.CheckedChanged += (_, _) =>
            Net.Run("schtasks", _startup.Checked
                ? $"/create /f /sc onlogon /rl highest /tn NetSwitch /tr \"\\\"{Environment.ProcessPath}\\\" --tray\""
                : "/delete /f /tn NetSwitch");

        _vdsl.SelectedIndexChanged += (_, _) => SaveAdapters();
        _mobile.SelectedIndexChanged += (_, _) => SaveAdapters();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Άνοιγμα", null, (_, _) => ShowWindow());
        menu.Items.Add("Gaming + Download", null, (_, _) => Dual());
        menu.Items.Add("Όλα από VDSL", null, (_, _) => Single(false));
        menu.Items.Add("Όλα από κινητό", null, (_, _) => Single(true));
        menu.Items.Add("Έξοδος", null, (_, _) => Close());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };

        _timer.Tick += async (_, _) => await Tick();
        Load += async (_, _) =>
        {
            Redirector.UnloadDriver();
            LoadAdapters();
            LoadApps();
            SetStatus("Κανονική λειτουργία Windows");
            _timer.Start();
            if (Environment.GetCommandLineArgs().Contains("--tray")) { WindowState = FormWindowState.Minimized; Hide(); }
            await CheckUpdate(false);
        };
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            SaveGuard();
            StopProxy();
            StopRedirect();
            var (v, m) = (Selected(_vdsl), Selected(_mobile));
            if (v != null && m != null) Net.AutoMetric(v, m);
            if (_cfg.TorrentMobile && v != null)
                try { QBittorrent.SetInterface(_cfg.QbPort, v.Name).Wait(3000); } catch { /* qBittorrent closed */ }
            _tray.Visible = false;
        };
    }

    void ShowWindow() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    static Adapter? Selected(ComboBox c) => c.SelectedItem as Adapter;

    void LoadAdapters()
    {
        _loading = true;
        _adapters = Net.Adapters();
        foreach (var (box, id) in new[] { (_vdsl, _cfg.VdslId), (_mobile, _cfg.MobileId) })
        {
            box.Items.Clear();
            box.Items.AddRange(_adapters.Cast<object>().ToArray());
            box.SelectedItem = _adapters.FirstOrDefault(a => a.Id == id);
        }
        _loading = false;
    }

    void SaveAdapters()
    {
        if (_loading) return;
        StopProxy();
        _cfg.VdslId = Selected(_vdsl)?.Id ?? _cfg.VdslId;
        _cfg.MobileId = Selected(_mobile)?.Id ?? _cfg.MobileId;
        _cfg.Save();
    }

    void SaveGuard()
    {
        _cfg.GuardGames = _guard.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n).ToList();
        _cfg.Save();
    }

    void LoadApps()
    {
        _loading = true;
        var open = Process.GetProcesses()
            .Where(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } })
            .Select(p => p.ProcessName);
        var mobile = new HashSet<string>(_cfg.MobileApps, StringComparer.OrdinalIgnoreCase);
        _grid.Rows.Clear();
        foreach (var name in open.Concat(_cfg.MobileApps).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n))
            _grid.Rows.Add(name, mobile.Contains(name) ? "Κινητό" : "VDSL");
        _loading = false;
    }

    void OnChoice(object? sender, DataGridViewCellEventArgs e)
    {
        if (_loading || e.RowIndex < 0 || e.ColumnIndex != 1) return;
        var name = (string)_grid.Rows[e.RowIndex].Cells[0].Value!;
        _cfg.MobileApps.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if ((string)_grid.Rows[e.RowIndex].Cells[1].Value! == "Κινητό")
        {
            _cfg.MobileApps.Add(name);
            // Adding a launcher while the driver is active needs the same warning.
            if (_redirector != null && Launchers.Contains(name, StringComparer.OrdinalIgnoreCase) && !ConfirmDriver())
            {
                _cfg.MobileApps.Remove(name);
                _loading = true;
                _grid.Rows[e.RowIndex].Cells[1].Value = "VDSL";
                _loading = false;
                return;
            }
        }
        _cfg.Save();
        if (_redirector != null) Dual();   // apply at once
    }

    bool Pair(out Adapter vdsl, out Adapter mobile)
    {
        vdsl = Selected(_vdsl)!;
        mobile = Selected(_mobile)!;
        if (vdsl != null && mobile != null && vdsl.Id != mobile.Id) return true;
        MessageBox.Show(this, "Διάλεξε δύο διαφορετικούς adapters: έναν για VDSL και έναν για το κινητό.", "NetSwitch");
        return false;
    }

    void StopRedirect()
    {
        _redirector?.Dispose();
        _redirector = null;
    }

    void Dual()
    {
        SaveGuard();
        if (!Pair(out var v, out var m)) return;
        if (!_cfg.UseDriver)
        {
            StopRedirect();
            VdslDefault(v, m);
            SetStatus("VDSL κύρια γραμμή, χωρίς driver. Άνοιξε Chrome από κινητό ή qBittorrent για downloads.");
            return;
        }
        var running = RunningGame();
        if (running != null)
        {
            MessageBox.Show(this, $"Το {running} είναι ανοιχτό και βρίσκεται στη λίστα προστασίας.", "NetSwitch");
            return;
        }
        if (_redirector == null && !ConfirmDriver()) return;
        try
        {
            StopRedirect();
            VdslDefault(v, m);
            _redirector = new Redirector(_cfg.MobileApps, m);
            _redirector.Start();
            SetStatus("Διαχωρισμός με WinDivert ενεργός (driver φορτωμένος). Κάνε pause/resume στα downloads.");
        }
        catch (Exception ex)
        {
            StopRedirect();
            SetStatus("Σφάλμα: " + ex.Message);
        }
    }

    bool ConfirmDriver()
    {
        var launchers = _cfg.MobileApps.Where(a => Launchers.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        var text = "Θα φορτωθεί ο driver WinDivert.\n\n" +
                   (launchers.Count > 0 ? $"Launchers στο «Κινητό»: {string.Join(", ", launchers)}\n\n" : "") +
                   "Τα παιχνίδια με anti-cheat μπορεί να τον απορρίψουν ή να σε κάνουν ban. Δεν υπάρχει εγγύηση.\n\nΝα συνεχίσω;";
        ShowWindow();
        return MessageBox.Show(this, text, "Προσοχή", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    // Connections are reset only when leaving "all mobile", so bound downloads keep running.
    void VdslDefault(Adapter v, Adapter m)
    {
        Net.Prefer(v, m);
        if (_defaultMobile) Net.ResetConnections(m.Ip);
        _defaultMobile = false;
    }

    void OpenChrome()
    {
        if (!Pair(out var v, out var m)) return;
        try
        {
            if (_proxy == null)
            {
                var proxy = new SocksProxy(_cfg.ChromeMobile ? m : v);
                proxy.Start();
                _proxy = proxy;
            }
            ChromeLauncher.Start();
            SetStatus($"Άνοιξε το Chrome των downloads ({(_cfg.ChromeMobile ? "κινητό" : "VDSL")}). Άφησε το NetSwitch ανοιχτό.");
        }
        catch (Exception ex)
        {
            StopProxy();
            SetStatus("Σφάλμα: " + ex.Message);
        }
    }

    void SetChrome(bool mobile)
    {
        _cfg.ChromeMobile = mobile;
        _cfg.Save();
        var line = Selected(mobile ? _mobile : _vdsl);
        if (_proxy == null || line == null) return;
        _proxy.Use(line);
        SetStatus($"Chrome downloads: {(mobile ? "κινητό" : "VDSL")}.");
    }

    async Task SetTorrent(bool mobile)
    {
        _cfg.TorrentMobile = mobile;
        _cfg.Save();
        var line = Selected(mobile ? _mobile : _vdsl);
        if (line == null) return;
        try
        {
            await QBittorrent.SetInterface(_cfg.QbPort, line.Name);
            SetStatus($"qBittorrent: {(mobile ? "κινητό" : "VDSL")}.");
        }
        catch (Exception ex)
        {
            SetStatus("Το qBittorrent δεν άλλαξε γραμμή. Είναι ανοιχτό με ενεργό Web UI; " + ex.Message);
        }
    }

    void StopProxy()
    {
        _proxy?.Dispose();
        _proxy = null;
    }

    void Single(bool useMobile)
    {
        if (!Pair(out var v, out var m)) return;
        StopRedirect();
        if (useMobile) Net.Prefer(m, v); else Net.Prefer(v, m);
        Net.ResetConnections(useMobile ? v.Ip : m.Ip);
        _defaultMobile = useMobile;
        _chromeLine.SelectedIndex = useMobile ? 1 : 0;
        _torrentLine.SelectedIndex = useMobile ? 1 : 0;
        var driver = Redirector.DriverRunning() ? "ΠΡΟΣΟΧΗ: ο driver είναι ακόμα φορτωμένος, κάνε επανεκκίνηση" : "driver ξεφορτωμένος";
        SetStatus($"Όλα από {(useMobile ? "κινητό" : "VDSL")} ({driver})");
    }

    void SetStatus(string text)
    {
        _status.Text = text;
        _status.MaximumSize = new Size(ClientSize.Width - 30, 0);
    }

    string? RunningGame()
    {
        foreach (var g in _cfg.GuardGames)
            if (Process.GetProcessesByName(g).Length > 0) return g;
        return null;
    }

    async Task Tick()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (_redirector != null && RunningGame() is { } game)
            {
                Single(false);
                _tray.ShowBalloonTip(5000, "NetSwitch", $"Άνοιξε το {game}: ο διαχωρισμός σταμάτησε.", ToolTipIcon.Warning);
            }
            var (v, m) = (Selected(_vdsl), Selected(_mobile));
            _speedV.Text = await Line("VDSL", v, _lastVdsl, x => _lastVdsl = x);
            _speedM.Text = await Line("Κινητό", m, _lastMobile, x => _lastMobile = x);
        }
        finally { _busy = false; }
    }

    static async Task<string> Line(string label, Adapter? a, long last, Action<long> store)
    {
        if (a == null) return $"{label}: —";
        try
        {
            long now = a.Nic.GetIPv4Statistics().BytesReceived;
            store(now);
            var speed = last < 0 || now < last ? 0 : (now - last) * 8 / 1_000_000.0;
            var ping = await Task.Run(() => Net.Ping(a.Ip));
            return $"{label}:  ↓ {speed:0.0} Mbps   ping {(ping < 0 ? "—" : ping + " ms")}";
        }
        catch (NetworkInformationException) { return $"{label}: αποσυνδεδεμένο"; }
    }

    async Task CheckUpdate(bool manual)
    {
        try
        {
            var started = await Updater.Check(v =>
                MessageBox.Show(this, $"Υπάρχει νέα έκδοση {v}. Να εγκατασταθεί τώρα;", "NetSwitch", MessageBoxButtons.YesNo) == DialogResult.Yes);
            if (started) Close();
            else if (manual) SetStatus("Δεν έγινε ενημέρωση.");
        }
        catch (Exception ex) { if (manual) SetStatus("Ο έλεγχος ενημέρωσης απέτυχε: " + ex.Message); }
    }
}
