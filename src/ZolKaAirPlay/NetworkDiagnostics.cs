using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace ZolKaAirPlay;

/// <summary>
/// Diagnostic réseau lisible : interfaces actives, Wi-Fi, passerelle, profil Public/Privé,
/// règles de pare-feu bloquantes, VPN / cartes virtuelles. Indépendant de la langue de Windows.
/// </summary>
public sealed class NetworkDiagnostics
{
    private readonly Logger _log;
    private readonly PortablePaths _paths;
    private readonly FirewallManager _fw;

    public NetworkDiagnostics(Logger log, PortablePaths paths, FirewallManager fw)
    {
        _log = log; _paths = paths; _fw = fw;
    }

    public sealed record ActiveInterface(string Name, string Description, NetworkInterfaceType Type,
                                         IPAddress Address, IPAddress Mask, IPAddress? Gateway);

    public static List<ActiveInterface> GetActiveInterfaces()
    {
        var list = new List<ActiveInterface>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties p;
            try { p = ni.GetIPProperties(); } catch { continue; }
            var gw = p.GatewayAddresses.Select(g => g.Address)
                      .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            foreach (var ua in p.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                list.Add(new ActiveInterface(ni.Name, ni.Description, ni.NetworkInterfaceType,
                                             ua.Address, ua.IPv4Mask, gw));
            }
        }
        return list;
    }

    private static readonly string[] VirtualHints =
        { "vpn", "tap-", "tap ", "wireguard", "wintun", "openvpn", "hyper-v", "virtualbox", "vmware",
          "zerotier", "tailscale", "hamachi", "fortinet", "cisco anyconnect", "nordlynx", "proton" };

    /// <summary>Diagnostic complet (bloquant : à appeler depuis un thread d'arrière-plan).</summary>
    public void Run()
    {
        _log.Info("──────── Diagnostic réseau ────────");

        // 1. Interfaces
        var ifs = GetActiveInterfaces();
        var withGw = ifs.Where(i => i.Gateway != null).ToList();
        if (ifs.Count == 0)
        {
            _log.Error("Aucune interface réseau IPv4 active. Connectez le PC au Wi-Fi/Ethernet.");
        }
        foreach (var i in ifs)
        {
            var kind = i.Type == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" :
                       i.Type == NetworkInterfaceType.Ethernet ? "Ethernet" : i.Type.ToString();
            _log.Info($"Interface : {i.Name} [{kind}] {i.Address}/{MaskBits(i.Mask)} passerelle={i.Gateway?.ToString() ?? "aucune"}  ({i.Description})");
            if (VirtualHints.Any(h => i.Description.Contains(h, StringComparison.OrdinalIgnoreCase) ||
                                      i.Name.Contains(h, StringComparison.OrdinalIgnoreCase)))
                _log.Warn($"  -> '{i.Name}' ressemble à un VPN / une carte virtuelle : désactivez-le si l'iPhone ne voit pas le PC.");
            if (i.Address.ToString().StartsWith("169.254."))
                _log.Warn($"  -> '{i.Name}' a une adresse APIPA (169.254.x.x) : pas de DHCP, réseau non fonctionnel.");
        }
        if (withGw.Count > 1)
            _log.Warn("Plusieurs interfaces avec passerelle : l'iPhone doit être sur le MÊME sous-réseau que l'une d'elles " +
                      "(ex: Wi-Fi 192.168.1.x). Débranchez le câble ou le VPN en cas de doute.");

        // 2. Wi-Fi (SSID) - le mot-clé "SSID" est identique dans toutes les langues
        var wlan = ProcessRunner.Netsh("wlan show interfaces");
        if (wlan.Success)
        {
            foreach (var raw in wlan.StdOut.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && line.Contains(':'))
                {
                    var ssid = line[(line.IndexOf(':') + 1)..].Trim();
                    _log.Info($"Wi-Fi connecté au réseau : « {ssid} » (l'iPhone doit être sur ce même réseau, pas sur un réseau « invité »).");
                    if (ssid.Contains("guest", StringComparison.OrdinalIgnoreCase) ||
                        ssid.Contains("invit", StringComparison.OrdinalIgnoreCase) ||
                        ssid.Contains("public", StringComparison.OrdinalIgnoreCase) ||
                        ssid.Contains("hotspot", StringComparison.OrdinalIgnoreCase))
                        _log.Warn("  -> Ce nom évoque un réseau invité/public : l'isolation des clients y est quasi systématique.");
                    break;
                }
            }
        }

        // 3. Passerelle joignable ?
        foreach (var gw in withGw.Select(i => i.Gateway!).Distinct())
        {
            try
            {
                using var ping = new Ping();
                var reply = ping.Send(gw, 1500);
                if (reply.Status == IPStatus.Success)
                    _log.Ok($"Passerelle {gw} joignable ({reply.RoundtripTime} ms).");
                else
                    _log.Warn($"Passerelle {gw} ne répond pas au ping ({reply.Status}) - pas forcément bloquant.");
            }
            catch (Exception ex) { _log.Warn($"Ping {gw} impossible : {ex.Message}"); }
        }

        // 4. Profil réseau Public / Privé
        var prof = ProcessRunner.PowerShell(
            "$r=@(Get-NetConnectionProfile -ErrorAction SilentlyContinue | Select-Object InterfaceAlias,Name," +
            "@{n='Category';e={[string]$_.NetworkCategory}});ConvertTo-Json -InputObject $r -Compress");
        if (prof.Success && !string.IsNullOrWhiteSpace(prof.StdOut))
        {
            try
            {
                using var doc = JsonDocument.Parse(prof.StdOut.Trim());
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var alias = e.GetProperty("InterfaceAlias").GetString();
                    var name = e.GetProperty("Name").GetString();
                    var cat = e.GetProperty("Category").GetString();
                    if (string.Equals(cat, "Public", StringComparison.OrdinalIgnoreCase))
                        _log.Warn($"Profil réseau de '{alias}' ({name}) : PUBLIC. Les règles ZolKaAirPlay couvrent ce profil, " +
                                  "mais un antivirus tiers ou une stratégie d'entreprise peut encore bloquer. " +
                                  "Si possible : Paramètres > Réseau > Propriétés > « Réseau privé ».");
                    else
                        _log.Ok($"Profil réseau de '{alias}' ({name}) : {cat}.");
                }
            }
            catch (Exception ex) { _log.Warn($"Profil réseau illisible : {ex.Message}"); }
        }

        // 5. Pare-feu
        var ruleCheck = ProcessRunner.Netsh($"advfirewall firewall show rule name={FirewallManager.RuleProgram}");
        if (ruleCheck.Success) _log.Ok("Règle de pare-feu ZolKaAirPlay présente.");
        else _log.Warn("Règle de pare-feu ZolKaAirPlay absente (elle est créée au démarrage du serveur).");

        var blocks = _fw.FindBlockingRules(_paths.UxPlayExe);
        if (blocks.Count > 0)
        {
            foreach (var b in blocks)
                _log.Error($"Règle de pare-feu BLOQUANTE pour uxplay.exe : « {b.DisplayName} » (profil {b.Profile}).");
            _log.Error("  -> Ces règles priment sur l'autorisation. Utilisez le bouton « Diagnostic » pour les supprimer.");
        }
        else _log.Ok("Aucune règle de pare-feu ne bloque uxplay.exe.");

        // 6. Bonjour d'Apple installé ? (cohabitation OK, information seulement)
        var sc = ProcessRunner.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe"),
                                   "query \"Bonjour Service\"", 10000);
        if (sc.Success)
            _log.Info("Service Apple Bonjour détecté sur ce PC : cohabitation normale avec le mDNS intégré d'UxPlay.");

        // 7. Moteur présent ?
        if (!File.Exists(_paths.UxPlayExe))
            _log.Error($"Moteur introuvable : {_paths.UxPlayExe}. Relancez build_usb.ps1.");
        else if (!Directory.Exists(_paths.GstPluginDir))
            _log.Error($"Plugins GStreamer introuvables : {_paths.GstPluginDir}.");

        _log.Info("Rappels : iPhone et PC sur le même Wi-Fi (pas en 4G/5G), Wi-Fi « invité » à éviter,");
        _log.Info("isolation AP désactivée sur le routeur, VPN coupé, iOS : Centre de contrôle > Recopie de l'écran.");
    }

    private static int MaskBits(IPAddress mask)
    {
        var bits = 0;
        foreach (var b in mask.GetAddressBytes())
            for (var v = b; v != 0; v >>= 1) bits += v & 1;
        return bits;
    }
}
