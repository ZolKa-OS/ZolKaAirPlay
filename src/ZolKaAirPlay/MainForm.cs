using System.Diagnostics;

namespace ZolKaAirPlay;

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
    private readonly TextBox _txtName = new() { Width = 300, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 6, 20, 6) };
    private readonly DarkComboBox _cmbRes = new() { Width = 210 };
    private readonly DarkComboBox _cmbFps = new() { Width = 90 };
    private readonly DarkComboBox _cmbVideo = new() { Width = 240 };
    private readonly DarkComboBox _cmbAudio = new() { Width = 220 };
    private readonly DarkCheckBox _chkPin = new() { Text = "Demander un code PIN aux nouveaux appareils" };
    private readonly FlatButton _btnNewPin = new() { Text = "Nouveau code", Width = 116 };
    private readonly FlatButton _btnForget = new() { Text = "Oublier les appareils", Width = 160 };
    private readonly DarkCheckBox _chkLowLat = new() { Text = "Faible latence" };
    private readonly DarkCheckBox _chkFull = new() { Text = "Plein écran" };
    private readonly DarkCheckBox _chkTakeover = new() { Text = "Un autre appareil peut prendre la main" };
    private readonly DarkCheckBox _chkDebug = new() { Text = "Journal détaillé" };
    private readonly DarkCheckBox _chkAutoStart = new() { Text = "Démarrer le serveur à l'ouverture" };
    private readonly DarkCheckBox _chkAutoRestart = new() { Text = "Redémarrer en cas de crash" };
    private readonly DarkCheckBox _chkTray = new() { Text = "Réduire dans la zone de notification" };
    private readonly DarkCheckBox _chkFwCleanup = new() { Text = "Supprimer les règles de pare-feu à la fermeture" };
    private readonly FlatButton _btnStart = new() { Text = "Démarrer", Width = 150, Height = 46, Fill = Theme.Accent, Font = new Font("Segoe UI Semibold", 11f), Anchor = AnchorStyles.Right, Margin = new Padding(16, 0, 0, 0) };
    private readonly FlatButton _btnAdvanced = new() { Text = "Options avancées  ▾", Width = 160 };
    private readonly FlatButton _btnDiag = new() { Text = "Diagnostic réseau", Width = 140 };
    private readonly FlatButton _btnLogs = new() { Text = "Ouvrir les journaux", Width = 140 };
    private readonly FlatButton _btnCopy = new() { Text = "Copier le journal", Width = 130 };
    private readonly Label _lblStatus = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = Padding.Empty };
    private readonly Label _lblHint = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(2, 2, 0, 0) };
    private readonly Label _lblPin = new() { AutoSize = true, Font = new Font("Consolas", 20f, FontStyle.Bold), ForeColor = Theme.Text, Margin = Padding.Empty, Anchor = AnchorStyles.None };
    private readonly Label _lblPinTitle = new() { Text = "CODE PIN", AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 8f), Margin = Padding.Empty, Anchor = AnchorStyles.None };
    private readonly Card _cardAdvanced = new() { Visible = false, ColumnCount = 1 };
    private readonly RichTextBox _txtLog = new()
    {
        ReadOnly = true, WordWrap = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DetectUrls = false,
        Font = new Font("Consolas", 9f), BackColor = Theme.Surface, ForeColor = Theme.Text, HideSelection = true,
    };

    private readonly NotifyIcon _tray = new();
    private readonly ToolStripMenuItem _miToggle = new("Démarrer");
    private readonly Icon _iconOn = IconFactory.Create(Theme.Success);
    private readonly Icon _iconOff = IconFactory.Create(Theme.Disabled);

    private bool _reallyExit;
    private bool _busy;
    private bool _closing;      // arrêt en cours, fenêtre encore affichée
    private bool _shutdownDone; // tout est nettoyé, la fenêtre peut se fermer
    private Task _toggle = Task.CompletedTask;
    private string? _device;
    private ServerState _shownState;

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

        Text = "ZolKaAirPlay";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(860, 680);
        MinimumSize = new Size(800, 600);
        Icon = _iconOff;

        BuildLayout();
        BuildTray();
        LoadSettingsIntoUi();

        _log.LineLogged += OnLogLine;
        _host.StateChanged += s => Ui(() => ApplyState(s));
        _host.ClientChanged += device => Ui(() =>
        {
            if (device == _device) return;
            _device = device;
            ApplyState(_host.State);
            if (device != null) _tray.ShowBalloonTip(3000, "ZolKaAirPlay", "Appareil connecté : " + device, ToolTipIcon.Info);
        });
        _host.PinRequested += () => Ui(() =>
            _tray.ShowBalloonTip(10000, "ZolKaAirPlay", "Code PIN à saisir sur l'appareil : " + _settings.Pin, ToolTipIcon.Info));

        _btnStart.Click += async (_, _) => await ToggleServerAsync();
        _btnAdvanced.Click += (_, _) => ShowAdvanced(!_cardAdvanced.Visible);
        _chkPin.CheckedChanged += (_, _) => { _settings.PinEnabled = _chkPin.Checked; UpdatePin(); };
        _btnNewPin.Click += (_, _) => { _settings.Pin = LauncherSettings.NewPin(); SaveUiIntoSettings(); UpdatePin(); };
        _btnForget.Click += (_, _) => ForgetDevices();
        _btnDiag.Click += async (_, _) => await RunDiagnosticsAsync(interactive: true);
        _btnLogs.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogsDir}\"") { UseShellExecute = true });
        _btnCopy.Click += (_, _) => { if (_txtLog.TextLength > 0) Clipboard.SetText(_txtLog.Text); };

        ApplyState(ServerState.Stopped);
        Shown += async (_, _) =>
        {
            _log.Info($"ZolKaAirPlay démarré depuis {_paths.Root}");
            _log.Info($"Moteur : {(File.Exists(_paths.UxPlayExe) ? _paths.UxPlayExe : "ABSENT - lancez build_usb.ps1")}");
            if (_settings.AutoStartServer) await ToggleServerAsync();
        };
    }

    // ─────────────────────────────── Interface ───────────────────────────────

    private void BuildLayout()
    {
        SuspendLayout();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14, 14, 14, 4) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // État : ce qu'il faut savoir d'un coup d'œil
        var status = new Card { ColumnCount = 3 };
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.Controls.Add(Stack(_lblStatus, _lblHint), 0, 0);
        status.Controls.Add(Stack(_lblPinTitle, _lblPin), 1, 0);
        status.Controls.Add(_btnStart, 2, 0);

        // Réglages courants
        var main = new Card { ColumnCount = 1 };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var grid = Grid();
        grid.Controls.Add(Lbl("Nom sur l'iPhone"), 0, 0); grid.Controls.Add(_txtName, 1, 0); grid.SetColumnSpan(_txtName, 3);
        grid.Controls.Add(Lbl("Résolution"), 0, 1); grid.Controls.Add(_cmbRes, 1, 1);
        grid.Controls.Add(Lbl("Images/s"), 2, 1); grid.Controls.Add(_cmbFps, 3, 1);
        main.Controls.Add(grid, 0, 0);
        AddFlow(main, 1, false, _chkPin, _btnNewPin, _btnForget);
        AddFlow(main, 2, false, _chkFull);
        _txtName.PlaceholderText = Environment.MachineName;

        // Options avancées (repliées par défaut)
        _cardAdvanced.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var sinks = Grid();
        sinks.Controls.Add(Lbl("Sortie vidéo"), 0, 0); sinks.Controls.Add(_cmbVideo, 1, 0);
        sinks.Controls.Add(Lbl("Sortie audio"), 2, 0); sinks.Controls.Add(_cmbAudio, 3, 0);
        _cardAdvanced.Controls.Add(sinks, 0, 0);
        AddFlow(_cardAdvanced, 1, true, _chkLowLat, _chkTakeover, _chkDebug, _chkAutoRestart,
            _chkAutoStart, _chkTray, _chkFwCleanup);

        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        bar.Controls.AddRange(new Control[] { _btnAdvanced, _btnDiag, _btnCopy, _btnLogs });

        var log = new Card { AutoSize = false };
        log.Controls.Add(_txtLog);

        root.Controls.Add(status, 0, 0);
        root.Controls.Add(main, 0, 1);
        root.Controls.Add(_cardAdvanced, 0, 2);
        root.Controls.Add(bar, 0, 3);
        root.Controls.Add(log, 0, 4);
        Controls.Add(root);

        foreach (var r in Resolutions) _cmbRes.Items.Add(r.Label);
        _cmbFps.Items.AddRange(new object[] { "30", "60" });
        foreach (var v in VideoSinks) _cmbVideo.Items.Add(v.Label);
        foreach (var a in AudioSinks) _cmbAudio.Items.Add(a.Label);

        ResumeLayout(performLayout: true);
    }

    private static Label Lbl(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 12, 0) };

    private static TableLayoutPanel Grid()
    {
        var p = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 4, Margin = Padding.Empty };
        for (var i = 0; i < 3; i++) p.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return p;
    }

    private static void AddFlow(TableLayoutPanel p, int row, bool wrap, params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = wrap, Dock = DockStyle.Fill, Margin = Padding.Empty };
        f.Controls.AddRange(controls);
        p.Controls.Add(f, 0, row);
    }

    private static TableLayoutPanel Stack(params Control[] controls)
    {
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        for (var i = 0; i < controls.Length; i++) t.Controls.Add(controls[i], 0, i);
        return t;
    }

    internal void ShowAdvanced(bool show)
    {
        _cardAdvanced.Visible = show;
        _btnAdvanced.Text = show ? "Options avancées  ▴" : "Options avancées  ▾";
    }

    private void UpdatePin()
    {
        _lblPin.Text = _settings.Pin;
        _lblPin.Visible = _lblPinTitle.Visible = _chkPin.Checked;
        _btnNewPin.Enabled = _btnForget.Enabled = _chkPin.Checked && _shownState == ServerState.Stopped;
    }

    private void ForgetDevices()
    {
        if (MessageBox.Show(this, "Tous les appareils devront ressaisir le code PIN à leur prochaine connexion.\n\nContinuer ?",
                "ZolKaAirPlay", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            File.Delete(_paths.TrustedDevices);
            _log.Ok("Appareils autorisés oubliés.");
        }
        catch (Exception ex) { _log.Error("Impossible d'oublier les appareils : " + ex.Message); }
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()), ForeColor = Theme.Text };
        _miToggle.Click += async (_, _) => await ToggleServerAsync();
        menu.Items.Add(new ToolStripMenuItem("Afficher", null, (_, _) => ShowFromTray()));
        menu.Items.Add(_miToggle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quitter", null, (_, _) => { _reallyExit = true; Close(); }));
        _tray.ContextMenuStrip = menu;
        _tray.Icon = _iconOff;
        _tray.Text = "ZolKaAirPlay - arrêté";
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
        _chkPin.Checked = _settings.PinEnabled;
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
        _settings.PinEnabled = _chkPin.Checked;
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
        if (_closing) return;
        _shownState = s;
        var running = s is ServerState.Running or ServerState.Starting;
        _btnStart.Text = s switch
        {
            ServerState.Running => "Arrêter",
            ServerState.Starting => "Démarrage...",
            ServerState.Stopping => "Arrêt...",
            _ => "Démarrer",
        };
        _btnStart.Fill = running ? Theme.Input : Theme.Accent;
        _btnStart.Enabled = !_busy && s is (ServerState.Running or ServerState.Stopped);
        _miToggle.Text = running ? "Arrêter" : "Démarrer";

        (_lblStatus.Text, _lblStatus.ForeColor, _lblHint.Text) = s switch
        {
            ServerState.Running when _device != null => (_device, Theme.Success, "Connecté à ce PC"),
            ServerState.Running => ("En attente d'un appareil", Theme.Text,
                $"iPhone : Centre de contrôle > Recopie de l'écran > « {_settings.EffectiveName} »"),
            ServerState.Starting => ("Démarrage...", Theme.Text, "Préparation du pare-feu et du moteur"),
            ServerState.Stopping => ("Arrêt...", Theme.Text, "Fermeture du moteur"),
            _ => ("Arrêté", Theme.Muted, "Cliquez sur Démarrer pour recevoir l'écran d'un iPhone ou iPad"),
        };

        // Réglages figés pendant que le serveur tourne (ils sont lus au démarrage)
        _txtName.ReadOnly = s != ServerState.Stopped; // Enabled = false repasserait le champ en gris clair
        foreach (var c in new Control[] { _cmbRes, _cmbFps, _cmbVideo, _cmbAudio, _chkPin, _chkLowLat, _chkFull, _chkTakeover, _chkDebug })
            c.Enabled = s == ServerState.Stopped;
        UpdatePin();

        _tray.Icon = s == ServerState.Running ? _iconOn : _iconOff;
        Icon = _tray.Icon;
        var tip = "ZolKaAirPlay - " + (s != ServerState.Running ? "arrêté" : _device ?? $"« {_settings.EffectiveName} »");
        _tray.Text = tip.Length > 63 ? tip[..63] : tip; // limite de sécurité : 63 caractères
    }

    /// <summary>Aperçu d'un état sans moteur (captures d'écran du README).</summary>
    internal void Preview(ServerState s, string? device)
    {
        _txtLog.Clear(); // pas de chemin personnel dans les captures
        _device = device;
        ApplyState(s);
    }

    // ─────────────────────────────── Actions ───────────────────────────────

    private Task ToggleServerAsync()
    {
        if (_busy || _closing) return Task.CompletedTask;
        return _toggle = ToggleServerCoreAsync();
    }

    private async Task ToggleServerCoreAsync()
    {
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
                if (MessageBox.Show(this, msg, "ZolKaAirPlay", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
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
        {
            // garde l'UI fluide sur de longues sessions (ReadOnly bloque la suppression)
            _txtLog.ReadOnly = false;
            _txtLog.Select(0, _txtLog.GetFirstCharIndexFromLine(_txtLog.GetLineFromCharIndex(200_000)));
            _txtLog.SelectedText = "";
            _txtLog.ReadOnly = true;
        }
        _txtLog.Select(_txtLog.TextLength, 0);
        _txtLog.SelectionColor = Theme.ForLevel(level);
        _txtLog.AppendText(line + Environment.NewLine);
        _txtLog.ScrollToCaret();
    });

    private void Ui(Action a)
    {
        if (IsDisposed || Disposing) return;
        if (!IsHandleCreated) { try { a(); } catch { } return; }
        if (InvokeRequired) BeginInvoke(a);
        else a();
    }

    // ─────────────────────────────── Fermeture ───────────────────────────────

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(this);
        Theme.DarkScrollBars(_txtLog);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized && _chkTray.Checked) Hide();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && !_closing && e.CloseReason == CloseReason.UserClosing && _chkTray.Checked)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2000, "ZolKaAirPlay", "Toujours actif ici. Clic droit > Quitter pour fermer.", ToolTipIcon.Info);
            return;
        }

        if (_shutdownDone)
        {
            base.OnFormClosing(e);
            return;
        }

        if (!_closing)
        {
            _closing = true;
            _mdns.Dispose();
            try { SaveUiIntoSettings(); } catch { }
        }
        if (e.CloseReason == CloseReason.WindowsShutDown)
        {
            // Windows n'attend pas : nettoyage immédiat, sans repasser par la boucle de messages
            Cleanup();
            base.OnFormClosing(e);
            return;
        }

        // Arrêt en arrière-plan : la fenêtre reste réactive, puis se ferme d'elle-même
        e.Cancel = true;
        if (!Enabled) return; // déjà en cours
        Enabled = false;
        _lblStatus.Text = "Fermeture...";
        _lblHint.Text = "Arrêt du moteur et nettoyage du pare-feu";
        _ = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        try
        {
            await _toggle; // un démarrage en cours doit finir, sinon UxPlay survivrait au nettoyage
            await Task.Run(Cleanup);
        }
        catch (Exception ex) { _log.Error("Fermeture : " + ex.Message); }
        _shutdownDone = true;
        Close();
    }

    private void Cleanup()
    {
        try { _host.Dispose(); } // arrêt propre d'UxPlay
        catch (Exception ex) { _log.Error("Arrêt du moteur : " + ex.Message); }
        if (_settings.RemoveFirewallRulesOnExit) _fw.RemoveRules();
        else if (_fw.RulesActive) _log.Info("Règles de pare-feu conservées (option désactivée).");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _log.LineLogged -= OnLogLine;
            _tray.Visible = false;
            _tray.Dispose();
            _iconOn.Dispose();
            _iconOff.Dispose();
        }
        base.Dispose(disposing);
    }
}
