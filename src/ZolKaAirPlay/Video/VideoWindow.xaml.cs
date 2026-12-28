using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZolKaAirPlay.Video;

/// <summary>
/// Fenêtre de l'écran reçu : sans bordure, au ratio de l'appareil, ou en plein écran sur fond dégradé.
/// F11 / double-clic : plein écran. Échap : en sortir. Glisser l'image déplace la fenêtre.
/// </summary>
public partial class VideoWindow : Window
{
    private const double PhonePadding = 11, PhoneRadius = 42, ThinPadding = 1;
    private const double MinShortSide = 200;
    private static readonly TimeSpan PillDelay = TimeSpan.FromSeconds(2.5);

    private readonly ControlPill _pill = new();
    private readonly DispatcherTimer _mouse;
    private IntPtr _hwnd;
    private NativeMethods.RECT _restore;
    private NativeMethods.POINT _lastCursor;
    private DateTime _lastActivity;
    private int _videoW = 9, _videoH = 16, _rotation;
    private bool _phone, _closing;

    public bool IsFullscreen { get; private set; }
    public IntPtr VideoHandle => Host.Child;
    public bool HasLiveVideo => Host.HasLiveChild;

    /// <summary>Quarts de tour demandés par l'utilisateur, 0 à 3.</summary>
    public event Action<int>? RotationChanged;
    public event Action<bool>? OnTopChanged;
    public event Action? DisconnectRequested;
    public event Action? CaptureRequested;

    public VideoWindow(bool phoneFrame, bool onTop)
    {
        _phone = phoneFrame;
        InitializeComponent();
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/ZolKaAirPlay;component/app.ico"));
        Topmost = onTop;

        _pill.FullscreenClicked += () => SetFullscreen(!IsFullscreen);
        _pill.OnTopClicked += () => { Topmost = !Topmost; UpdatePill(); OnTopChanged?.Invoke(Topmost); };
        _pill.RotateClicked += Rotate;
        _pill.CaptureClicked += () => CaptureRequested?.Invoke();
        _pill.DisconnectClicked += () => DisconnectRequested?.Invoke();

        _mouse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
        _mouse.Tick += (_, _) => TrackMouse();

        Stage.SizeChanged += (_, _) => LayoutVideo();
        LocationChanged += (_, _) => PlacePill();
        StateChanged += (_, _) =>
        {
            // Win+Haut ou glisser vers le haut de l'écran : on passe en vrai plein écran
            if (WindowState != WindowState.Maximized) return;
            WindowState = WindowState.Normal;
            SetFullscreen(true);
        };
    }

