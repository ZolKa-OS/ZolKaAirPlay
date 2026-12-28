using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Windows;
using ZolKaAirPlay.Ui;
using ZolKaAirPlay.Video;

namespace ZolKaAirPlay;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Pages de code OEM (sortie de netsh en français, etc.)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Le manifeste demande l'élévation ; filet de sécurité si l'exe a été lancé sans (ex: UAC désactivé côté manifeste)
        if (!IsAdministrator())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            }
            catch
            {
                Alert("Les droits administrateur sont nécessaires pour configurer le pare-feu Windows.", MessageBoxImage.Error);
            }
            return 2;
        }

        // Une seule instance par session
        using var mutex = new Mutex(true, @"Local\ZolKaAirPlay.SingleInstance", out var firstInstance);
        if (!firstInstance)
        {
            Alert("ZolKaAirPlay est déjà lancé (voir la zone de notification, près de l'horloge).", MessageBoxImage.Information);
            return 1;
        }

        var paths = PortablePaths.Detect();
        try
        {
            paths.EnsureWritableDirs();
        }
        catch (Exception ex)
        {
            Alert($"Le dossier {paths.Root} n'est pas accessible en écriture :\n{ex.Message}\n\n" +
                  "Retirez la protection en écriture de la clé USB.", MessageBoxImage.Error);
            return 3;
        }

        var log = new Logger(paths.LogsDir);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Exception fatale : " + e.ExceptionObject);

        var app = CreateApplication();
        app.DispatcherUnhandledException += (_, e) =>
        {
            log.Error("Exception UI : " + e.Exception);
            e.Handled = true;
        };

        var server = new ServerController(paths, LauncherSettings.Load(paths.SettingsFile, log), log);
        server.ForgetDevices();
        var window = new MainWindow(server, new LogBuffer(log));
        using var video = VideoController.For(server);
        window.FrameChanged += video.ApplyFrame;
        window.Closed += (_, _) => app.Shutdown();
        app.SessionEnding += (_, _) => window.CloseNow();

        window.Show();
        log.Info($"ZolKaAirPlay démarré depuis {paths.Root}");
        log.Info($"Moteur : {(File.Exists(paths.UxPlayExe) ? paths.UxPlayExe : "ABSENT - lancez build_usb.ps1")}");
        if (server.Settings.AutoStartServer) window.OnToggleClick(window, new RoutedEventArgs());
        return app.Run();
    }

    /// <summary>Application WPF avec le thème chargé (utilisée aussi par les tests).</summary>
    internal static Application CreateApplication()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ZolKaAirPlay;component/Ui/Theme.xaml"),
        });
        return app;
    }

    private static void Alert(string text, MessageBoxImage icon) =>
        MessageBox.Show(text, "ZolKaAirPlay", MessageBoxButton.OK, icon);

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
