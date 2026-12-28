using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZolKaAirPlay.Video;

/// <summary>
/// Conteneur Win32 qui accueille la fenêtre vidéo de GStreamer (créée par le processus uxplay.exe).
/// Elle est désactivée pour la souris et le clavier : tout revient à notre fenêtre (déplacement, F11, Échap).
/// </summary>
internal sealed class VideoHost : HwndHost
{
    private IntPtr _container;

    /// <summary>Fenêtre GStreamer intégrée, zéro si aucune.</summary>
    public IntPtr Child { get; private set; }
    public bool HasLiveChild => Child != IntPtr.Zero && NativeMethods.IsWindow(Child);

    /// <summary>Rayon des coins en pixels, 0 = angles droits.</summary>
    public int CornerRadius { get; set; }

    public void Attach(IntPtr child)
    {
        Child = child;
        NativeMethods.SetWindowLongPtr(child, NativeMethods.GWL_STYLE, (IntPtr)(NativeMethods.WS_CHILD | NativeMethods.WS_CLIPSIBLINGS));
        NativeMethods.SetParent(child, _container);
        NativeMethods.EnableWindow(child, false);
        Sync(force: true);
    }

    /// <summary>Recale l'image sur le conteneur (GStreamer peut redimensionner sa fenêtre de lui-même).</summary>
    public void Sync(bool force = false)
    {
        if (!HasLiveChild) return;
        NativeMethods.GetClientRect(_container, out var target);
        NativeMethods.GetClientRect(Child, out var current);
        if (!force && target.Width == current.Width && target.Height == current.Height && NativeMethods.IsWindowVisible(Child)) return;
        // ASYNC : la fenêtre appartient à un autre processus, on n'attend jamais sa réponse
        NativeMethods.SetWindowPos(Child, IntPtr.Zero, 0, 0, target.Width, target.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW |
            NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_ASYNCWINDOWPOS);
    }

    /// <summary>Ferme la fenêtre GStreamer : UxPlay déconnecte alors l'appareil et se remet en attente.</summary>
    public void CloseChild()
    {
        if (HasLiveChild) NativeMethods.PostMessage(Child, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Image affichée, en pixels réels. Null si rien n'est affiché.</summary>
    public BitmapSource? Capture()
    {
        if (!HasLiveChild) return null;
        NativeMethods.GetClientRect(Child, out var r);
        if (r.Width <= 0 || r.Height <= 0) return null;
        var screen = NativeMethods.GetDC(IntPtr.Zero);
        var dc = NativeMethods.CreateCompatibleDC(screen);
        var bmp = NativeMethods.CreateCompatibleBitmap(screen, r.Width, r.Height);
        var old = NativeMethods.SelectObject(dc, bmp);
        try
        {
            if (!NativeMethods.PrintWindow(Child, dc, NativeMethods.PW_RENDERFULLCONTENT)) return null;
            NativeMethods.SelectObject(dc, old);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, null);
            return new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0); // sans transparence
        }
        finally
        {
            NativeMethods.SelectObject(dc, old);
            NativeMethods.DeleteObject(bmp);
            NativeMethods.DeleteDC(dc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        _container = NativeMethods.CreateWindowEx(0, "static", "", NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPCHILDREN,
            0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, _container);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => NativeMethods.DestroyWindow(hwnd.Handle);

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        NativeMethods.GetClientRect(_container, out var r);
        NativeMethods.SetRoundedRegion(_container, r.Width, r.Height, CornerRadius);
        Sync();
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_NCHITTEST)
        {
            handled = true;
            return NativeMethods.HTTRANSPARENT; // la souris traverse vers VideoWindow
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }
}
