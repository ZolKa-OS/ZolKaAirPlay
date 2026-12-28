using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace AirPlayLauncher;

/// <summary>Exécution synchrone d'outils système (netsh, powershell) avec capture de sortie.</summary>
public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr)
    {
        public bool Success => ExitCode == 0;
        public string Combined => (StdOut + "\n" + StdErr).Trim();
    }

    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

    /// <summary>netsh écrit dans la page de code OEM de la console (ex: 850 en français).</summary>
    private static Encoding OemEncoding
    {
        get
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.UTF8; }
        }
    }

    public static Result Run(string exe, string arguments, int timeoutMs = 30000, Encoding? encoding = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? OemEncoding,
            StandardErrorEncoding = encoding ?? OemEncoding,
            WorkingDirectory = System32,
        };

        using var p = new Process { StartInfo = psi };
        var so = new StringBuilder();
        var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return new Result(-1, so.ToString(), "Délai dépassé");
        }
        p.WaitForExit(); // vide les flux asynchrones
        return new Result(p.ExitCode, so.ToString(), se.ToString());
    }

    public static Result Netsh(string arguments) =>
        Run(Path.Combine(System32, "netsh.exe"), arguments);

    /// <summary>
    /// Exécute un script PowerShell 5.1 (toujours présent sur Windows 10/11).
    /// Le script est passé en Base64 (-EncodedCommand) : aucun problème d'échappement.
    /// </summary>
    public static Result PowerShell(string script, int timeoutMs = 30000)
    {
        // Sortie forcée en UTF-8 pour un parsing JSON fiable quelle que soit la langue de Windows.
        var full = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;$ProgressPreference='SilentlyContinue';" + script;
        var b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var ps = Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe");
        return Run(ps, $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {b64}",
                   timeoutMs, new UTF8Encoding(false));
    }
}
