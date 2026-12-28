using System.Text.Json;

namespace ZolKaAirPlay;

/// <summary>
/// Gestion des règles du Pare-feu Windows via netsh (codes de retour indépendants de la langue).
///
/// Règles créées (entrantes, tous profils : Domaine / Privé / Public) :
///   ZolKaAirPlay-UxPlay        programme runtime\bin\uxplay.exe, TCP+UDP, tous ports
///                            (UxPlay ouvre des ports RTSP/RTP/NTP dynamiques : la règle par programme
///                             est la seule fiable sans figer les ports)
///   ZolKaAirPlay-mDNS-UDP5353  UDP 5353 (annonces Bonjour/mDNS -> détection par l'iPhone)
/// </summary>
public sealed class FirewallManager
{
    public const string RuleProgram = "ZolKaAirPlay-UxPlay";
    public const string RuleMdns = "ZolKaAirPlay-mDNS-UDP5353";

    private readonly Logger _log;
    public bool RulesActive { get; private set; }

    public FirewallManager(Logger log) => _log = log;

    public bool EnsureRules(string uxplayExe)
    {
        // Nettoyage préalable : règles d'une session précédente (crash, autre lettre de lecteur...)
        RemoveRules(quiet: true);

        var ok = true;
        var r1 = ProcessRunner.Netsh(
            $"advfirewall firewall add rule name={RuleProgram} dir=in action=allow " +
            $"program=\"{uxplayExe}\" enable=yes profile=any " +
            $"description=\"ZolKaAirPlay (portable) - supprimable sans risque\"");
        if (!r1.Success) { ok = false; _log.Error($"Pare-feu : échec règle programme : {r1.Combined}"); }

        var r2 = ProcessRunner.Netsh(
            $"advfirewall firewall add rule name={RuleMdns} dir=in action=allow " +
            $"protocol=UDP localport=5353 enable=yes profile=any " +
            $"description=\"ZolKaAirPlay (portable) - mDNS\"");
        if (!r2.Success) { ok = false; _log.Error($"Pare-feu : échec règle mDNS : {r2.Combined}"); }

        RulesActive = r1.Success || r2.Success;
        if (ok) _log.Ok("Pare-feu : règles entrantes ajoutées (uxplay.exe + UDP 5353, tous profils réseau).");
        return ok;
    }

    public void RemoveRules(bool quiet = false)
    {
        var removed = 0;
        foreach (var name in new[] { RuleProgram, RuleMdns })
        {
            // Code 1 = "aucune règle ne correspond" : normal.
            var r = ProcessRunner.Netsh($"advfirewall firewall delete rule name={name}");
            if (r.Success) removed++;
        }
        RulesActive = false;
        if (!quiet && removed > 0) _log.Info("Pare-feu : règles ZolKaAirPlay supprimées.");
    }

    public sealed record BlockRule(string Name, string DisplayName, string Profile);

    /// <summary>
    /// Cherche les règles "Bloquer" visant uxplay.exe. Windows en crée automatiquement quand quelqu'un
    /// clique "Annuler" sur l'invite du pare-feu ; elles priment sur nos règles "Autoriser".
    /// </summary>
    public List<BlockRule> FindBlockingRules(string uxplayExe)
    {
        var list = new List<BlockRule>();
        var esc = uxplayExe.Replace("'", "''");
        var script =
            "$p='" + esc + "';" +
            "$r=@(Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | " +
            "Where-Object { $_.Program -and ($_.Program -ieq $p -or (Split-Path $_.Program -Leaf) -ieq 'uxplay.exe') } | " +
            "Get-NetFirewallRule -ErrorAction SilentlyContinue | " +
            "Where-Object { $_.Action -eq 'Block' -and $_.Direction -eq 'Inbound' } | " +
            "Select-Object Name,DisplayName,@{n='Profile';e={[string]$_.Profile}});" +
            "ConvertTo-Json -InputObject $r -Compress";
        var res = ProcessRunner.PowerShell(script, 60000);
        if (!res.Success || string.IsNullOrWhiteSpace(res.StdOut)) return list;
        try
        {
            using var doc = JsonDocument.Parse(res.StdOut.Trim());
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                list.Add(new BlockRule(
                    e.GetProperty("Name").GetString() ?? "",
                    e.GetProperty("DisplayName").GetString() ?? "",
                    e.GetProperty("Profile").GetString() ?? ""));
            }
        }
        catch (Exception ex) { _log.Warn($"Analyse des règles de blocage impossible : {ex.Message}"); }
        return list;
    }

    public void DeleteRulesByName(IEnumerable<string> names)
    {
        foreach (var n in names)
        {
            var esc = n.Replace("'", "''");
            var r = ProcessRunner.PowerShell($"Remove-NetFirewallRule -Name '{esc}' -ErrorAction Stop");
            if (r.Success) _log.Ok($"Règle de blocage supprimée : {n}");
            else _log.Error($"Suppression impossible ({n}) : {r.Combined}");
        }
    }
}
