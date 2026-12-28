using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ZolKaAirPlay.Ui;
using ZolKaAirPlay.Video;

namespace ZolKaAirPlay.Tests;

/// <summary>
/// Ouvre les vraies fenêtres. Avec ZOLKA_SCREENSHOTS=dossier, enregistre les captures (celles du README).
/// Avec ZOLKA_GST=chemin de gst-launch-1.0.exe, teste aussi l'intégration d'une vraie fenêtre GStreamer.
/// </summary>
public class WindowTests
{
    private static readonly string? Shots = Environment.GetEnvironmentVariable("ZOLKA_SCREENSHOTS");
    private static readonly Lazy<Dispatcher> Ui = new(StartUi);

    /// <summary>Une seule Application WPF est permise par processus : les tests partagent ce fil.</summary>
    private static Dispatcher StartUi()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            try
            {
                Program.CreateApplication();
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    }

    private static Task OnUi(Func<Task> test) => Ui.Value.InvokeAsync(test).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(60));

    private static ServerController NewServer(TempDir dir)
    {
        var paths = PortablePaths.ForRoot(dir.Path);
        paths.EnsureWritableDirs();
        return new ServerController(paths, new LauncherSettings
        {
            ReceiverName = "ZolKa PC", Pin = "4821", MinimizeToTray = false,
            RemoveFirewallRulesOnExit = false, // les tests ne touchent pas au pare-feu
        }, new Logger(paths.LogsDir));
    }

    [Fact]
    public Task Main_window_goes_through_its_states_and_closes() => OnUi(async () =>
    {
        using var dir = new TempDir();
        var server = NewServer(dir);
        var buffer = new LogBuffer(server.Log);
        var w = new MainWindow(server, buffer);
        var closed = new TaskCompletionSource();
        w.Closed += (_, _) => closed.SetResult();
        w.Show();
        await Shot(w, "arrete");
        w.Show(ServerState.Running, null);
        await Shot(w, "attente");
        ScreenShot(w, "ecran");
        w.Show(ServerState.Running, "iPhone de Léa");
        await Shot(w, "connecte");
        w.Show(ServerState.Stopped, null);
        w.ShowAdvanced(true);
        await Shot(w, "avance");

        server.Log.Ok("Pare-feu : règles entrantes ajoutées.");
        server.Log.Info("Réseau : Wi-Fi - 192.168.1.20 (passerelle 192.168.1.1)");
        server.Log.Engine("UxPlay 1.74: An Open-Source AirPlay mirroring and audio-streaming server.");
        server.Log.Ok("connection request from iPhone de Léa (iPhone12,1)");
        server.Log.Warn("Profil réseau de 'Wi-Fi' : PUBLIC.");
        server.Log.Error("Exemple d'erreur");
        var log = new LogWindow(buffer) { Owner = w };
        log.Show();
        await Shot(log, "journal");
        Assert.Equal(6, buffer.Lines.Count);
        log.Close();

        var dialog = new GlassDialog("Oublier les appareils ?", "Tous les appareils devront ressaisir le code PIN à leur prochaine connexion.", "Oublier") { Owner = w };
        dialog.Show();
        await Shot(dialog, "dialogue");
        dialog.Close();

        w.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    });

    [Theory]
    [InlineData("d3d11videosink")]
    [InlineData("d3d12videosink")]
    public Task Gstreamer_window_is_embedded_and_controlled(string sink) => OnUi(async () =>
    {
        var gst = Environment.GetEnvironmentVariable("ZOLKA_GST");
        if (gst == null) return;
        using var dir = new TempDir();
        var server = NewServer(dir);
        var p = Process.Start(new ProcessStartInfo(gst,
            "-q videotestsrc is-live=true pattern=smpte ! video/x-raw,width=500,height=1080,framerate=30/1 ! videoconvert ! " + sink)
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })!;
        using var video = new VideoController(server.Settings, server.Paths, server.Log, _ => { });
        try
        {
            video.SetVideoSize(500, 1080);
            video.Watch(p.Id);
            var errors = "";
            server.Log.LineLogged += (_, text) => errors += text + Environment.NewLine;
            await Until(() => video.Window != null, () => errors);
            var w = video.Window!;
            await Task.Delay(800);
            Assert.True(w.HasLiveVideo);
            AssertRatio(w, 500.0 / 1080);

            var image = w.CaptureVideo();
            Assert.NotNull(image);
            byte[] left = new byte[3], right = new byte[3];
            image!.CopyPixels(new Int32Rect(5, image.PixelHeight / 4, 1, 1), left, 3, 0);
            image.CopyPixels(new Int32Rect(image.PixelWidth - 5, image.PixelHeight / 4, 1, 1), right, 3, 0);
            Assert.NotEqual(left, right); // les barres de la mire, pas une image unie
            w.Toast("Capture enregistrée");
            await Task.Delay(300);
            ScreenShot(w, "video_fenetre");

            server.Settings.PhoneFrame = true;
            video.ApplyFrame();
            await Task.Delay(400);
            ScreenShot(w, "video_iphone");

            video.SetVideoSize(1080, 500);
            await Task.Delay(300);
            AssertRatio(w, 1080.0 / 500, padding: 22);
            ScreenShot(w, "video_paysage");
            video.SetVideoSize(500, 1080);

            w.SetFullscreen(true);
            await Task.Delay(700);
            NativeMethods.TryGetMonitor(w.VideoHandle, out var monitor, out _);
            Assert.Equal((monitor.Width, monitor.Height), Size(w));
            ScreenShot(w, "video_plein_ecran");
            w.SetFullscreen(false);
            await Task.Delay(300);
            AssertRatio(w, 500.0 / 1080, padding: 22);

            w.CloseVideo(); // « Déconnecter »
            await Until(() => video.Window == null);
        }
        finally
        {
            if (!p.HasExited) p.Kill();
        }
    });

    private static async Task Until(Func<bool> condition, Func<string>? details = null)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "Délai dépassé. " + details?.Invoke());
    }

    private static (int, int) Size(Window w)
    {
        NativeMethods.GetWindowRect(new WindowInteropHelper(w).Handle, out var r);
        return (r.Width, r.Height);
    }

    private static void AssertRatio(Window w, double ratio, int padding = 2)
    {
        var (width, height) = Size(w);
        Assert.Equal(ratio, (double)(width - padding) / (height - padding), 0.02);
    }

    private static async Task Shot(Window w, string name)
    {
        await Task.Delay(450); // fin des animations
        if (Shots == null) return;
        var h = new WindowInteropHelper(w).Handle;
        NativeMethods.GetWindowRect(h, out var r);
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            NativeMethods.PrintWindow(h, dc, NativeMethods.PW_RENDERFULLCONTENT);
            g.ReleaseHdc(dc);
        }
        bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
    }

    /// <summary>Copie de l'écran : seule façon de voir ensemble la vidéo et la barre flottante.</summary>
    private static void ScreenShot(Window w, string name)
    {
        if (Shots == null) return;
        NativeMethods.GetWindowRect(new WindowInteropHelper(w).Handle, out var r);
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
    }
}
