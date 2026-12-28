using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZolKaAirPlay;

/// <summary>
/// Configuration portable, stockée dans settings.json à côté de l'exécutable.
/// </summary>
public sealed class LauncherSettings
{
    /// <summary>Nom affiché sur l'iPhone. Vide = nom du PC.</summary>
    public string ReceiverName { get; set; } = "";

    /// <summary>"720p", "1080p", "1440p" ou "2160p".</summary>
    public string Resolution { get; set; } = "1080p";

    /// <summary>Images/seconde demandées à l'iPhone (30, 60 ou 120). C'est un maximum : l'appareil peut envoyer moins.</summary>
    public int Fps { get; set; } = 60;

    /// <summary>Faible latence : -vsync no (la vidéo n'attend plus l'horloge audio).</summary>
    public bool LowLatency { get; set; } = true;

    /// <summary>Ouvrir la vidéo directement en plein écran.</summary>
    public bool Fullscreen { get; set; }

    /// <summary>Entourer la vidéo d'un cadre façon iPhone (sinon, fine bordure).</summary>
    public bool PhoneFrame { get; set; }

    /// <summary>Garder la fenêtre vidéo au premier plan.</summary>
    public bool VideoOnTop { get; set; }

    /// <summary>d3d11videosink (compatibilité max), d3d12videosink, autovideosink.</summary>
    public string VideoSink { get; set; } = "d3d11videosink";

    /// <summary>wasapisink, directsoundsink ou "0" (pas de son).</summary>
    public string AudioSink { get; set; } = "wasapisink";

    /// <summary>-nohold : un nouvel appareil peut prendre la main sur la session en cours.</summary>
    public bool AllowTakeover { get; set; } = true;

    /// <summary>-pin : un nouvel appareil doit saisir le code à sa première connexion.</summary>
    public bool PinEnabled { get; set; } = true;

    /// <summary>Code à 4 chiffres (0001 à 9999), généré au premier lancement.</summary>
    public string Pin { get; set; } = "";

    /// <summary>-d : journal détaillé de UxPlay.</summary>
    public bool DebugLog { get; set; }

    public bool AutoStartServer { get; set; }
    public bool AutoRestart { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Supprimer les règles de pare-feu créées par le lanceur à la fermeture.</summary>
    public bool RemoveFirewallRulesOnExit { get; set; } = true;

    /// <summary>Options UxPlay supplémentaires, ex: "-pin 1234" (réservé aux utilisateurs avancés).</summary>
    public string ExtraArgs { get; set; } = "";

    [JsonIgnore]
    public string EffectiveName =>
        string.IsNullOrWhiteSpace(ReceiverName) ? Environment.MachineName : ReceiverName.Trim();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static LauncherSettings Load(string file, Logger log)
    {
        try
        {
            if (File.Exists(file))
            {
                var s = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(file), JsonOpts);
                if (s != null)
                {
                    s.Normalize();
                    return s;
                }
            }
        }
        catch (Exception ex)
        {
            log.Warn($"settings.json illisible ({ex.Message}) : valeurs par défaut utilisées.");
            try { File.Copy(file, file + ".bad", overwrite: true); } catch { /* clé en lecture seule */ }
        }

        var d = new LauncherSettings();
        d.Save(file, log);
        return d;
    }

    public void Save(string file, Logger log)
    {
        try
        {
            Normalize();
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, file, overwrite: true); // écriture atomique (compatible FAT32/exFAT)
        }
        catch (Exception ex)
        {
            log.Warn($"Impossible d'enregistrer settings.json ({ex.Message}). Clé protégée en écriture ?");
        }
    }

    public LauncherSettings Clone() => (LauncherSettings)MemberwiseClone();

    public void Normalize()
    {
        if (Resolution is not ("720p" or "1080p" or "1440p" or "2160p")) Resolution = "1080p";
        if (Fps is not (30 or 60 or 120)) Fps = 60;
        if (string.IsNullOrWhiteSpace(VideoSink)) VideoSink = "d3d11videosink";
        if (string.IsNullOrWhiteSpace(AudioSink)) AudioSink = "wasapisink";
        ReceiverName ??= "";
        ExtraArgs ??= "";
        if (!IsValidPin(Pin)) Pin = NewPin();
    }

    public static string NewPin() => RandomNumberGenerator.GetInt32(1, 10000).ToString("D4");

    /// <summary>UxPlay n'accepte que 0001 à 9999.</summary>
    public static bool IsValidPin(string? pin) =>
        pin is { Length: 4 } && pin.All(char.IsAsciiDigit) && pin != "0000";

    [JsonIgnore]
    public (int W, int H) ResolutionSize => Resolution switch
    {
        "720p" => (1280, 720),
        "1440p" => (2560, 1440),
        "2160p" => (3840, 2160),
        _ => (1920, 1080),
    };
}
