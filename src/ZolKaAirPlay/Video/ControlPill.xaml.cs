using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ZolKaAirPlay.Video;

/// <summary>
/// Barre flottante au-dessus de la vidéo. C'est une fenêtre à part : WPF ne peut rien dessiner
/// par-dessus une surface Direct3D intégrée dans la même fenêtre.
/// </summary>
public partial class ControlPill : Window
{
    private readonly DispatcherTimer _toast = new() { Interval = TimeSpan.FromSeconds(2.2) };

    public IntPtr Handle { get; private set; }
    /// <summary>Visible ou en train d'apparaître.</summary>
    public bool Shown { get; private set; }

    public event Action? FullscreenClicked, OnTopClicked, RotateClicked, CaptureClicked, DisconnectClicked;

    public ControlPill()
    {
        InitializeComponent();
        BtnFull.Click += (_, _) => FullscreenClicked?.Invoke();
        BtnTop.Click += (_, _) => OnTopClicked?.Invoke();
        BtnRotate.Click += (_, _) => RotateClicked?.Invoke();
        BtnShot.Click += (_, _) => CaptureClicked?.Invoke();
        BtnStop.Click += (_, _) => DisconnectClicked?.Invoke();
        _toast.Tick += (_, _) => { _toast.Stop(); ToastBox.Visibility = Visibility.Collapsed; };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        // Cliquer sur la barre ne doit pas voler le clavier à la vidéo (F11, Échap)
        var ex = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE,
            (IntPtr)(ex | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW));
    }

    public void Update(bool fullscreen, bool onTop)
    {
        BtnFull.Content = fullscreen ? "" : "";
        BtnFull.ToolTip = fullscreen ? "Quitter le plein écran (Échap)" : "Plein écran (F11)";
        BtnTop.Content = onTop ? "" : "";
        BtnTop.Tag = onTop ? "on" : null;
        BtnTop.ToolTip = onTop ? "Ne plus garder au premier plan" : "Épingler au premier plan";
    }

    public void Toast(string text)
    {
        ToastText.Text = text;
        ToastBox.Visibility = Visibility.Visible;
        _toast.Stop();
        _toast.Start();
    }

    public void FadeIn()
    {
        if (Shown) return;
        Shown = true;
        if (!IsVisible) Show();
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
    }

    public void FadeOut()
    {
        if (!Shown) return;
        Shown = false;
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
        a.Completed += (_, _) => { if (!Shown && IsVisible) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }
}
