using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ZolKaAirPlay;

public enum ServerState { Stopped, Starting, Running, Stopping }

/// <summary>
/// Lance et supervise uxplay.exe :
///  - environnement 100 % portable (GStreamer relocalisé, registre GStreamer et HOME sur la clé) ;
///  - sortie console redirigée vers le journal ;
///  - arrêt propre par Ctrl+C, puis kill en secours ;
///  - Job Object : UxPlay meurt avec le lanceur ;
///  - redémarrage automatique en cas de crash (5 fois max en 5 minutes).
/// </summary>
public sealed class UxPlayHost : IDisposable
{
    private readonly PortablePaths _paths;
    private readonly Logger _log;
    private readonly object _sync = new();
    private readonly IntPtr _job;
    private Process? _proc;
    private LauncherSettings? _lastSettings;
    private bool _stopRequested;
    private readonly Queue<DateTime> _restarts = new();
    private readonly ClientTracker _client = new();

    public ServerState State { get; private set; } = ServerState.Stopped;
    public event Action<ServerState>? StateChanged;
    /// <summary>Nom de l'appareil qui vient de se connecter, ou null quand il est parti.</summary>
    public event Action<string?>? ClientChanged;
    /// <summary>Un appareil inconnu attend le code PIN.</summary>
    public event Action? PinRequested;
    /// <summary>Taille de l'image reçue : à la connexion, puis à chaque rotation de l'appareil.</summary>
    public event Action<int, int>? VideoSizeChanged;
    /// <summary>PID du moteur en cours, null s'il est arrêté.</summary>
    public int? EngineProcessId { get; private set; }

    public UxPlayHost(PortablePaths paths, Logger log)
    {
        _paths = paths;
        _log = log;
        _job = CreateKillOnCloseJob();
    }

    private void SetState(ServerState s)
    {
        State = s;
        StateChanged?.Invoke(s);
    }

    public static List<string> BuildArguments(LauncherSettings s)
    {
        s.Normalize(); // garantit notamment un PIN valide : UxPlay refuse de démarrer sinon
        var (w, h) = s.ResolutionSize;
        var args = new List<string>
        {
            "-n", s.EffectiveName,
            "-nh",                              // pas de suffixe "@NomDuPC"
            "-s", $"{w}x{h}@{s.Fps}",           // résolution + fréquence d'affichage annoncées à l'iPhone
            "-fps", s.Fps.ToString(),           // débit d'images maximal demandé
            "-vs", s.VideoSink,
            "-as", s.AudioSink,
        };
        if (s.LowLatency) { args.Add("-vsync"); args.Add("no"); } // rendu immédiat, sans attendre l'horloge audio
        if (s.AllowTakeover) args.Add("-nohold");
        if (s.DebugLog) args.Add("-d");
        if (s.PinEnabled)
        {
            // -reg est indispensable : avec -pin seul, UxPlay accepte un appareil qui saute l'étape du code.
            // Chemin relatif au dossier data\ (répertoire de travail) : pas de souci d'accents dans le chemin.
            args.AddRange(new[] { "-pin", s.Pin, "-reg", PortablePaths.TrustedDevicesFileName });
        }
        args.AddRange(SplitArgs(s.ExtraArgs));
        return args;
    }

