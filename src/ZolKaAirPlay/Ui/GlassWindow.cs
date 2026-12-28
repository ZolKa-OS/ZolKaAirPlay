using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace ZolKaAirPlay.Ui;

/// <summary>
/// Fenêtre sans barre de titre Windows, à fond translucide.
/// WPF n'a pas d'équivalent de backdrop-filter : le flou est fait par Windows 11 (Acrylic) derrière la fenêtre,
/// et le dégradé avec lueurs est peint par-dessus. Avant Windows 11 22H2, le même dégradé est simplement opaque.
/// </summary>
public class GlassWindow : Window
{
    private const double GlassOpacity = 0.86;
    private static readonly bool SupportsAcrylic = Environment.OSVersion.Version.Build >= 22621;

    /// <summary>Hauteur de la zone de déplacement, en haut de la fenêtre.</summary>
    protected virtual double TitleHeight => 44;

    public GlassWindow()
    {
        WindowStyle = WindowStyle.None;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Foreground = Brushes.White;
        SetResourceReference(FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Loaded += (_, _) => { if (SizeToContent == SizeToContent.Manual) return; InvalidateMeasure(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = TitleHeight,
            ResizeBorderThickness = ResizeMode == ResizeMode.NoResize ? new Thickness(0) : new Thickness(6),
            GlassFrameThickness = new Thickness(-1),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
        NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, NativeMethods.DWMWCP_ROUND);

        var brush = ((Brush)FindResource("WindowBackdrop")).Clone();
        if (SupportsAcrylic && NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, NativeMethods.DWMSBT_TRANSIENTWINDOW))
        {
            HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
            brush.Opacity = GlassOpacity;
        }
        brush.Freeze();
        Background = brush;
        HwndSource.FromHwnd(hwnd)!.AddHook(WndProc);
    }

    /// <summary>Une fenêtre sans barre de titre agrandie recouvrirait la barre des tâches : on la limite à la zone de travail.</summary>
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_GETMINMAXINFO) return IntPtr.Zero;
        if (NativeMethods.TryGetMonitor(hwnd, out var monitor, out var work))
        {
            var info = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            info.ptMaxPosition = new NativeMethods.POINT { X = work.Left - monitor.Left, Y = work.Top - monitor.Top };
            info.ptMaxSize = new NativeMethods.POINT { X = work.Width, Y = work.Height };
            Marshal.StructureToPtr(info, lParam, false);
        }
        return IntPtr.Zero; // WPF complète avec MinWidth / MinHeight
    }
}
