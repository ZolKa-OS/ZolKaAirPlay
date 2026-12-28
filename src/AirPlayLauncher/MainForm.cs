using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace AirPlayLauncher;

/// <summary>Fenêtre principale + icône de la zone de notification. Interface construite en code (pas de designer).</summary>
public sealed class MainForm : Form
{
    private readonly PortablePaths _paths;
    private readonly LauncherSettings _settings;
    private readonly Logger _log;
    private readonly FirewallManager _fw;
    private readonly UxPlayHost _host;
    private readonly MdnsMonitor _mdns;
    private readonly NetworkDiagnostics _diag;

    // Contrôles
    private readonly TextBox _txtName = new() { Width = 260 };
    private readonly ComboBox _cmbRes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly ComboBox _cmbFps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _cmbVideo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly ComboBox _cmbAudio = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly CheckBox _chkLowLat = new() { Text = "Faible latence (-vsync no)", AutoSize = true };
    private readonly CheckBox _chkFull = new() { Text = "Plein écran", AutoSize = true };
    private readonly CheckBox _chkTakeover = new() { Text = "Autoriser la prise de main par un autre appareil", AutoSize = true };
    private readonly CheckBox _chkDebug = new() { Text = "Journal détaillé", AutoSize = true };
    private readonly CheckBox _chkAutoStart = new() { Text = "Démarrer le serveur à l'ouverture", AutoSize = true };
    private readonly CheckBox _chkAutoRestart = new() { Text = "Redémarrer automatiquement en cas de crash", AutoSize = true };
    private readonly CheckBox _chkTray = new() { Text = "Réduire dans la zone de notification", AutoSize = true };
    private readonly CheckBox _chkFwCleanup = new() { Text = "Supprimer les règles de pare-feu à la fermeture", AutoSize = true };
    private readonly Button _btnStart = new() { Text = "▶  Démarrer", Width = 160, Height = 40 };
    private readonly Button _btnDiag = new() { Text = "Diagnostic réseau", Width = 140, Height = 40 };
    private readonly Button _btnLogs = new() { Text = "Dossier des journaux", Width = 150, Height = 40 };
    private readonly Button _btnCopy = new() { Text = "Copier le journal", Width = 130, Height = 40 };
    private readonly Label _lblStatus = new() { AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold) };
    private readonly TextBox _txtLog = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(24, 24, 28),
        ForeColor = Color.Gainsboro,
    };

    private readonly NotifyIcon _tray = new();
    private readonly ToolStripMenuItem _miToggle = new("Démarrer");
    private readonly Icon _iconOn = MakeIcon(Color.FromArgb(0, 150, 80));
    private readonly Icon _iconOff = MakeIcon(Color.FromArgb(110, 110, 120));

    private bool _reallyExit;
    private bool _busy;

    private static readonly (string Key, string Label)[] Resolutions =
    {
        ("720p", "720p  (1280×720)"), ("1080p", "1080p (1920×1080)"),
        ("1440p", "1440p (2560×1440)"), ("2160p", "4K    (3840×2160)"),
    };
    private static readonly (string Key, string Label)[] VideoSinks =
    {
        ("d3d11videosink", "Direct3D 11 (recommandé)"), ("d3d12videosink", "Direct3D 12 (Alt+Entrée)"),
        ("autovideosink", "Automatique"),
    };
    private static readonly (string Key, string Label)[] AudioSinks =
    {
        ("wasapisink", "WASAPI (recommandé)"), ("directsoundsink", "DirectSound"), ("0", "Pas de son"),
    };

    public MainForm(PortablePaths paths, LauncherSettings settings, Logger log)
    {
        _paths = paths;
        _settings = settings;
        _log = log;
        _fw = new FirewallManager(log);
        _host = new UxPlayHost(paths, log);
        _mdns = new MdnsMonitor(log);
        _diag = new NetworkDiagnostics(log, paths, _fw);

        Text = "AirPlay USB - Récepteur AirPlay portable";
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(820, 640);
        Size = new Size(920, 760);
        Icon = _iconOff;

        BuildLayout();
        BuildTray();
        LoadSettingsIntoUi();

        _log.LineLogged += OnLogLine;
        _host.StateChanged += s => Ui(() => ApplyState(s));
        _host.ClientConnected += line => Ui(() =>
            _tray.ShowBalloonTip(3000, "AirPlay USB", "Appareil connecté : " + line, ToolTipIcon.Info));

        _btnStart.Click += async (_, _) => await ToggleServerAsync();
        _btnDiag.Click += async (_, _) => await RunDiagnosticsAsync(interactive: true);
        _btnLogs.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogsDir}\"") { UseShellExecute = true });
        _btnCopy.Click += (_, _) => { if (_txtLog.TextLength > 0) Clipboard.SetText(_txtLog.Text); };

        ApplyState(ServerState.Stopped);
        Shown += async (_, _) =>
        {
            _log.Info($"AirPlay USB démarré depuis {_paths.Root}");
            _log.Info($"Moteur : {(File.Exists(_paths.UxPlayExe) ? _paths.UxPlayExe : "ABSENT - lancez build_usb.ps1")}");
            if (_settings.AutoStartServer) await ToggleServerAsync();
        };
    }

    // ─────────────────────────────── Interface ───────────────────────────────

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Récepteur
        var grpRx = new GroupBox { Text = "Récepteur", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10) };
        var g = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _txtName.PlaceholderText = Environment.MachineName;
        g.Controls.Add(Lbl("Nom visible sur l'iPhone :"), 0, 0); g.Controls.Add(_txtName, 1, 0); g.SetColumnSpan(_txtName, 3);
        g.Controls.Add(Lbl("Résolution :"), 0, 1); g.Controls.Add(_cmbRes, 1, 1);
        g.Controls.Add(Lbl("Images/s :"), 2, 1); g.Controls.Add(_cmbFps, 3, 1);
        g.Controls.Add(Lbl("Sortie vidéo :"), 0, 2); g.Controls.Add(_cmbVideo, 1, 2);
        g.Controls.Add(Lbl("Sortie audio :"), 2, 2); g.Controls.Add(_cmbAudio, 3, 2);
        var flags = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        flags.Controls.AddRange(new Control[] { _chkLowLat, _chkFull, _chkTakeover, _chkDebug });
        g.Controls.Add(flags, 0, 3); g.SetColumnSpan(flags, 4);
        grpRx.Controls.Add(g);

        // Système
        var grpSys = new GroupBox { Text = "Lanceur", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10) };
        var sys = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        sys.Controls.AddRange(new Control[] { _chkAutoStart, _chkAutoRestart, _chkTray, _chkFwCleanup });
        grpSys.Controls.Add(sys);

        // Boutons + statut
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(0, 6, 0, 6) };
        _lblStatus.Margin = new Padding(16, 10, 0, 0);
        bar.Controls.AddRange(new Control[] { _btnStart, _btnDiag, _btnLogs, _btnCopy, _lblStatus });

        // Journal
        var grpLog = new GroupBox { Text = "Journal de diagnostic", Dock = DockStyle.Fill, Padding = new Padding(6) };
        grpLog.Controls.Add(_txtLog);

        root.Controls.Add(grpRx, 0, 0);
        root.Controls.Add(grpSys, 0, 1);
        root.Controls.Add(bar, 0, 2);
        root.Controls.Add(grpLog, 0, 3);
        Controls.Add(root);

        foreach (var r in Resolutions) _cmbRes.Items.Add(r.Label);
        _cmbFps.Items.AddRange(new object[] { "30", "60" });
        foreach (var v in VideoSinks) _cmbVideo.Items.Add(v.Label);
        foreach (var a in AudioSinks) _cmbAudio.Items.Add(a.Label);
    }

    private static Label Lbl(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) };

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        _miToggle.Click += async (_, _) => await ToggleServerAsync();
        menu.Items.Add(new ToolStripMenuItem("Afficher", null, (_, _) => ShowFromTray()));
        menu.Items.Add(_miToggle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quitter", null, (_, _) => { _reallyExit = true; Close(); }));
        _tray.ContextMenuStrip = menu;
        _tray.Icon = _iconOff;
        _tray.Text = "AirPlay USB - arrêté";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void LoadSettingsIntoUi()
    {
        _txtName.Text = _settings.ReceiverName;
        _cmbRes.SelectedIndex = Math.Max(0, Array.FindIndex(Resolutions, r => r.Key == _settings.Resolution));
        _cmbFps.SelectedItem = _settings.Fps.ToString();
        var vi = Array.FindIndex(VideoSinks, v => v.Key == _settings.VideoSink);
        if (vi < 0) { _cmbVideo.Items.Add(_settings.VideoSink); vi = _cmbVideo.Items.Count - 1; } // valeur perso de settings.json
        _cmbVideo.SelectedIndex = vi;
        var ai = Array.FindIndex(AudioSinks, a => a.Key == _settings.AudioSink);
        if (ai < 0) { _cmbAudio.Items.Add(_settings.AudioSink); ai = _cmbAudio.Items.Count - 1; }
        _cmbAudio.SelectedIndex = ai;
        _chkLowLat.Checked = _settings.LowLatency;
        _chkFull.Checked = _settings.Fullscreen;
        _chkTakeover.Checked = _settings.AllowTakeover;
        _chkDebug.Checked = _settings.DebugLog;
        _chkAutoStart.Checked = _settings.AutoStartServer;
        _chkAutoRestart.Checked = _settings.AutoRestart;
        _chkTray.Checked = _settings.MinimizeToTray;
        _chkFwCleanup.Checked = _settings.RemoveFirewallRulesOnExit;
    }

    private void SaveUiIntoSettings()
    {
        _settings.ReceiverName = _txtName.Text.Trim();
        _settings.Resolution = Resolutions[Math.Max(0, _cmbRes.SelectedIndex)].Key;
        _settings.Fps = int.TryParse(_cmbFps.SelectedItem as string, out var f) ? f : 60;
        _settings.VideoSink = _cmbVideo.SelectedIndex < VideoSinks.Length
            ? VideoSinks[Math.Max(0, _cmbVideo.SelectedIndex)].Key : (string)_cmbVideo.SelectedItem!;
        _settings.AudioSink = _cmbAudio.SelectedIndex < AudioSinks.Length
            ? AudioSinks[Math.Max(0, _cmbAudio.SelectedIndex)].Key : (string)_cmbAudio.SelectedItem!;
        _settings.LowLatency = _chkLowLat.Checked;
        _settings.Fullscreen = _chkFull.Checked;
        _settings.AllowTakeover = _chkTakeover.Checked;
        _settings.DebugLog = _chkDebug.Checked;
        _settings.AutoStartServer = _chkAutoStart.Checked;
        _settings.AutoRestart = _chkAutoRestart.Checked;
        _settings.MinimizeToTray = _chkTray.Checked;
        _settings.RemoveFirewallRulesOnExit = _chkFwCleanup.Checked;
        _settings.Save(_paths.SettingsFile, _log);
    }

    private void ApplyState(ServerState s)
    {
        var running = s is ServerState.Running or ServerState.Starting;
        _btnStart.Text = s switch
        {
            ServerState.Running => "■  Arrêter",
            ServerState.Starting => "Démarrage...",
            ServerState.Stopping => "Arrêt...",
            _ => "▶  Démarrer",
        };
        _btnStart.Enabled = s is ServerState.Running or ServerState.Stopped && !_busy;
        _miToggle.Text = running ? "Arrêter" : "Démarrer";
        _lblStatus.Text = s switch
        {
            ServerState.Running => $"● En ligne : « {_settings.EffectiveName} »",
            ServerState.Starting => "● Démarrage...",
            ServerState.Stopping => "● Arrêt...",
            _ => "● Arrêté",
        };
        _lblStatus.ForeColor = s == ServerState.Running ? Color.FromArgb(0, 140, 70) : Color.DimGray;

        // Réglages figés pendant que le serveur tourne (ils sont lus au démarrage)
        foreach (var c in new Control[] { _txtName, _cmbRes, _cmbFps, _cmbVideo, _cmbAudio, _chkLowLat, _chkFull, _chkTakeover, _chkDebug })
            c.Enabled = s == ServerState.Stopped;

        _tray.Icon = s == ServerState.Running ? _iconOn : _iconOff;
        Icon = _tray.Icon;
        var tip = s == ServerState.Running ? $"AirPlay USB - « {_settings.EffectiveName} »" : "AirPlay USB - arrêté";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip; // limite Windows : 63 caractères
    }

    // ─────────────────────────────── Actions ───────────────────────────────

    private async Task ToggleServerAsync()
    {
        if (_busy) return;
        _busy = true;
        _btnStart.Enabled = false;
        try
        {
            if (_host.State is ServerState.Running or ServerState.Starting)
            {
                _mdns.Stop();
                await Task.Run(_host.Stop);
                return;
            }

            SaveUiIntoSettings();
            var snapshot = _settings.Clone(); // instantané : UxPlay tourne avec ces réglages
            var ok = await Task.Run(() =>
            {
                if (!File.Exists(_paths.UxPlayExe))
                {
                    _log.Error($"Moteur absent : {_paths.UxPlayExe}. Exécutez build_usb.ps1 puis recopiez le dossier.");
                    return false;
                }
                if (!_fw.EnsureRules(_paths.UxPlayExe))
                    _log.Warn("Le pare-feu n'a pas pu être configuré entièrement : l'iPhone risque de ne pas voir le PC.");
                QuickNetworkCheck();
                return _host.Start(snapshot);
            });

            if (ok)
            {
                // Écoute mDNS 90 s : détecte isolation AP et confirme que l'iPhone cherche un récepteur
                _mdns.Start(TimeSpan.FromSeconds(90));
                _log.Info("Sur l'iPhone : Centre de contrôle > Recopie de l'écran > « " + snapshot.EffectiveName + " ».");
            }
        }
        catch (Exception ex)
        {
            _log.Error("Erreur : " + ex.Message);
        }
        finally
        {
            _busy = false;
            ApplyState(_host.State);
        }
    }

    /// <summary>Contrôle rapide avant démarrage (sans PowerShell, instantané).</summary>
    private void QuickNetworkCheck()
    {
        var ifs = NetworkDiagnostics.GetActiveInterfaces();
        if (ifs.Count == 0)
        {
            _log.Error("Aucun réseau actif : connectez le PC au même Wi-Fi que l'iPhone.");
            return;
        }
        foreach (var i in ifs.Where(i => i.Gateway != null))
            _log.Info($"Réseau : {i.Name} - {i.Address} (passerelle {i.Gateway})");
    }

    private async Task RunDiagnosticsAsync(bool interactive)
    {
        _btnDiag.Enabled = false;
        try
        {
            await Task.Run(_diag.Run);

            // Proposer la suppression des règles « Bloquer » qui visent uxplay.exe
            var blocks = await Task.Run(() => _fw.FindBlockingRules(_paths.UxPlayExe));
            if (interactive && blocks.Count > 0)
            {
                var msg = "Des règles du pare-feu BLOQUENT uxplay.exe :\n\n" +
                          string.Join("\n", blocks.Select(b => "• " + b.DisplayName + " (" + b.Profile + ")")) +
                          "\n\nLes supprimer maintenant ?";
                if (MessageBox.Show(this, msg, "AirPlay USB", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    await Task.Run(() => _fw.DeleteRulesByName(blocks.Select(b => b.Name)));
            }

            if (!_mdns.Running)
            {
                _log.Info("Écoute du trafic mDNS pendant 45 s : ouvrez « Recopie de l'écran » sur l'iPhone maintenant...");
                _mdns.Start(TimeSpan.FromSeconds(45));
            }
        }
        finally { _btnDiag.Enabled = true; }
    }

    // ─────────────────────────────── Journal ───────────────────────────────

    private void OnLogLine(LogLevel level, string line) => Ui(() =>
    {
        if (_txtLog.TextLength > 400_000)
            _txtLog.Text = _txtLog.Text[^200_000..]; // garde l'UI fluide sur de longues sessions
        _txtLog.AppendText(line + Environment.NewLine);
    });

    private void Ui(Action a)
    {
        if (IsDisposed || Disposing) return;
        if (!IsHandleCreated) { try { a(); } catch { } return; }
        if (InvokeRequired) BeginInvoke(a);
        else a();
    }

    // ─────────────────────────────── Fermeture ───────────────────────────────

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized && _chkTray.Checked) Hide();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing && _chkTray.Checked)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2000, "AirPlay USB", "Toujours actif ici. Clic droit > Quitter pour fermer.", ToolTipIcon.Info);
            return;
        }

        Cursor = Cursors.WaitCursor;
        _log.LineLogged -= OnLogLine;
        try { SaveUiIntoSettings(); } catch { }
        _mdns.Dispose();
        _host.Dispose(); // arrêt propre d'UxPlay
        if (_settings.RemoveFirewallRulesOnExit) _fw.RemoveRules();
        else if (_fw.RulesActive) _log.Info("Règles de pare-feu conservées (option désactivée).");
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosing(e);
    }

    // ─────────────────────────────── Icône ───────────────────────────────

    /// <summary>Icône dessinée en mémoire (aucun fichier .ico à embarquer).</summary>
    private static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var gfx = Graphics.FromImage(bmp))
        {
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            gfx.Clear(Color.Transparent);
            using var b = new SolidBrush(color);
            // écran
            using var path = new GraphicsPath();
            path.AddRectangle(new Rectangle(3, 4, 26, 18));
            gfx.FillPath(b, path);
            // triangle AirPlay
            using var w = new SolidBrush(Color.White);
            gfx.FillPolygon(b, new[] { new Point(16, 17), new Point(7, 30), new Point(25, 30) });
            gfx.FillPolygon(w, new[] { new Point(16, 20), new Point(11, 28), new Point(21, 28) });
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        NativeMethods.DestroyIcon(h);
        return icon;
    }
}
