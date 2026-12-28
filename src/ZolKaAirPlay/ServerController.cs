namespace ZolKaAirPlay;

/// <summary>
/// Toute la logique du lanceur, sans interface : démarrage/arrêt, pare-feu, diagnostic, PIN, fermeture.
/// Les événements peuvent arriver de n'importe quel thread.
/// </summary>
public sealed class ServerController
{
    private readonly FirewallManager _fw;
    private readonly MdnsMonitor _mdns;
    private readonly NetworkDiagnostics _diag;
    private Task _toggle = Task.CompletedTask;
    private bool _closing;

    public PortablePaths Paths { get; }
    public LauncherSettings Settings { get; }
    public Logger Log { get; }
    public UxPlayHost Host { get; }

    /// <summary>Appareil connecté, null si aucun.</summary>
    public string? Device { get; private set; }
    /// <summary>Un démarrage ou un arrêt est en cours.</summary>
    public bool Busy { get; private set; }

    /// <summary>L'état, l'appareil ou <see cref="Busy"/> a changé.</summary>
    public event Action? Changed;
    public event Action<string>? DeviceConnected;

    public ServerController(PortablePaths paths, LauncherSettings settings, Logger log)
    {
        Paths = paths;
        Settings = settings;
        Log = log;
        _fw = new FirewallManager(log);
        Host = new UxPlayHost(paths, log);
        _mdns = new MdnsMonitor(log);
        _diag = new NetworkDiagnostics(log, paths, _fw);

        Host.StateChanged += _ => Changed?.Invoke();
        Host.ClientChanged += device =>
        {
            if (device == Device) return;
            Device = device;
            Changed?.Invoke();
            if (device != null) DeviceConnected?.Invoke(device);
        };
    }

    public void SaveSettings() => Settings.Save(Paths.SettingsFile, Log);

    /// <summary>Démarre ou arrête le serveur. À appeler depuis le thread de l'interface.</summary>
    public Task ToggleAsync()
    {
        if (Busy || _closing) return Task.CompletedTask;
        return _toggle = ToggleCoreAsync();
    }

    private async Task ToggleCoreAsync()
    {
        Busy = true;
        Changed?.Invoke();
        try
        {
            if (Host.State is ServerState.Running or ServerState.Starting)
            {
                _mdns.Stop();
                await Task.Run(Host.Stop);
                return;
            }

            SaveSettings();
            var snapshot = Settings.Clone(); // instantané : UxPlay tourne avec ces réglages
            var ok = await Task.Run(() =>
            {
                if (!File.Exists(Paths.UxPlayExe))
                {
                    Log.Error($"Moteur absent : {Paths.UxPlayExe}. Exécutez build_usb.ps1 puis recopiez le dossier.");
                    return false;
                }
                if (!_fw.EnsureRules(Paths.UxPlayExe))
                    Log.Warn("Le pare-feu n'a pas pu être configuré entièrement : l'iPhone risque de ne pas voir le PC.");
                QuickNetworkCheck();
                return Host.Start(snapshot);
            });

            if (ok)
            {
                // Écoute mDNS 90 s : détecte isolation AP et confirme que l'iPhone cherche un récepteur
                _mdns.Start(TimeSpan.FromSeconds(90));
                Log.Info("Sur l'iPhone : Centre de contrôle > Recopie de l'écran > « " + snapshot.EffectiveName + " ».");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Erreur : " + ex.Message);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Contrôle rapide avant démarrage (sans PowerShell, instantané).</summary>
    private void QuickNetworkCheck()
    {
        var ifs = NetworkDiagnostics.GetActiveInterfaces();
        if (ifs.Count == 0)
        {
            Log.Error("Aucun réseau actif : connectez le PC au même Wi-Fi que l'iPhone.");
            return;
        }
        foreach (var i in ifs.Where(i => i.Gateway != null))
            Log.Info($"Réseau : {i.Name} - {i.Address} (passerelle {i.Gateway})");
    }

    /// <summary>Diagnostic complet. Renvoie les règles de pare-feu qui bloquent le moteur.</summary>
    public async Task<List<FirewallManager.BlockRule>> DiagnoseAsync()
    {
        await Task.Run(_diag.Run);
        var blocks = await Task.Run(() => _fw.FindBlockingRules(Paths.UxPlayExe));
        if (!_mdns.Running && !_closing)
        {
            Log.Info("Écoute du trafic mDNS pendant 45 s : ouvrez « Recopie de l'écran » sur l'iPhone maintenant...");
            _mdns.Start(TimeSpan.FromSeconds(45));
        }
        return blocks;
    }

    public Task DeleteRulesAsync(IEnumerable<FirewallManager.BlockRule> rules) =>
        Task.Run(() => _fw.DeleteRulesByName(rules.Select(r => r.Name)));

    /// <summary>
    /// Nouveau code, à saisir par tous les appareils. Le code change aussi : l'iPhone garde l'ancien en mémoire
    /// et le renverrait sans rien demander. Fait à chaque lancement du logiciel.
    /// </summary>
    public void ForgetDevices()
    {
        Settings.Pin = LauncherSettings.NewPin();
        SaveSettings();
        try
        {
            File.Delete(Paths.TrustedDevices);
            Log.Ok("Nouveau code PIN : tous les appareils devront le saisir.");
        }
        catch (Exception ex) { Log.Error("Impossible d'oublier les appareils : " + ex.Message); }
    }

    /// <summary>Arrêt complet en arrière-plan.</summary>
    public async Task ShutdownAsync()
    {
        _closing = true;
        _mdns.Dispose();
        await _toggle; // un démarrage en cours doit finir, sinon UxPlay survivrait au nettoyage
        await Task.Run(Cleanup);
    }

    /// <summary>Arrêt immédiat, quand Windows ferme la session et n'attend pas.</summary>
    public void ShutdownNow()
    {
        _closing = true;
        _mdns.Dispose();
        Cleanup();
    }

    private void Cleanup()
    {
        SaveSettings();
        try { Host.Dispose(); } // arrêt propre d'UxPlay
        catch (Exception ex) { Log.Error("Arrêt du moteur : " + ex.Message); }
        if (Settings.RemoveFirewallRulesOnExit) _fw.RemoveRules();
        else if (_fw.RulesActive) Log.Info("Règles de pare-feu conservées (option désactivée).");
    }
}
