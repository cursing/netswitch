using System.Diagnostics;
using System.Net.NetworkInformation;

namespace NetSwitch;

public sealed class MainForm : Form
{
    const int W = 660;
    static readonly string[] Launchers = { "steam", "steamwebhelper", "EpicGamesLauncher", "Battle.net", "EADesktop", "upc", "RiotClientServices", "GalaxyClient" };

    readonly Settings _cfg = Settings.Load();
    Redirector? _redirector;
    SocksProxy? _proxy;
    bool _defaultMobile, _loading, _quiet, _working, _ticking, _gameOpen, _downloading;
    Adapter? _v, _m;
    long _rxV = -1, _rxM = -1, _totalM = -1, _downloadBytes;
    int _fastSeconds, _slowSeconds, _count, _pingV = -1, _pingM = -1, _warned;

    readonly ComboBox _vdsl = Combo(300), _mobile = Combo(300);
    readonly ComboBox _chromeLine = Combo(120, "VDSL", "Κινητό"), _torrentLine = Combo(120, "VDSL", "Κινητό");
    readonly ComboBox _onGame = Combo(300, "Τίποτα", "Σταμάτα τον driver", "Όλα στο VDSL");
    readonly ComboBox _onMobile = Combo(300, "Τίποτα", "Gaming + Download", "Όλα από κινητό");
    readonly ComboBox _onLimit = Combo(300, "Μόνο ειδοποίηση", "Όλα στο VDSL");
    readonly RadioButton _noDriver = new() { Text = "Χωρίς driver (Chrome και torrent)", AutoSize = true };
    readonly RadioButton _driver = new() { Text = "Με WinDivert (εφαρμογές της λίστας)", AutoSize = true };
    readonly SpeedCard _cardV = new() { Size = new Size(326, 76) }, _cardM = new() { Size = new Size(326, 76) };
    readonly SpeedGraph _graph = new() { Size = new Size(W, 110) };
    readonly UsageBar _usage = new() { Size = new Size(W, 46) };
    readonly BusyBar _status = new() { Size = new Size(W, 54) };
    readonly DataGridView _grid = new()
    {
        Size = new Size(W, 170), AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EditMode = DataGridViewEditMode.EditOnEnter,
        BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false
    };
    readonly TextBox _guard = new() { Width = W, BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "π.χ. cs2, FortniteClient-Win64-Shipping" };
    readonly NumericUpDown _limit = new() { Width = 90, Maximum = 2000 };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _fade = new() { Interval = 15 };
    readonly NotifyIcon _tray = new() { Icon = SystemIcons.Application, Text = "NetSwitch", Visible = true };
    readonly List<(FlatButton Tab, Panel Page)> _pages = new();

    public MainForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"NetSwitch {Updater.Current.ToString(3)}";
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(W + 40, 780);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Opacity = 0;

        var home = Page();
        var rules = Page();
        var options = Page();
        BuildHome(home);
        BuildRules(rules);
        BuildOptions(options);

