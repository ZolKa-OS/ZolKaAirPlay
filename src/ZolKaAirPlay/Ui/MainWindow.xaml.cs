using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace ZolKaAirPlay.Ui;

/// <summary>Menu principal : affiche l'état du <see cref="ServerController"/> et édite les réglages.</summary>
public partial class MainWindow : GlassWindow
{
    private readonly ServerController _server;
    private readonly LogBuffer _log;
    private readonly TrayIcon _tray;
    private LogWindow? _logWindow;
    private bool _reallyExit, _closing, _shutdownDone, _pulsing;

    private static readonly (string Key, string Label)[] Resolutions =
    {
        ("720p", "720p (1280 × 720)"), ("1080p", "1080p (1920 × 1080)"),
        ("1440p", "1440p (2560 × 1440)"), ("2160p", "4K (3840 × 2160)"),
    };
    private static readonly (string Key, string Label)[] FrameRates = { ("30", "30"), ("60", "60"), ("120", "120") };
    private static readonly (string Key, string Label)[] VideoSinks =
    {
        ("d3d11videosink", "Direct3D 11"), ("d3d12videosink", "Direct3D 12"), ("autovideosink", "Automatique"),
    };
    private static readonly (string Key, string Label)[] AudioSinks =
    {
        ("wasapisink", "WASAPI"), ("directsoundsink", "DirectSound"), ("0", "Pas de son"),
    };

    /// <summary>Le cadre de la vidéo a été activé ou désactivé.</summary>
    public event Action? FrameChanged;