    // ─────────────────────────────── Ouverture ───────────────────────────────

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private double Padding1 => _phone ? PhonePadding : IsFullscreen ? 0 : ThinPadding;
    private int PaddingPx => (int)Math.Round(Padding1 * Scale);
    private double Ratio => _rotation % 2 == 0 ? (double)_videoW / _videoH : (double)_videoH / _videoW;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        NativeMethods.SetDwm(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
        // Refait le calcul de la zone cliente avec notre WM_NCCALCSIZE
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    /// <summary>Affiche la fenêtre centrée, à une taille confortable pour ce ratio.</summary>
    public void Open(int videoW, int videoH, bool fullscreen)
    {
        SetSize(videoW, videoH);
        new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.TryGetMonitor(_hwnd, out _, out var work);
        var p = 2 * PaddingPx;
        var (w, h) = VideoGeometry.Fit(Ratio, work.Width * 0.62 - p, work.Height * 0.8 - p);
        SetBounds(work.Left + (work.Width - w - p) / 2, work.Top + (work.Height - h - p) / 2, w + p, h + p);
        ApplyShape();
        Show();
        _pill.Owner = this;
        _mouse.Start();
        if (fullscreen) SetFullscreen(true);
        Activate();
    }

    public void Attach(IntPtr gstWindow)
    {
        _rotation = 0; // chaque connexion crée un nouveau rendu, sans rotation
        Host.Attach(gstWindow);
        LayoutVideo();
    }

    public void SyncVideo() => Host.Sync();
    public void CloseVideo() => Host.CloseChild();
    public BitmapSource? CaptureVideo() => Host.Capture();
    public void Toast(string text) { PlacePill(); _pill.Toast(text); _lastActivity = DateTime.UtcNow; ShowPill(); }

    // ─────────────────────────────── Taille et forme ───────────────────────────────

    private void SetSize(int w, int h) { _videoW = Math.Max(1, w); _videoH = Math.Max(1, h); }

    /// <summary>L'appareil a tourné ou changé de format.</summary>
    public void SetVideoSize(int w, int h)
    {
        if (w == _videoW && h == _videoH) return;
        SetSize(w, h);
        RatioChanged();
    }

    private void Rotate()
    {
        _rotation = (_rotation + 1) % 4;
        RotationChanged?.Invoke(_rotation);
        RatioChanged();
    }

    public void SetPhoneFrame(bool phone)
    {
        if (_phone == phone) return;
        _phone = phone;
        RatioChanged();
        ApplyShape();
    }

    private void RatioChanged()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!IsFullscreen)
        {
            NativeMethods.GetWindowRect(_hwnd, out var r);
            Resize(r);
        }
        else
        {
            var (w, h) = Refit(_restore);
            _restore = Centered(_restore, w, h);
        }
        LayoutVideo();
    }

    private (int W, int H) Refit(NativeMethods.RECT r)
    {
        NativeMethods.TryGetMonitor(_hwnd, out _, out var work);
        var p = 2 * PaddingPx;
        var (w, h) = VideoGeometry.KeepArea(Math.Max(1, r.Width - p), Math.Max(1, r.Height - p), Ratio, work.Width * 0.94 - p, work.Height * 0.94 - p);
        return (w + p, h + p);
    }

    private NativeMethods.RECT Centered(NativeMethods.RECT r, int w, int h)
    {
        NativeMethods.TryGetMonitor(_hwnd, out _, out var work);
        var x = Math.Clamp(r.Left + (r.Width - w) / 2, work.Left, Math.Max(work.Left, work.Right - w));
        var y = Math.Clamp(r.Top + (r.Height - h) / 2, work.Top, Math.Max(work.Top, work.Bottom - h));
        return new NativeMethods.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    private void Resize(NativeMethods.RECT r)
    {
        var (w, h) = Refit(r);
        var c = Centered(r, w, h);
        SetBounds(c.Left, c.Top, w, h);
    }

    private void SetBounds(int x, int y, int w, int h) =>
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

    private void LayoutVideo()
    {
        if (_hwnd == IntPtr.Zero || Stage.ActualWidth < 1) return;
        var s = Scale;
        var margin = IsFullscreen && _phone ? 28.0 : 0.0;
        var pad = PaddingPx;
        var (w, h) = VideoGeometry.Fit(Ratio, Stage.ActualWidth * s - 2 * (pad + margin * s), Stage.ActualHeight * s - 2 * (pad + margin * s));
        // En fenêtre, l'arrondi au pixel ne doit pas laisser de liseré : l'image prend toute la place
        if (!IsFullscreen)
        {
            w = Math.Max(1, (int)Math.Round(Stage.ActualWidth * s) - 2 * pad);
            h = Math.Max(1, (int)Math.Round(Stage.ActualHeight * s) - 2 * pad);
        }
        Host.CornerRadius = _phone ? (int)((PhoneRadius - PhonePadding) * s) : 0;
        Host.Width = w / s;
        Host.Height = h / s;
        Bezel.Width = (w + 2 * pad) / s;
        Bezel.Height = (h + 2 * pad) / s;
        Bezel.CornerRadius = new CornerRadius(_phone ? PhoneRadius : 0);
        Bezel.BorderThickness = new Thickness(_phone ? 1.5 : 0);
        if (!IsFullscreen) ApplyShape();
        PlacePill();
    }

    private void ApplyShape()
    {
        if (_hwnd == IntPtr.Zero) return;
        var cut = _phone && !IsFullscreen;
        NativeMethods.GetWindowRect(_hwnd, out var r);
        NativeMethods.SetRoundedRegion(_hwnd, r.Width, r.Height, cut ? (int)(PhoneRadius * Scale) : 0);
        NativeMethods.SetDwm(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE,
            cut || IsFullscreen ? NativeMethods.DWMWCP_DONOTROUND : NativeMethods.DWMWCP_ROUND);
    }

    public void SetFullscreen(bool on)
    {
        if (on == IsFullscreen || _hwnd == IntPtr.Zero) return;
        if (on)
        {
            NativeMethods.GetWindowRect(_hwnd, out _restore);
            NativeMethods.TryGetMonitor(_hwnd, out var m, out _);
            IsFullscreen = true;
            ApplyShape();
            // Une fenêtre active aux dimensions exactes de l'écran masque la barre des tâches
            SetBounds(m.Left, m.Top, m.Width, m.Height);
            Activate();
        }
        else
        {
            IsFullscreen = false;
            Resize(_restore);
            ApplyShape();
        }
        LayoutVideo();
        UpdatePill();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WM_NCCALCSIZE when wParam != IntPtr.Zero:
                handled = true; // toute la fenêtre est à nous : pas de bordure Windows
                return IntPtr.Zero;

            case NativeMethods.WM_NCHITTEST when !IsFullscreen:
                var edge = HitEdge((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF));
                if (edge == 0) break;
                handled = true;
                return (IntPtr)edge;

            case NativeMethods.WM_SIZING:
                var r = Marshal.PtrToStructure<NativeMethods.RECT>(lParam);
                r = VideoGeometry.Constrain(r, wParam.ToInt32(), Ratio, PaddingPx, (int)(MinShortSide * Scale));
                Marshal.StructureToPtr(r, lParam, false);
                handled = true;
                return (IntPtr)1;
        }
        return IntPtr.Zero;
    }

    /// <summary>Code HT* du bord sous le curseur, 0 au milieu.</summary>
    private int HitEdge(int x, int y)
    {
        NativeMethods.GetWindowRect(_hwnd, out var r);
        var m = (int)(8 * Scale);
        bool left = x < r.Left + m, right = x >= r.Right - m, top = y < r.Top + m, bottom = y >= r.Bottom - m;
        if (_phone)
        {
            // Coins très arrondis : zone de prise plus large
            var c = (int)(26 * Scale);
            bool nl = x < r.Left + c, nr = x >= r.Right - c, nt = y < r.Top + c, nb = y >= r.Bottom - c;
            if ((nl || nr) && (nt || nb)) { left = nl; right = nr; top = nt; bottom = nb; }
        }
        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => 13, (_, true, true, _) => 14, (true, _, _, true) => 16, (_, true, _, true) => 17,
            (true, _, _, _) => 10, (_, true, _, _) => 11, (_, _, true, _) => 12, (_, _, _, true) => 15,
            _ => 0,
        };
    }

    // ─────────────────────────────── Clavier, souris, barre flottante ───────────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F11) SetFullscreen(!IsFullscreen);
        else if (e.Key == Key.Escape && IsFullscreen) SetFullscreen(false);
        else return;
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) SetFullscreen(!IsFullscreen);
        else if (!IsFullscreen && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    /// <summary>
    /// La souris est suivie par sondage : au-dessus de la vidéo, les messages ne sont pas garantis d'arriver jusqu'à WPF.
    /// </summary>
    private void TrackMouse()
    {
        Host.Sync();
        if (WindowState == WindowState.Minimized || !NativeMethods.GetCursorPos(out var p)) { HidePill(); return; }
        var under = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(p), NativeMethods.GA_ROOT);
        var overPill = _pill.IsVisible && under == _pill.Handle;
        var over = overPill || under == _hwnd;
        var moved = p.X != _lastCursor.X || p.Y != _lastCursor.Y;
        _lastCursor = p;

        if ((over && moved) || overPill) { _lastActivity = DateTime.UtcNow; ShowPill(); }
        else if (DateTime.UtcNow - _lastActivity > PillDelay) HidePill();
        Cursor = IsFullscreen && over && !_pill.Shown ? Cursors.None : null;
    }

    private void ShowPill()
    {
        if (_pill.Shown || _closing) return;
        UpdatePill();
        _pill.FadeIn();
        PlacePill();
    }

    private void HidePill() => _pill.FadeOut();

    private void UpdatePill() => _pill.Update(IsFullscreen, Topmost);

    private void PlacePill()
    {
        if (!_pill.IsVisible || _hwnd == IntPtr.Zero) return;
        NativeMethods.GetWindowRect(_hwnd, out var r);
        NativeMethods.GetWindowRect(_pill.Handle, out var p);
        var bottom = (int)((IsFullscreen ? 28 : _phone ? 24 : 12) * Scale);
        NativeMethods.SetWindowPos(_pill.Handle, IntPtr.Zero, r.Left + (r.Width - p.Width) / 2, r.Bottom - p.Height - bottom, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    // ─────────────────────────────── Fermeture ───────────────────────────────

    /// <summary>Ferme sans repasser par la déconnexion (flux déjà terminé).</summary>
    public void ForceClose()
    {
        _closing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || !HasLiveVideo) return;
        e.Cancel = true; // Alt+F4 : on déconnecte proprement, VideoController fermera ensuite
        DisconnectRequested?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _mouse.Stop();
        _pill.Close();
        base.OnClosed(e);
    }
}