        var nav = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(12, 10, 0, 0) };
        nav.Controls.Add(new Label { Text = "NetSwitch", AutoSize = true, ForeColor = Theme.Yellow, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = new Padding(0, 0, 24, 0) });
        foreach (var (name, page) in new[] { ("Αρχική", home), ("Κανόνες", rules), ("Ρυθμίσεις", options) })
        {
            var tab = new FlatButton { Text = name };
            tab.Click += (_, _) => Select(page);
            nav.Controls.Add(tab);
            _pages.Add((tab, page));
        }
        Controls.AddRange(new Control[] { home, rules, options, nav });
        Select(home);
        ResumeLayout(false);
        PerformLayout();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Άνοιγμα", null, (_, _) => ShowWindow());
        menu.Items.Add("Gaming + Download", null, async (_, _) => await Dual());
        menu.Items.Add("Όλα από VDSL", null, async (_, _) => await Single(false));
        menu.Items.Add("Όλα από κινητό", null, async (_, _) => await Single(true));
        menu.Items.Add("Έξοδος", null, (_, _) => Close());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };

        _fade.Tick += (_, _) => { Opacity = Math.Min(1, Opacity + 0.07); if (Opacity >= 1) _fade.Stop(); };
        _timer.Tick += async (_, _) => await Tick();
        Load += async (_, _) =>
        {
            Theme.DarkTitle(Handle);
            bool tray = Environment.GetCommandLineArgs().Contains("--tray");
            if (tray) { WindowState = FormWindowState.Minimized; Hide(); Opacity = 1; }
            else _fade.Start();
            await Work("Φόρτωση…", () => Task.Run(Redirector.UnloadDriver));
            LoadAdapters();
            LoadApps();
            (_v, _m) = (Selected(_vdsl), Selected(_mobile));
            ShowUsage();
            Status("Κανονική λειτουργία Windows");
            _timer.Start();
            await CheckUpdate(false);
        };
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            SaveGuard();
            _cfg.Save();
            StopProxy();
            StopRedirect();
            var (v, m) = (Selected(_vdsl), Selected(_mobile));
            if (v != null && m != null) Net.AutoMetric(v, m);
            if (_cfg.TorrentMobile && v != null)
                try { QBittorrent.SetInterface(_cfg.QbPort, v.Name).Wait(3000); } catch { /* qBittorrent closed */ }
            _tray.Visible = false;
        };
    }

    // ---------- layout ----------

    static ComboBox Combo(int width, params object[] items)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = width, FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Panel, ForeColor = Theme.Text
        };
        c.Items.AddRange(items);
        return c;
    }

    static FlowLayoutPanel Page() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(12, 6, 0, 6)
    };

    static FlowLayoutPanel Row(params Control[] c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(c);
        return p;
    }

    static Label Caption(string text, int width = 0) => new()
    {
        Text = text, AutoSize = width == 0, Width = width, ForeColor = Theme.Muted, Margin = new Padding(0, 4, 8, 6)
    };

    static Label Heading(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Theme.Yellow, Font = new Font("Segoe UI", 11, FontStyle.Bold), Margin = new Padding(0, 12, 0, 6)
    };

    static FlatButton Btn(string text, Func<Task> click, bool accent = false)
    {
        var b = new FlatButton { Text = text, Accent = accent };
        b.Click += async (_, _) => await click();
        return b;
    }

    void Select(Panel page)
    {
        foreach (var (tab, p) in _pages)
        {
            p.Visible = p == page;
            tab.Accent = p == page;
        }
    }

    void BuildHome(Panel page)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Εφαρμογή", ReadOnly = true, FillWeight = 65 });
        var choice = new DataGridViewComboBoxColumn { HeaderText = "Γραμμή", FillWeight = 35, FlatStyle = FlatStyle.Flat };
        choice.Items.AddRange("VDSL", "Κινητό");
        _grid.Columns.Add(choice);
        _grid.BackgroundColor = Theme.Deep;
        _grid.GridColor = Theme.Panel;
        _grid.DefaultCellStyle.BackColor = Theme.Deep;
        _grid.DefaultCellStyle.ForeColor = Theme.Text;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.Panel;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Yellow;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Panel;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Muted;
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += async (_, e) => await OnChoice(e);

        page.Controls.Add(Row(Caption("VDSL", 70), _vdsl));
        page.Controls.Add(Row(Caption("Κινητό", 70), _mobile));
        page.Controls.Add(Row(_cardV, _cardM));
        page.Controls.Add(_graph);
        page.Controls.Add(_usage);
        page.Controls.Add(Row(Btn("Gaming + Download", Dual, true),
                              Btn("Όλα από VDSL", () => Single(false)),
                              Btn("Όλα από κινητό", () => Single(true))));
        page.Controls.Add(_status);
        page.Controls.Add(Row(_noDriver, _driver));
        page.Controls.Add(Row(Caption("Chrome", 90), _chromeLine, Btn("Άνοιγμα παραθύρου downloads", OpenChrome)));
        page.Controls.Add(Row(Caption("qBittorrent", 90), _torrentLine));
        page.Controls.Add(_grid);
        page.Controls.Add(Row(Btn("Ανανέωση λίστας", () => { LoadAdapters(); LoadApps(); return Task.CompletedTask; })));

        _chromeLine.SelectedIndex = _cfg.ChromeMobile ? 1 : 0;
        _torrentLine.SelectedIndex = _cfg.TorrentMobile ? 1 : 0;
        _chromeLine.SelectedIndexChanged += (_, _) => SetChrome(_chromeLine.SelectedIndex == 1);
        _torrentLine.SelectedIndexChanged += async (_, _) => await SetTorrent(_torrentLine.SelectedIndex == 1);
        _driver.Checked = _cfg.UseDriver;
        _noDriver.Checked = !_cfg.UseDriver;
        _grid.Enabled = _cfg.UseDriver;
        _driver.CheckedChanged += async (_, _) =>
        {
            _cfg.UseDriver = _driver.Checked;
            _cfg.Save();
            _grid.Enabled = _driver.Checked;
            if (!_driver.Checked && _redirector != null)
            {
                await Work("Ξεφόρτωση του driver…", () => Task.Run(StopRedirect));
                Status("Ο driver ξεφορτώθηκε.");
                Notify(_cfg.NotifyDriver, "Driver", "Ο driver ξεφορτώθηκε.");
            }
        };
        _vdsl.SelectedIndexChanged += (_, _) => SaveAdapters();
        _mobile.SelectedIndexChanged += (_, _) => SaveAdapters();
    }

    void BuildRules(Panel page)
    {
        void Rule(ComboBox box, string title, int value, Action<int> save)
        {
            page.Controls.Add(Heading(title));
            page.Controls.Add(box);
            box.SelectedIndex = Math.Clamp(value, 0, box.Items.Count - 1);
            box.SelectedIndexChanged += (_, _) => { save(box.SelectedIndex); _cfg.Save(); };
        }
        Rule(_onGame, "Όταν ανοίγει παιχνίδι της λίστας", _cfg.OnGame, i => _cfg.OnGame = i);
        page.Controls.Add(Caption("Ονόματα exe των παιχνιδιών, με κόμμα:"));
        page.Controls.Add(_guard);
        _guard.BackColor = Theme.Panel;
        _guard.ForeColor = Theme.Text;
        _guard.Text = string.Join(", ", _cfg.GuardGames);
        _guard.Leave += (_, _) => SaveGuard();
        Rule(_onMobile, "Όταν συνδέεται το κινητό", _cfg.OnMobile, i => _cfg.OnMobile = i);
        Rule(_onLimit, "Όταν φτάνω το ημερήσιο όριο δεδομένων", _cfg.OnLimit, i => _cfg.OnLimit = i);
        page.Controls.Add(Row(Caption("Όριο σε GB (0 = χωρίς όριο)", 220), _limit));
        _limit.BackColor = Theme.Panel;
        _limit.ForeColor = Theme.Text;
        _limit.Value = Math.Clamp(_cfg.DailyLimitGb, 0, 2000);
        _limit.ValueChanged += (_, _) => { _cfg.DailyLimitGb = (int)_limit.Value; _warned = 0; _cfg.Save(); ShowUsage(); };
    }

    void BuildOptions(Panel page)
    {
        CheckBox Check(string text, bool value, Action<bool> save)
        {
            var c = new CheckBox { Text = text, AutoSize = true, Checked = value };
            c.CheckedChanged += (_, _) => { save(c.Checked); _cfg.Save(); };
            page.Controls.Add(c);
            return c;
        }
        page.Controls.Add(Heading("Ειδοποιήσεις"));
        Check("Αλλαγή γραμμής", _cfg.NotifySwitch, x => _cfg.NotifySwitch = x);
        Check("Φόρτωση και ξεφόρτωση του driver", _cfg.NotifyDriver, x => _cfg.NotifyDriver = x);
        Check("Download ξεκίνησε ή τελείωσε", _cfg.NotifyDownloads, x => _cfg.NotifyDownloads = x);
        Check("Σύνδεση και αποσύνδεση adapter", _cfg.NotifyAdapters, x => _cfg.NotifyAdapters = x);
        Check("Ήχος", _cfg.Sound, x => _cfg.Sound = x);
        Check("Σίγαση όσο τρέχει παιχνίδι της λίστας", _cfg.QuietWhileGaming, x => _cfg.QuietWhileGaming = x);
        page.Controls.Add(Btn("Δοκιμή ειδοποίησης", () => { Toast.Pop("NetSwitch", "Έτσι φαίνονται οι ειδοποιήσεις.", _cfg.Sound); return Task.CompletedTask; }));

        page.Controls.Add(Heading("Πρόγραμμα"));
        var startup = new CheckBox { Text = "Εκκίνηση με τα Windows", AutoSize = true };
        startup.Checked = Net.Run("schtasks", "/query /tn NetSwitch /fo csv /nh").StartsWith("\"\\NetSwitch\"");
        startup.CheckedChanged += (_, _) =>
            Net.Run("schtasks", startup.Checked
                ? $"/create /f /sc onlogon /rl highest /tn NetSwitch /tr \"\\\"{Environment.ProcessPath}\\\" --tray\""
                : "/delete /f /tn NetSwitch");
        page.Controls.Add(startup);
        var port = new NumericUpDown { Width = 90, Minimum = 1, Maximum = 65535, Value = Math.Clamp(_cfg.QbPort, 1, 65535), BackColor = Theme.Panel, ForeColor = Theme.Text };
        port.ValueChanged += (_, _) => { _cfg.QbPort = (int)port.Value; _cfg.Save(); };
        page.Controls.Add(Row(Caption("Θύρα Web UI του qBittorrent", 220), port));
        page.Controls.Add(Caption("qBittorrent (μία φορά): Tools, Options, Web UI, IP 127.0.0.1 και «Bypass authentication for clients on localhost»."));
        page.Controls.Add(Btn("Έλεγχος ενημέρωσης", () => CheckUpdate(true)));
    }

    // ---------- helpers ----------

    void ShowWindow() { Show(); Opacity = 1; WindowState = FormWindowState.Normal; Activate(); }

    static Adapter? Selected(ComboBox c) => c.SelectedItem as Adapter;

    void Status(string text) => _status.Show(text, false);

    void Notify(bool enabled, string title, string body)
    {
        if (!enabled || (_cfg.QuietWhileGaming && _gameOpen)) return;
        Toast.Pop(title, body, _cfg.Sound);
    }

    // Runs a slow action with the loading bar. Only one at a time.
    async Task Work(string text, Func<Task> action)
    {
        _working = true;
        _status.Show(text, true);
        UseWaitCursor = true;
        try { await action(); }
        finally
        {
            _working = false;
            UseWaitCursor = false;
            _status.Show(text, false);
        }
    }

    void LoadAdapters()
    {
        _loading = true;
        var list = Net.Adapters();
        foreach (var (box, id) in new[] { (_vdsl, _cfg.VdslId), (_mobile, _cfg.MobileId) })
        {
            box.Items.Clear();
            box.Items.AddRange(list.Cast<object>().ToArray());
            box.SelectedItem = list.FirstOrDefault(a => a.Id == id);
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
        (_v, _m) = (Selected(_vdsl), Selected(_mobile));
        (_rxV, _rxM, _totalM) = (-1, -1, -1);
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

    async Task OnChoice(DataGridViewCellEventArgs e)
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
        if (_redirector != null) await Dual();   // apply at once
    }

    bool Pair(out Adapter vdsl, out Adapter mobile)
    {
        vdsl = Selected(_vdsl)!;
        mobile = Selected(_mobile)!;
        if (vdsl != null && mobile != null && vdsl.Id != mobile.Id) return true;
        ShowWindow();
        MessageBox.Show(this, "Διάλεξε δύο διαφορετικούς adapters: έναν για VDSL και έναν για το κινητό.", "NetSwitch");
        return false;
    }

    // ---------- actions ----------

    void StopRedirect()
    {
        _redirector?.Dispose();
        _redirector = null;
    }

    void StopProxy()
    {
        _proxy?.Dispose();
        _proxy = null;
    }

    async Task Dual()
    {
        if (_working) return;
        SaveGuard();
        if (!Pair(out var v, out var m)) return;
        if (!_cfg.UseDriver)
        {
            await Work("Εφαρμογή ρυθμίσεων…", () => Task.Run(() => { StopRedirect(); VdslDefault(v, m); }));
            Status("VDSL κύρια γραμμή, χωρίς driver. Κατέβασε από το Chrome των downloads ή το qBittorrent.");
            Notify(_cfg.NotifySwitch, "Gaming + Download", "VDSL κύρια γραμμή, χωρίς driver.");
            return;
        }
        var running = RunningGame();
        if (running != null)
        {
            ShowWindow();
            MessageBox.Show(this, $"Το {running} είναι ανοιχτό και βρίσκεται στη λίστα προστασίας.", "NetSwitch");
            return;
        }
        if (_redirector == null && !ConfirmDriver()) return;
        try
        {
            await Work("Φόρτωση του driver…", () => Task.Run(() =>
            {
                StopRedirect();
                VdslDefault(v, m);
                var r = new Redirector(_cfg.MobileApps.ToList(), m);
                try { r.Start(); }
                catch { r.Dispose(); throw; }
                _redirector = r;
            }));
            Status("Διαχωρισμός με WinDivert ενεργός (driver φορτωμένος). Κάνε pause/resume στα downloads.");
            Notify(_cfg.NotifyDriver, "Driver", "Ο WinDivert φορτώθηκε.");
        }
        catch (Exception ex)
        {
            Status("Σφάλμα: " + ex.Message);
            Notify(_cfg.NotifyDriver, "Ο driver δεν φορτώθηκε", ex.Message);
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

    async Task Single(bool useMobile)
    {
        if (_working || !Pair(out var v, out var m)) return;
        var line = useMobile ? "κινητό" : "VDSL";
        await Work($"Μεταφορά όλων στο {line}…", () => Task.Run(() =>
        {
            StopRedirect();
            if (useMobile) Net.Prefer(m, v); else Net.Prefer(v, m);
            Net.ResetConnections(useMobile ? v.Ip : m.Ip);
        }));
        _defaultMobile = useMobile;
        _quiet = true;
        _chromeLine.SelectedIndex = useMobile ? 1 : 0;
        _torrentLine.SelectedIndex = useMobile ? 1 : 0;
        _quiet = false;
        var loaded = await Task.Run(Redirector.DriverRunning);
        Status($"Όλα από {line} ({(loaded ? "ΠΡΟΣΟΧΗ: ο driver είναι ακόμα φορτωμένος, κάνε επανεκκίνηση" : "driver ξεφορτωμένος")})");
        Notify(_cfg.NotifySwitch, "Αλλαγή γραμμής", $"Όλα από {line}.");
    }

    Task OpenChrome()
    {
        if (!Pair(out var v, out var m)) return Task.CompletedTask;
        try
        {
            if (_proxy == null)
            {
                var proxy = new SocksProxy(_cfg.ChromeMobile ? m : v);
                proxy.Start();
                _proxy = proxy;
            }
            ChromeLauncher.Start();
            Status($"Άνοιξε το Chrome των downloads ({(_cfg.ChromeMobile ? "κινητό" : "VDSL")}). Άφησε το NetSwitch ανοιχτό.");
        }
        catch (Exception ex)
        {
            StopProxy();
            Status("Σφάλμα: " + ex.Message);
        }
        return Task.CompletedTask;
    }

    void SetChrome(bool mobile)
    {
        _cfg.ChromeMobile = mobile;
        _cfg.Save();
        var line = Selected(mobile ? _mobile : _vdsl);
        if (_proxy == null || line == null) return;
        _proxy.Use(line);
        if (_quiet) return;
        Status($"Chrome downloads: {(mobile ? "κινητό" : "VDSL")}.");
        Notify(_cfg.NotifySwitch, "Chrome", mobile ? "Κατεβάζει από το κινητό." : "Κατεβάζει από το VDSL.");
    }

    async Task SetTorrent(bool mobile)
    {
        bool quiet = _quiet;
        _cfg.TorrentMobile = mobile;
        _cfg.Save();
        var line = Selected(mobile ? _mobile : _vdsl);
        if (line == null) return;
        try
        {
            await QBittorrent.SetInterface(_cfg.QbPort, line.Name);
            if (quiet) return;
            Status($"qBittorrent: {(mobile ? "κινητό" : "VDSL")}.");
            Notify(_cfg.NotifySwitch, "qBittorrent", mobile ? "Κατεβάζει από το κινητό." : "Κατεβάζει από το VDSL.");
        }
        catch (Exception ex)
        {
            if (!quiet) Status("Το qBittorrent δεν άλλαξε γραμμή. Είναι ανοιχτό με ενεργό Web UI; " + ex.Message);
        }
    }

    // ---------- monitoring ----------

    string? RunningGame()
    {
        foreach (var g in _cfg.GuardGames)
            if (Process.GetProcessesByName(g).Length > 0) return g;
        return null;
    }

    async Task Tick()
    {
        if (_ticking || _working) return;
        _ticking = true;
        try
        {
            _count++;
            await CheckGame();
            if (_count % 3 == 0) await CheckAdapters();
            await Measure();
            if (_count % 30 == 0) _cfg.Save();
        }
        catch (Exception ex) { Status("Σφάλμα: " + ex.Message); }
        finally { _ticking = false; }
    }

    async Task CheckGame()
    {
        var game = RunningGame();
        bool started = game != null && !_gameOpen;
        _gameOpen = game != null;
        // The driver never stays loaded unnoticed while a listed game runs, unless the rule says "nothing".
        if (game == null || _cfg.OnGame == 0) return;
        if (_cfg.OnGame == 2 && started) await Single(false);
        else if (_redirector != null)
        {
            await Work("Ξεφόρτωση του driver…", () => Task.Run(StopRedirect));
            Status($"Άνοιξε το {game}: ο driver ξεφορτώθηκε.");
        }
        else return;
        if (_cfg.NotifyDriver && !_cfg.QuietWhileGaming) Toast.Pop("Άνοιξε παιχνίδι", game, _cfg.Sound);
    }

    async Task CheckAdapters()
    {
        var list = await Task.Run(Net.Adapters);
        var v = list.FirstOrDefault(a => a.Id == _cfg.VdslId);
        var m = list.FirstOrDefault(a => a.Id == _cfg.MobileId);
        bool vChanged = v?.Ip.ToString() != _v?.Ip.ToString(), mChanged = m?.Ip.ToString() != _m?.Ip.ToString();
        if (!vChanged && !mChanged) return;
        bool mobileArrived = _m == null && m != null;
        if (vChanged) Notify(_cfg.NotifyAdapters, "VDSL", v == null ? "Αποσυνδέθηκε." : "Συνδέθηκε.");
        if (mChanged) Notify(_cfg.NotifyAdapters, "Κινητό", m == null ? "Αποσυνδέθηκε." : "Συνδέθηκε.");
        if (_redirector != null) await Work("Ξεφόρτωση του driver…", () => Task.Run(StopRedirect));
        StopProxy();
        LoadAdapters();
        (_v, _m) = (v, m);
        (_rxV, _rxM, _totalM) = (-1, -1, -1);
        Status("Άλλαξαν οι συνδέσεις. Διάλεξε ξανά λειτουργία.");
        if (!mobileArrived || v == null) return;
        if (_cfg.OnMobile == 1) await Dual();
        else if (_cfg.OnMobile == 2) await Single(true);
    }

    static (long Rx, long Total) Bytes(Adapter a)
    {
        var s = a.Nic.GetIPv4Statistics();
        return (s.BytesReceived, s.BytesReceived + s.BytesSent);
    }

    static double Mbps(long now, long before) => before < 0 || now < before ? 0 : (now - before) * 8 / 1_000_000.0;

    async Task Measure()
    {
        double dv = 0, dm = 0;
        long got = 0;
        try
        {
            if (_v != null)
            {
                var b = Bytes(_v);
                dv = Mbps(b.Rx, _rxV);
                _rxV = b.Rx;
            }
            if (_m != null)
            {
                var b = Bytes(_m);
                dm = Mbps(b.Rx, _rxM);
                if (_rxM >= 0 && b.Rx >= _rxM) got = b.Rx - _rxM;
                CountUsage(_totalM < 0 || b.Total < _totalM ? 0 : b.Total - _totalM);
                (_rxM, _totalM) = (b.Rx, b.Total);
            }
        }
        catch (NetworkInformationException) { return; }

        if (_count % 2 == 0)
        {
            var (v, m) = (_v, _m);
            (_pingV, _pingM) = await Task.Run(() => (v == null ? -1 : Net.Ping(v.Ip), m == null ? -1 : Net.Ping(m.Ip)));
        }
        static string Ping(int p) => p < 0 ? "—" : p + " ms";
        _cardV.Set($"VDSL · ping {Ping(_pingV)}", _v == null ? "εκτός" : $"{dv:0.0} Mbps", false);
        _cardM.Set($"Κινητό · ping {Ping(_pingM)}", _m == null ? "εκτός" : $"{dm:0.0} Mbps", _m != null);
        _graph.Add(dv, dm);
        ShowUsage();
        WatchDownload(dm, got);
        await CheckLimit();
    }

    // A download is a sustained transfer on the mobile line: over 8 Mbps for 3 s, ended after 15 s below 1 Mbps.
    void WatchDownload(double mbps, long bytes)
    {
        if (_downloading) _downloadBytes += bytes;
        _fastSeconds = mbps > 8 ? _fastSeconds + 1 : 0;
        _slowSeconds = mbps < 1 ? _slowSeconds + 1 : 0;
        if (!_downloading && _fastSeconds >= 3)
        {
            _downloading = true;
            _downloadBytes = 0;
            Notify(_cfg.NotifyDownloads, "Το download ξεκίνησε", $"Κινητό · {mbps:0} Mbps");
        }
        else if (_downloading && _slowSeconds >= 15)
        {
            _downloading = false;
            Notify(_cfg.NotifyDownloads, "Το download τελείωσε", $"Κινητό · {Size_(_downloadBytes)}");
        }
    }

    static string Size_(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";

    void CountUsage(long bytes)
    {
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        if (_cfg.UsageDay != day) { _cfg.UsageDay = day; _cfg.DayBytes = 0; _warned = 0; }
        if (_cfg.UsageMonth != day[..7]) { _cfg.UsageMonth = day[..7]; _cfg.MonthBytes = 0; }
        _cfg.DayBytes += bytes;
        _cfg.MonthBytes += bytes;
    }

    void ShowUsage()
    {
        double limit = _cfg.DailyLimitGb * (double)(1L << 30);
        var today = _cfg.UsageDay == DateTime.Now.ToString("yyyy-MM-dd") ? _cfg.DayBytes : 0;
        var of = limit > 0 ? $" από {_cfg.DailyLimitGb} GB" : "";
        _usage.Set(limit > 0 ? today / limit : 0,
            $"Δεδομένα κινητού σήμερα: {Size_(today)}{of}   ·   μήνα: {Size_(_cfg.MonthBytes)}");
    }

    async Task CheckLimit()
    {
        if (_cfg.DailyLimitGb == 0) return;
        double used = _cfg.DayBytes / (_cfg.DailyLimitGb * (double)(1L << 30));
        int level = used >= 1 ? 2 : used >= 0.8 ? 1 : 0;
        if (level <= _warned) return;
        _warned = level;
        Notify(true, "Δεδομένα κινητού", level == 2 ? "Έφτασες το ημερήσιο όριο." : "Πέρασες το 80% του ορίου.");
        if (level == 2 && _cfg.OnLimit == 1) await Single(false);
    }

    async Task CheckUpdate(bool manual)
    {
        try
        {
            if (manual) _status.Show("Έλεγχος ενημέρωσης…", true);
            var started = await Updater.Check(v =>
            {
                ShowWindow();
                var yes = MessageBox.Show(this, $"Υπάρχει νέα έκδοση {v}. Να εγκατασταθεί τώρα;", "NetSwitch", MessageBoxButtons.YesNo) == DialogResult.Yes;
                if (yes) _status.Show("Κατέβασμα της ενημέρωσης…", true);
                return yes;
            });
            if (started) Close();
            else if (manual) Status("Δεν έγινε ενημέρωση.");
        }
        catch (Exception ex) { if (manual) Status("Ο έλεγχος ενημέρωσης απέτυχε: " + ex.Message); }
    }
}
