using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZolKaAirPlay.Ui;

/// <summary>Icône près de l'horloge, par l'API Windows : WPF n'en propose pas, et WinForms pèserait 20 Mo pour elle seule.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private const int WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 16;

    private readonly HwndSource _window = new(new HwndSourceParameters("ZolKaAirPlay.Tray") { WindowStyle = 0, Width = 0, Height = 0 });
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly MenuItem _toggle = new();
    private readonly ContextMenu _menu = new();
    private readonly Action _show;
    private readonly IntPtr _off = Draw("TextFaint"), _waiting = Draw("Success"), _connected = Draw("Accent");
    private NOTIFYICONDATA _data;

    public TrayIcon(Action show, Action toggle, Action quit)
    {
        _show = show;
        _toggle.Click += (_, _) => toggle();
        var open = new MenuItem { Header = "Afficher" };
        open.Click += (_, _) => show();
        var exit = new MenuItem { Header = "Quitter" };
        exit.Click += (_, _) => quit();
        foreach (var item in new[] { open, _toggle, exit }) _menu.Items.Add(item);

        _data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window.Handle, uID = 1,
            uCallbackMessage = CallbackMessage, szTip = "", szInfo = "", szInfoTitle = "",
        };
        // Le logiciel est administrateur : sans ceci, Windows bloque l'annonce de redémarrage de l'Explorateur
        ChangeWindowMessageFilterEx(_window.Handle, _taskbarCreated, 1, IntPtr.Zero);
        _window.AddHook(WndProc);
        Update(ServerState.Stopped, "", null);
        Send(NIM_ADD, NIF_MESSAGE | NIF_ICON | NIF_TIP);
    }

    public void Update(ServerState state, string name, string? device)
    {
        var running = state is ServerState.Running or ServerState.Starting;
        _data.hIcon = state != ServerState.Running ? _off : device != null ? _connected : _waiting;
        _toggle.Header = running ? "Arrêter" : "Démarrer";
        var tip = "ZolKaAirPlay - " + (running ? device ?? name : "arrêté");
        _data.szTip = tip.Length > 127 ? tip[..127] : tip;
        Send(NIM_MODIFY, NIF_ICON | NIF_TIP);
    }

    public void Notify(string text)
    {
        _data.szInfoTitle = "ZolKaAirPlay";
        _data.szInfo = text.Length > 255 ? text[..255] : text;
        Send(NIM_MODIFY, NIF_INFO);
    }

    public void Dispose()
    {
        Send(NIM_DELETE, 0);
        _window.Dispose();
        foreach (var icon in new[] { _off, _waiting, _connected }) DestroyIcon(icon);
    }

    private void Send(uint message, uint flags)
    {
        _data.uFlags = flags;
        Shell_NotifyIcon(message, ref _data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)_taskbarCreated) Send(NIM_ADD, NIF_MESSAGE | NIF_ICON | NIF_TIP); // l'Explorateur a redémarré
        if (msg != CallbackMessage) return IntPtr.Zero;
        handled = true;
        switch (lParam.ToInt32())
        {
            case WM_LBUTTONDBLCLK:
                _show();
                break;
            case WM_RBUTTONUP:
                SetForegroundWindow(hwnd); // sinon le menu resterait ouvert en cliquant ailleurs
                _menu.IsOpen = true;
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Le Z de ZolKa OS, avec une pastille de la couleur de l'état.</summary>
    private static IntPtr Draw(string stateBrush)
    {
        const int size = 32;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var z = new Pen((Brush)Application.Current.FindResource("AccentFill"), 6)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            // Le Z s'arrête autour de la pastille
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, size, size)),
                new EllipseGeometry(new Point(24.5, 24.5), 8.5, 8.5)));
            dc.DrawGeometry(null, z, Geometry.Parse("M5,5 H27 L5,27 H27"));
            dc.Pop();
            dc.DrawEllipse((Brush)Application.Current.FindResource(stateBrush), null, new Point(24.5, 24.5), 6.5, 6.5);
        }
        var image = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var pixels = new byte[size * size * 4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, size * 4, 0);

        var color = CreateBitmap(size, size, 1, 32, pixels);
        var mask = CreateBitmap(size, size, 1, 1, new byte[size * size / 8]);
        var info = new ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
        var icon = CreateIconIndirect(ref info);
        NativeMethods.DeleteObject(color);
        NativeMethods.DeleteObject(mask);
        return icon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint message, uint action, IntPtr status);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bits, byte[] pixels);
}