    public MainWindow(ServerController server, LogBuffer log)
    {
        _server = server;
        _log = log;
        InitializeComponent();
        Icon = Logo.Source = BitmapFrame.Create(new Uri("pack://application:,,,/ZolKaAirPlay;component/app.ico"),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        LoadSettings();
        _tray = new TrayIcon(ShowFromTray, () => OnToggleClick(this, new RoutedEventArgs()), Quit);

        _server.Changed += () => Dispatcher.BeginInvoke(Refresh);
        _server.DeviceConnected += d => Dispatcher.BeginInvoke(() => _tray.Notify("Appareil connecté : " + d));
        _server.Host.PinRequested += () => Dispatcher.BeginInvoke(() =>
            _tray.Notify("Code PIN à saisir sur l'appareil : " + _server.Settings.Pin));

        StateChanged += (_, _) =>
        {
            BtnMax.Content = WindowState == WindowState.Maximized ? "" : "";
            BtnMax.ToolTip = WindowState == WindowState.Maximized ? "Restaurer" : "Agrandir";
        };
        IsVisibleChanged += (_, _) => UpdatePulse();
        Refresh();
    }

    // ─────────────────────────────── État ───────────────────────────────

    private void Refresh()
    {
        if (_closing) return;
        Show(_server.Host.State, _server.Device);
    }

    /// <summary>Affiche un état. Appelé directement par les tests pour les captures d'écran.</summary>
    internal void Show(ServerState state, string? device)
    {
        var name = _server.Settings.EffectiveName;
        var stopped = state == ServerState.Stopped;
        var (dot, status, title, hint) = state switch
        {
            ServerState.Running when device != null => ("Accent", "Appareil connecté", device, $"Affiché sur « {name} »"),
            ServerState.Running => ("Success", "En attente de connexion", name, "Même Wi-Fi  →  Centre de contrôle  →  Recopie de l'écran"),
            ServerState.Starting => ("Success", "Démarrage…", name, "Préparation du pare-feu et du moteur"),
            ServerState.Stopping => ("TextFaint", "Arrêt…", name, "Fermeture du moteur"),
            _ => ("TextFaint", "Arrêté", name, "Même Wi-Fi  →  Centre de contrôle  →  Recopie de l'écran"),
        };
        Dot.Fill = (Brush)FindResource(dot);
        StatusText.Text = status;
        NameText.Text = title;
        NameText.ToolTip = title;
        HintText.Text = hint;

        BtnToggle.Content = state switch
        {
            ServerState.Running => "Arrêter",
            ServerState.Starting => "Démarrage…",
            ServerState.Stopping => "Arrêt…",
            _ => "Démarrer",
        };
        BtnToggle.Tag = stopped ? null : "stop";
        BtnToggle.IsEnabled = !_server.Busy && state is ServerState.Running or ServerState.Stopped;

        // Réglages lus au démarrage du moteur : figés tant qu'il tourne
        LockedSettings.IsEnabled = LockedAdvanced.IsEnabled = BtnForget.IsEnabled = stopped;
        BtnNewPin.IsEnabled = stopped;
        BtnNewPin.ToolTip = stopped ? "Nouveau code" : "Arrêtez le serveur pour changer le code";
        PinPanel.Visibility = SwPin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PinText.Text = _server.Settings.Pin;

        _pulsing = state == ServerState.Running && device == null;
        UpdatePulse();
        _tray.Update(state, name, device);
    }

    /// <summary>Halo vert « en attente ». Coupé quand la fenêtre est cachée pour ne rien consommer.</summary>
    private void UpdatePulse()
    {
        var on = _pulsing && IsVisible && SystemParameters.ClientAreaAnimation;
        DoubleAnimation? Anim(double from, double to) => on
            ? new DoubleAnimation(from, to, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new CubicEase() }
            : null;
        Pulse.BeginAnimation(OpacityProperty, Anim(0.55, 0));
        PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(1, 2.4));
        PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(1, 2.4));
    }

    // ─────────────────────────────── Réglages ───────────────────────────────

    private static void Fill(ComboBox c, (string Key, string Label)[] items, string selected)
    {
        foreach (var (key, label) in items) c.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        if (items.All(i => i.Key != selected)) c.Items.Add(new ComboBoxItem { Content = selected, Tag = selected }); // valeur perso de settings.json
        c.SelectedItem = c.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == selected);
    }

    private static string Key(ComboBox c) => (string)((ComboBoxItem)c.SelectedItem).Tag;

    private void LoadSettings()
    {
        var s = _server.Settings;
        TxtName.Text = s.ReceiverName;
        Fill(CmbResolution, Resolutions, s.Resolution);
        Fill(CmbFps, FrameRates, s.Fps.ToString());
        Fill(CmbVideo, VideoSinks, s.VideoSink);
        Fill(CmbAudio, AudioSinks, s.AudioSink);
        SwPin.IsChecked = s.PinEnabled;
        SwFullscreen.IsChecked = s.Fullscreen;
        SwFrame.IsChecked = s.PhoneFrame;
        SwLowLatency.IsChecked = s.LowLatency;
        SwTakeover.IsChecked = s.AllowTakeover;
        SwDebug.IsChecked = s.DebugLog;
        SwAutoStart.IsChecked = s.AutoStartServer;
        SwAutoRestart.IsChecked = s.AutoRestart;
        SwTray.IsChecked = s.MinimizeToTray;
        SwFwCleanup.IsChecked = s.RemoveFirewallRulesOnExit;
        SwFullscreen.Click += (_, _) => s.Fullscreen = SwFullscreen.IsChecked == true; // effet immédiat, même en marche
    }

    private void StoreSettings()
    {
        var s = _server.Settings;
        s.ReceiverName = TxtName.Text.Trim();
        s.Resolution = Key(CmbResolution);
        s.Fps = int.Parse(Key(CmbFps));
        s.VideoSink = Key(CmbVideo);
        s.AudioSink = Key(CmbAudio);
        s.PinEnabled = SwPin.IsChecked == true;
        s.Fullscreen = SwFullscreen.IsChecked == true;
        s.PhoneFrame = SwFrame.IsChecked == true;
        s.LowLatency = SwLowLatency.IsChecked == true;
        s.AllowTakeover = SwTakeover.IsChecked == true;
        s.DebugLog = SwDebug.IsChecked == true;
        s.AutoStartServer = SwAutoStart.IsChecked == true;
        s.AutoRestart = SwAutoRestart.IsChecked == true;
        s.MinimizeToTray = SwTray.IsChecked == true;
        s.RemoveFirewallRulesOnExit = SwFwCleanup.IsChecked == true;
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || !TxtName.IsLoaded) return;
        _server.Settings.ReceiverName = TxtName.Text.Trim();
        Refresh();
    }

    private void OnPinSwitched(object sender, RoutedEventArgs e) => Refresh();

    private void OnNewPinClick(object sender, RoutedEventArgs e)
    {
        StoreSettings();
        _server.ForgetDevices();
        Refresh();
    }

    private void OnFrameSwitched(object sender, RoutedEventArgs e)
    {
        _server.Settings.PhoneFrame = SwFrame.IsChecked == true;
        FrameChanged?.Invoke();
    }

    // ─────────────────────────────── Actions ───────────────────────────────

    public async void OnToggleClick(object sender, RoutedEventArgs e)
    {
        if (_server.Host.State == ServerState.Stopped) StoreSettings();
        await _server.ToggleAsync();
    }

    private async void OnDiagClick(object sender, RoutedEventArgs e)
    {
        BtnDiag.IsEnabled = false;
        ShowLog();
        try
        {
            var blocks = await _server.DiagnoseAsync();
            if (blocks.Count > 0 && GlassDialog.Ask(this, "Le pare-feu bloque le moteur",
                    string.Join("\n", blocks.Select(b => $"• {b.DisplayName} ({b.Profile})")) + "\n\nSupprimer ces règles de blocage ?",
                    "Supprimer"))
                await _server.DeleteRulesAsync(blocks);
        }
        catch (Exception ex) { _server.Log.Error("Diagnostic interrompu : " + ex.Message); }
        finally { BtnDiag.IsEnabled = true; }
    }

    private void OnForgetClick(object sender, RoutedEventArgs e)
    {
        if (GlassDialog.Ask(this, "Oublier les appareils ?",
                "Un nouveau code PIN est créé : tous les appareils devront le saisir.", "Oublier"))
        {
            _server.ForgetDevices();
            Refresh();
        }
    }

    private void OnCopyLogClick(object sender, RoutedEventArgs e) => _log.CopyToClipboard();

    private void OnOpenLogsClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_server.Paths.LogsDir}\"") { UseShellExecute = true });

    private void OnShowLogClick(object sender, RoutedEventArgs e) => ShowLog();

    private void ShowLog()
    {
        if (_logWindow == null)
        {
            _logWindow = new LogWindow(_log) { Owner = this };
            _logWindow.Closed += (_, _) => _logWindow = null;
            _logWindow.Show();
        }
        _logWindow.Activate();
    }

    private void OnAdvancedClick(object sender, RoutedEventArgs e) => ShowAdvanced(true);
    private void OnBackClick(object sender, RoutedEventArgs e) => ShowAdvanced(false);

    internal void ShowAdvanced(bool advanced)
    {
        var (show, hide) = advanced ? (AdvancedView, HomeView) : (HomeView, AdvancedView);
        hide.Visibility = Visibility.Collapsed;
        show.Visibility = Visibility.Visible;
        if (!SystemParameters.ClientAreaAnimation) return;
        var slide = new TranslateTransform();
        show.RenderTransform = slide;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(advanced ? 24 : -24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        show.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    // ─────────────────────────────── Fenêtre ───────────────────────────────

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Quit()
    {
        _reallyExit = true;
        Close();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_shutdownDone) return;
        e.Cancel = true;
        if (_closing) return;

        if (!_reallyExit && SwTray.IsChecked == true)
        {
            Hide();
            _tray.Notify("Toujours actif ici. Clic droit > Quitter pour fermer.");
            return;
        }

        // Arrêt en arrière-plan : la fenêtre reste réactive, puis se ferme d'elle-même
        _closing = true;
        StoreSettings();
        IsEnabled = false;
        StatusText.Text = "Fermeture…";
        HintText.Text = "Arrêt du moteur et nettoyage du pare-feu";
        try { await _server.ShutdownAsync(); }
        catch (Exception ex) { _server.Log.Error("Fermeture : " + ex.Message); }
        _shutdownDone = true;
        await System.Windows.Threading.Dispatcher.Yield(); // Close() est interdit pendant OnClosing
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _tray.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Fermeture de session Windows : pas le temps d'attendre.</summary>
    public void CloseNow()
    {
        if (_closing) return;
        _closing = _shutdownDone = true;
        StoreSettings();
        _server.ShutdownNow();
    }
}