    public bool Start(LauncherSettings settings)
    {
        lock (_sync)
        {
            if (_proc != null && !_proc.HasExited) return true;

            if (!File.Exists(_paths.UxPlayExe))
            {
                _log.Error($"uxplay.exe introuvable : {_paths.UxPlayExe}. Lancez d'abord build_usb.ps1.");
                return false;
            }

            KillOrphans();
            _lastSettings = settings;
            _stopRequested = false;
            lock (_client) _client.Reset();
            SetState(ServerState.Starting);

            var psi = new ProcessStartInfo
            {
                FileName = _paths.UxPlayExe,
                WorkingDirectory = _paths.DataDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                // La fenêtre vidéo de GStreamer naît cachée : VideoController l'intègre avant de l'afficher
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var a in BuildArguments(settings)) psi.ArgumentList.Add(a);
            ConfigurePortableEnvironment(psi, settings);

            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) OnEngineLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) OnEngineLine(e.Data); };
            p.Exited += (_, _) => OnExited(p);

            _log.Info("Commande : uxplay " + FormatForLog(psi.ArgumentList));
            // L'état « ignorer Ctrl+C » s'hérite du processus parent : sans ceci, l'arrêt propre peut être sans effet.
            NativeMethods.SetConsoleCtrlHandler(IntPtr.Zero, false);
            try
            {
                p.Start();
            }
            catch (Exception ex)
            {
                _log.Error($"Échec du lancement d'uxplay.exe : {ex.Message}");
                SetState(ServerState.Stopped);
                return false;
            }

            if (_job != IntPtr.Zero && !NativeMethods.AssignProcessToJobObject(_job, p.Handle))
                _log.Warn($"Job Object non appliqué (erreur {Marshal.GetLastWin32Error()}).");

            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _proc = p;
            EngineProcessId = p.Id;
            _log.Ok($"Serveur AirPlay démarré (PID {p.Id}) : « {settings.EffectiveName} ».");
            SetState(ServerState.Running);
            return true;
        }
    }

    /// <summary>Variables d'environnement : tout pointe vers la clé USB, rien vers AppData.</summary>
    private void ConfigurePortableEnvironment(ProcessStartInfo psi, LauncherSettings s)
    {
        var env = psi.Environment;
        var sysPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        // runtime\bin en premier : nos DLL priment sur d'éventuelles DLL GStreamer/GTK installées sur le PC hôte
        env["PATH"] = _paths.RuntimeBin + ";" + Environment.GetFolderPath(Environment.SpecialFolder.System) + ";" + sysPath;

        // GStreamer : plugins embarqués uniquement, registre (cache) écrit sur la clé
        env["GST_PLUGIN_SYSTEM_PATH_1_0"] = _paths.GstPluginDir;
        env["GST_PLUGIN_SYSTEM_PATH"] = _paths.GstPluginDir;
        env["GST_PLUGIN_PATH_1_0"] = "";
        env["GST_PLUGIN_PATH"] = "";
        env["GST_REGISTRY_1_0"] = _paths.GstRegistry;
        env["GST_REGISTRY"] = _paths.GstRegistry;
        env["GST_REGISTRY_FORK"] = "no"; // pas de gst-plugin-scanner : nos quelques plugins se lisent directement
        env["GST_DEBUG_NO_COLOR"] = "1";
        env["__COMPAT_LAYER"] = "HighDpiAware"; // vidéo nette et bien dimensionnée au-delà de 100 % d'échelle
        if (s.DebugLog) env["GST_DEBUG"] = "2";
        else env.Remove("GST_DEBUG");

        // GLib / UxPlay : dossiers utilisateur redirigés vers data\ (pas de ~/.uxplayrc du PC hôte)
        env["UXPLAYRC"] = _paths.UxPlayRc;
        env["HOME"] = _paths.DataDir;
        env["XDG_CONFIG_HOMEDIR"] = Path.Combine(_paths.DataDir, "config");
        env["XDG_CONFIG_HOME"] = Path.Combine(_paths.DataDir, "config");
        env["XDG_CACHE_HOME"] = Path.Combine(_paths.DataDir, "cache");
        env["XDG_DATA_HOME"] = Path.Combine(_paths.DataDir, "local");
    }

    private void OnEngineLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        EngineEvent ev;
        string? device;
        (int Width, int Height) size;
        lock (_client) { ev = _client.Process(line); device = _client.Device; size = _client.VideoSize; }
        switch (ev)
        {
            case EngineEvent.PinRequested:
                _log.Info("Un appareil demande le code PIN (affiché dans la fenêtre).");
                PinRequested?.Invoke();
                return;
            case EngineEvent.PinSecret:
                return; // le code ne doit pas finir dans le journal
            case EngineEvent.VideoSize:
                _log.Engine(line);
                VideoSizeChanged?.Invoke(size.Width, size.Height);
                return;
            case EngineEvent.Connected:
                _log.Ok(line);
                ClientChanged?.Invoke(device);
                return;
            case EngineEvent.Disconnected:
                _log.Engine(line);
                _log.Info("Appareil déconnecté.");
                ClientChanged?.Invoke(null);
                return;
        }

        var l = line.ToLowerInvariant();
        if (l.Contains("output window was closed"))
        {
            _log.Info("Fenêtre vidéo fermée : l'appareil est déconnecté, le serveur reste en attente.");
            return;
        }
        if (l.Contains("mdnsresponder") && l.Contains("failed"))
        {
            _log.Error(line);
            _log.Error("  -> Le répondeur mDNS intégré n'a pas pu ouvrir UDP 5353. Vérifiez qu'aucun logiciel ne " +
                       "monopolise ce port et lancez le diagnostic.");
            return;
        }
        if (l.Contains("no such element") || l.Contains("could not create"))
        {
            _log.Error(line);
            _log.Error("  -> Élément GStreamer manquant. Essayez une autre sortie vidéo (d3d11videosink) " +
                       "ou relancez build_usb.ps1.");
            return;
        }
        if (l.Contains("error") || l.Contains("failed")) _log.Warn(line);
        else _log.Engine(line);
    }

    private void OnExited(Process p)
    {
        int code;
        try { code = p.ExitCode; } catch { code = -1; }
        bool expected;
        lock (_sync)
        {
            if (!ReferenceEquals(_proc, p)) return; // ancien processus
            expected = _stopRequested;
            _proc = null;
            EngineProcessId = null;
        }
        lock (_client) _client.Reset();
        ClientChanged?.Invoke(null);

        // Ne pas appeler p.Dispose() quand l'arrêt est demandé : Stop() attend encore sur cet objet
        // (sinon « No process is associated with this object »). Son handle est libéré par le GC.
        if (expected)
        {
            _log.Info($"Serveur AirPlay arrêté (code {code}).");
            SetState(ServerState.Stopped);
            return;
        }

        _log.Error($"uxplay.exe s'est arrêté de façon inattendue (code {code}, 0x{code:X8}).");
        if (code == unchecked((int)0xC0000135))
            _log.Error("  -> DLL manquante dans runtime\\bin : relancez build_usb.ps1.");
        p.Dispose();
        SetState(ServerState.Stopped);

        var s = _lastSettings;
        if (s is { AutoRestart: true })
        {
            var now = DateTime.UtcNow;
            while (_restarts.Count > 0 && now - _restarts.Peek() > TimeSpan.FromMinutes(5)) _restarts.Dequeue();
            if (_restarts.Count >= 5)
            {
                _log.Error("Trop de redémarrages en 5 minutes : supervision suspendue. Consultez le journal.");
                return;
            }
            _restarts.Enqueue(now);
            _log.Warn("Redémarrage automatique dans 3 secondes...");
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                lock (_sync) { if (_stopRequested || _proc != null) return; }
                Start(s);
            });
        }
    }

    /// <summary>Commande sur l'entrée standard du moteur (voir engine/zolka_control.h). Sans effet s'il est arrêté.</summary>
    public void Send(string command)
    {
        lock (_sync)
        {
            if (_proc == null) return;
            try
            {
                _proc.StandardInput.WriteLine(command);
                _proc.StandardInput.Flush();
            }
            catch (Exception ex) { _log.Warn($"Commande « {command} » non transmise : {ex.Message}"); }
        }
    }

    /// <summary>Arrêt propre (Ctrl+C) puis forcé. Bloquant (max ~6 s).</summary>
    public void Stop()
    {
        Process? p;
        lock (_sync)
        {
            _stopRequested = true;
            p = _proc;
            if (p == null || p.HasExited) { SetState(ServerState.Stopped); return; }
            SetState(ServerState.Stopping);
        }

        TrySendCtrlC(p); // attend déjà jusqu'à 5 s la fin du processus
        if (!p.HasExited)
        {
            try
            {
                if (!p.HasExited)
                {
                    _log.Warn("Arrêt propre impossible : processus UxPlay terminé de force.");
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
            }
            catch (Exception ex) { _log.Warn($"Kill : {ex.Message}"); }
        }
    }

    private static readonly ManualResetEventSlim OwnCtrlC = new();

    /// <summary>Champ statique : Windows garde le pointeur, le délégué ne doit jamais être libéré.</summary>
    private static readonly NativeMethods.ConsoleCtrlHandler IgnoreCtrlC = _ => { OwnCtrlC.Set(); return true; };

    /// <summary>
    /// Le lanceur n'a pas de console : on s'attache temporairement à celle (invisible) d'UxPlay
    /// pour lui envoyer Ctrl+C. Le lanceur reçoit aussi ce signal, avec un délai variable : il ne retire
    /// sa protection qu'après l'avoir reçu, sinon Windows le ferme lui aussi (code 0xC000013A).
    /// </summary>
    private static bool TrySendCtrlC(Process p)
    {
        lock (OwnCtrlC)
        {
            try
            {
                if (!NativeMethods.AttachConsole((uint)p.Id)) return false;
                OwnCtrlC.Reset();
                var sent = NativeMethods.SetConsoleCtrlHandler(IgnoreCtrlC, true)
                    && NativeMethods.GenerateConsoleCtrlEvent(NativeMethods.CTRL_C_EVENT, 0);
                if (sent) p.WaitForExit(5000);
                var received = !sent || OwnCtrlC.Wait(2000);
                NativeMethods.FreeConsole();
                if (received) NativeMethods.SetConsoleCtrlHandler(IgnoreCtrlC, false);
                return sent;
            }
            catch { return false; }
        }
    }

    /// <summary>Tue un uxplay.exe de CETTE clé resté orphelin (crash précédent).</summary>
    private void KillOrphans()
    {
        foreach (var p in Process.GetProcessesByName("uxplay"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path != null && string.Equals(Path.GetFullPath(path), _paths.UxPlayExe, StringComparison.OrdinalIgnoreCase))
                {
                    _log.Warn($"Instance UxPlay orpheline (PID {p.Id}) arrêtée.");
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
            }
            catch { /* processus d'un autre utilisateur / déjà terminé */ }
            finally { p.Dispose(); }
        }
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        var size = (uint)Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, ref info, size))
        {
            NativeMethods.CloseHandle(job);
            return IntPtr.Zero;
        }
        return job;
    }

    /// <summary>Découpe "-pin 1234 -n \"Mon PC\"" en arguments, guillemets respectés.</summary>
    public static IEnumerable<string> SplitArgs(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) yield break;
        var sb = new StringBuilder();
        var inQuotes = false;
        foreach (var c in s)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>Ligne de commande lisible, PIN masqué (le journal est souvent partagé pour du support).</summary>
    public static string FormatForLog(IReadOnlyList<string> args) =>
        string.Join(' ', args.Select((a, i) => i > 0 && args[i - 1] is ("-pin" or "-pw") ? "****" : Quote(a)));

    private static string Quote(string a) => a.Contains(' ') ? $"\"{a}\"" : a;

    public void Dispose()
    {
        Stop();
        if (_job != IntPtr.Zero) NativeMethods.CloseHandle(_job);
    }
}
