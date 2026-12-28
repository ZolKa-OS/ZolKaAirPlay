using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ZolKaAirPlay.Tests;

/// <summary>
/// Ouvre la vraie fenêtre, la fait passer par ses états puis la ferme.
/// Avec ZOLKA_SCREENSHOTS=dossier, enregistre aussi les captures du README et l'icône.
/// </summary>
public class WindowTests
{
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [Fact]
    public void Window_opens_and_closes()
    {
        Exception? error = null;
        var closed = false;
        var t = new Thread(() =>
        {
            try { Run(); closed = true; } catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "La fenêtre ne s'est pas fermée.");
        Assert.Null(error);
        Assert.True(closed);
    }

    private static void Run()
    {
        var shots = Environment.GetEnvironmentVariable("ZOLKA_SCREENSHOTS");
        using var dir = new TempDir();
        var paths = PortablePaths.ForRoot(dir.Path);
        paths.EnsureWritableDirs();
        var log = new Logger(paths.LogsDir);
        var settings = new LauncherSettings
        {
            ReceiverName = "ZolKa PC", Pin = "4821", MinimizeToTray = false,
            RemoveFirewallRulesOnExit = false, // les tests ne touchent pas au pare-feu
        };
        if (shots != null) IconFactory.SaveIco(Path.Combine(shots, "app.ico"), Theme.Accent);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var form = new MainForm(paths, settings, log);
        form.Shown += async (_, _) =>
        {
            await Task.Delay(300);
            form.Preview(ServerState.Running, "iPhone de Léa");
            log.Ok("Pare-feu : règles entrantes ajoutées.");
            log.Info("Réseau : Wi-Fi - 192.168.1.20 (passerelle 192.168.1.1)");
            log.Engine("UxPlay 1.74: An Open-Source AirPlay mirroring and audio-streaming server.");
            log.Ok("connection request from iPhone de Léa (iPhone12,1)");
            log.Warn("Profil réseau de 'Wi-Fi' : PUBLIC.");
            await Task.Delay(100);
            Shot(form, shots, "connecte");
            form.Preview(ServerState.Running, null);
            form.Preview(ServerState.Stopped, null);
            form.ShowAdvanced(true);
            await Task.Delay(100);
            Shot(form, shots, "avance");
            form.Close();
        };
        Application.Run(form);
    }

    private static void Shot(Form f, string? dir, string name)
    {
        if (dir == null) return;
        f.Refresh();
        using var bmp = new Bitmap(f.Width, f.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            var hdc = g.GetHdc();
            PrintWindow(f.Handle, hdc, 2); // PW_RENDERFULLCONTENT
            g.ReleaseHdc(hdc);
        }
        bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }
}
