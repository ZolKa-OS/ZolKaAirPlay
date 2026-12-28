namespace ZolKaAirPlay;

/// <summary>
/// Tous les chemins utilisés par l'application, relatifs au dossier de l'exécutable.
/// Rien n'est jamais écrit hors de ce dossier (ni registre, ni AppData).
/// </summary>
public sealed class PortablePaths
{
    public string Root { get; }

    private PortablePaths(string root) => Root = root;

    /// <summary>Pour les tests : dossier racine explicite.</summary>
    public static PortablePaths ForRoot(string root) => new(Path.GetFullPath(root));

    public static PortablePaths Detect()
    {
        // En mono-fichier, AppContext.BaseDirectory = dossier de ZolKaAirPlay.exe
        var root = Path.GetFullPath(AppContext.BaseDirectory);
        return new PortablePaths(root.TrimEnd(Path.DirectorySeparatorChar));
    }

    /// <summary>Préfixe MinGW relocalisable : runtime\bin, runtime\lib\gstreamer-1.0, runtime\libexec.</summary>
    public string RuntimeDir => Path.Combine(Root, "runtime");
    public string RuntimeBin => Path.Combine(RuntimeDir, "bin");
    public string UxPlayExe => Path.Combine(RuntimeBin, "uxplay.exe");
    public string GstPluginDir => Path.Combine(RuntimeDir, "lib", "gstreamer-1.0");
    public string GstPluginScanner => Path.Combine(RuntimeDir, "libexec", "gstreamer-1.0", "gst-plugin-scanner.exe");

    /// <summary>Données modifiables (cache GStreamer, HOME factice de UxPlay).</summary>
    public string DataDir => Path.Combine(Root, "data");
    public string GstRegistry => Path.Combine(DataDir, "gst-registry-x86_64.bin");
    public string UxPlayRc => Path.Combine(DataDir, "uxplayrc");
    public const string TrustedDevicesFileName = "trusted-devices.txt";
    /// <summary>Appareils ayant saisi le bon PIN (registre -reg d'UxPlay).</summary>
    public string TrustedDevices => Path.Combine(DataDir, TrustedDevicesFileName);
    public string LogsDir => Path.Combine(Root, "logs");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    public void EnsureWritableDirs()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(Path.Combine(DataDir, "cache"));
        Directory.CreateDirectory(Path.Combine(DataDir, "config"));
        Directory.CreateDirectory(Path.Combine(DataDir, "local"));

        // Fichier d'options UxPlay vide : empêche UxPlay de lire un éventuel ~/.uxplayrc du PC hôte.
        if (!File.Exists(UxPlayRc))
        {
            File.WriteAllText(UxPlayRc,
                "# Options UxPlay supplémentaires (une par ligne, sans le '-').\n" +
                "# Laisser vide : le lanceur passe toutes les options en ligne de commande.\n");
        }
    }
}
