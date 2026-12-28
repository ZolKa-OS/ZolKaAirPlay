using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZolKaAirPlay.Video;

/// <summary>
/// Relie le moteur à <see cref="VideoWindow"/> : repère la fenêtre que GStreamer crée dans uxplay.exe,
/// l'intègre avant qu'elle ne soit visible, et ferme la nôtre quand le flux s'arrête.
/// </summary>
public sealed class VideoController : IDisposable
{
    /// <summary>UxPlay recrée sa fenêtre lors d'une reconnexion : on patiente avant de fermer la nôtre.</summary>
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(1200);

    private readonly LauncherSettings _settings;
    private readonly PortablePaths _paths;
    private readonly Logger _log;
    private readonly Action<string> _send;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _poll;
    private readonly NativeMethods.WinEventProc _onWindowEvent; // référence gardée : appelée par Windows
    private IntPtr _hook;
    private int _pid;
    private DateTime? _lostAt;
    private (int W, int H) _size;

    public VideoWindow? Window { get; private set; }

    public VideoController(LauncherSettings settings, PortablePaths paths, Logger log, Action<string> send)
    {
        _settings = settings;
        _paths = paths;
        _log = log;
        _send = send;
        _onWindowEvent = OnWindowEvent;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _poll.Tick += (_, _) => Poll();
    }

    public static VideoController For(ServerController server)
    {
        var v = new VideoController(server.Settings, server.Paths, server.Log, server.Host.Send);
        server.Host.VideoSizeChanged += (w, h) => v._ui.BeginInvoke(() => v.SetVideoSize(w, h));
        server.Changed += () => v._ui.BeginInvoke(() =>
        {
            v.Watch(server.Host.EngineProcessId ?? 0);
            if (v.Window != null && server.Device != null) v.Window.Title = server.Device + " - ZolKaAirPlay";
        });
        return v;
    }

    /// <summary>Surveille les fenêtres de ce processus, 0 pour arrêter.</summary>
    public void Watch(int pid)
    {
        if (pid == _pid) return;
        if (_hook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _pid = pid;
        if (pid == 0)
        {
            _poll.Stop();
            CloseWindow();
            return;
        }
        _hook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_SHOW, IntPtr.Zero,
            _onWindowEvent, (uint)pid, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
        _poll.Start();
    }

    public void SetVideoSize(int w, int h)
    {
        _size = (w, h);
        Window?.SetVideoSize(w, h);
    }

    public void ApplyFrame() => Window?.SetPhoneFrame(_settings.PhoneFrame);

    private void OnWindowEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject == 0 && hwnd != IntPtr.Zero) TryAttach(hwnd);
    }

    private void Poll()
    {
        // Secours si un événement a été manqué. Seules les fenêtres de premier niveau sont listées, donc pas la nôtre.
        NativeMethods.EnumWindows((h, _) => { TryAttach(h); return true; }, IntPtr.Zero);

        if (Window == null) return;
        if (Window.HasLiveVideo) { _lostAt = null; Window.SyncVideo(); return; }
        _lostAt ??= DateTime.UtcNow;
        if (DateTime.UtcNow - _lostAt > CloseDelay) CloseWindow();
    }

    private static bool IsVideoWindow(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, name, name.Capacity);
        return name.ToString().StartsWith("GSTD3D", StringComparison.OrdinalIgnoreCase); // GSTD3D11, GstD3D12Hwnd
    }

    private void TryAttach(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != _pid || !IsVideoWindow(hwnd) || Window?.VideoHandle == hwnd) return;
        if (NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT) != hwnd) return;

        try
        {
            _lostAt = null;
            if (Window == null)
            {
                var (w, h) = _size;
                if (w <= 0 || h <= 0)
                {
                    NativeMethods.GetClientRect(hwnd, out var r);
                    (w, h) = r.Width > 0 && r.Height > 0 ? (r.Width, r.Height) : (9, 16);
                }
                Window = Create();
                Window.Open(w, h, _settings.Fullscreen);
            }
            Window.Attach(hwnd);
        }
        catch (Exception ex)
        {
            _log.Error("Fenêtre vidéo : " + ex.Message);
        }
    }

    private VideoWindow Create()
    {
        var w = new VideoWindow(_settings.PhoneFrame, _settings.VideoOnTop);
        w.RotationChanged += n => _send($"rotate {n}");
        w.OnTopChanged += on => _settings.VideoOnTop = on;
        w.CaptureRequested += Capture;
        w.DisconnectRequested += w.CloseVideo;
        w.Closed += (_, _) => { if (Window == w) Window = null; };
        return w;
    }

    private void Capture()
    {
        try
        {
            var image = Window?.CaptureVideo() ?? throw new InvalidOperationException("aucune image affichée");
            Directory.CreateDirectory(_paths.CapturesDir);
            var file = Path.Combine(_paths.CapturesDir, $"iPhone {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}.png");
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
            using (var stream = File.Create(file)) png.Save(stream);
            _log.Ok("Capture enregistrée : " + file);
            Window.Toast("Capture enregistrée");
        }
        catch (Exception ex)
        {
            _log.Error("Capture impossible : " + ex.Message);
            Window?.Toast("Capture impossible");
        }
    }

    private void CloseWindow()
    {
        _lostAt = null;
        var w = Window;
        Window = null;
        w?.ForceClose();
    }

    public void Dispose() => Watch(0);
}
