using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace AirPlayLauncher;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Pages de code OEM (sortie de netsh en français, etc.)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        ApplicationConfiguration.Initialize();

        // Le manifeste demande l'élévation ; filet de sécurité si l'exe a été lancé sans (ex: UAC désactivé côté manifeste)
        if (!IsAdministrator())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            }
            catch
            {
                MessageBox.Show("Les droits administrateur sont nécessaires pour configurer le pare-feu Windows.",
                    "AirPlay USB", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 2;
        }

        // Une seule instance par session
        using var mutex = new Mutex(true, @"Local\AirPlayUSB.Launcher.SingleInstance", out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("AirPlay USB est déjà lancé (voir la zone de notification, près de l'horloge).",
                "AirPlay USB", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        var paths = PortablePaths.Detect();
        try
        {
            paths.EnsureWritableDirs();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Le dossier {paths.Root} n'est pas accessible en écriture :\n{ex.Message}\n\n" +
                            "Retirez la protection en écriture de la clé USB.", "AirPlay USB",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 3;
        }

        var log = new Logger(paths.LogsDir);
        var settings = LauncherSettings.Load(paths.SettingsFile, log);

        Application.ThreadException += (_, e) => log.Error("Exception UI : " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Exception fatale : " + e.ExceptionObject);

        Application.Run(new MainForm(paths, settings, log));
        return 0;
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
