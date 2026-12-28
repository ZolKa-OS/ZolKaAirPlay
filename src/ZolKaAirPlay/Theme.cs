using System.Drawing.Drawing2D;

namespace ZolKaAirPlay;

/// <summary>Palette et contrôles sombres (WinForms .NET 8 n'a pas de thème sombre intégré).</summary>
internal static class Theme
{
    public static readonly Color Window = Color.FromArgb(22, 23, 27);
    public static readonly Color Surface = Color.FromArgb(32, 34, 40);
    public static readonly Color Input = Color.FromArgb(44, 47, 55);
    public static readonly Color Border = Color.FromArgb(62, 66, 76);
    public static readonly Color Text = Color.FromArgb(236, 238, 242);
    public static readonly Color Muted = Color.FromArgb(160, 166, 178);
    public static readonly Color Disabled = Color.FromArgb(108, 113, 124);
    public static readonly Color Accent = Color.FromArgb(46, 125, 246);
    public static readonly Color Success = Color.FromArgb(62, 201, 126);
    public static readonly Color Warning = Color.FromArgb(240, 180, 70);
    public static readonly Color Danger = Color.FromArgb(240, 98, 98);

    public static Color ForLevel(LogLevel level) => level switch
    {
        LogLevel.Ok => Success,
        LogLevel.Warn => Warning,
        LogLevel.Error => Danger,
        LogLevel.Engine => Muted,
        _ => Text,
    };

    /// <summary>Barre de titre sombre (ignoré sans erreur sur les Windows 10 trop anciens).</summary>
    public static void DarkTitleBar(Form f)
    {
        var on = 1;
        _ = NativeMethods.DwmSetWindowAttribute(f.Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
    }

    public static void DarkScrollBars(Control c) => _ = NativeMethods.SetWindowTheme(c.Handle, "DarkMode_Explorer", null);

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Rectangle r, int radius, Color fill, Color? border = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        r.Width--; r.Height--;
        using var path = Round(r, radius);
        using var b = new SolidBrush(fill);
        g.FillPath(b, path);
        if (border is not { } c) return;
        using var pen = new Pen(c);
        g.DrawPath(pen, path);
    }
}

/// <summary>Panneau à coins arrondis.</summary>
internal sealed class Card : TableLayoutPanel
{
    public Card()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        AutoSize = true;
        Padding = new Padding(16, 12, 16, 12);
        Margin = new Padding(0, 0, 0, 10);
        BackColor = Theme.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Window);
        Theme.FillRound(e.Graphics, ClientRectangle, LogicalToDeviceUnits(8), Theme.Surface);
    }
}

internal sealed class FlatButton : Button
{
    private bool _hover;
    private Color _fill = Theme.Input;

    public Color Fill { get => _fill; set { _fill = value; Invalidate(); } }

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        Height = 32;
        Margin = new Padding(0, 3, 8, 3);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Window);
        var fill = !Enabled ? Theme.Input : _hover ? ControlPaint.Light(Fill, 0.25f) : Fill;
        Theme.FillRound(e.Graphics, ClientRectangle, LogicalToDeviceUnits(6), fill, Focused && ShowFocusCues ? Theme.Text : null);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Enabled ? Theme.Text : Theme.Disabled,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

internal sealed class DarkCheckBox : CheckBox
{
    public DarkCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = true;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 5, 20, 5);
    }

    public override Size GetPreferredSize(Size proposed)
    {
        var t = TextRenderer.MeasureText(Text, Font);
        return new Size(t.Width + LogicalToDeviceUnits(26), Math.Max(t.Height, LogicalToDeviceUnits(20)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        var s = LogicalToDeviceUnits(17);
        var box = new Rectangle(0, (Height - s) / 2, s, s);
        var fill = Checked ? (Enabled ? Theme.Accent : Theme.Disabled) : Theme.Input;
        Theme.FillRound(g, box, LogicalToDeviceUnits(4), fill, Focused && ShowFocusCues ? Theme.Text : Checked ? fill : Theme.Border);
        if (Checked)
        {
            using var pen = new Pen(Color.White, s / 8f);
            g.DrawLines(pen, new[]
            {
                new PointF(box.X + s * .24f, box.Y + s * .50f),
                new PointF(box.X + s * .42f, box.Y + s * .68f),
                new PointF(box.X + s * .74f, box.Y + s * .30f),
            });
        }
        var x = LogicalToDeviceUnits(23);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height),
            Enabled ? Theme.Text : Theme.Disabled, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

internal sealed class DarkComboBox : ComboBox
{
    public DarkComboBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Input;
        ForeColor = Theme.Text;
        ItemHeight = 20;
        Margin = new Padding(0, 4, 20, 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        Theme.FillRound(g, ClientRectangle, LogicalToDeviceUnits(4), Theme.Input, Focused ? Theme.Accent : Theme.Border);
        var arrow = LogicalToDeviceUnits(24);
        var color = Enabled ? Theme.Text : Theme.Disabled;
        TextRenderer.DrawText(g, GetItemText(SelectedItem), Font,
            new Rectangle(LogicalToDeviceUnits(6), 0, Width - arrow - LogicalToDeviceUnits(6), Height), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        float cx = Width - arrow / 2f, cy = Height / 2f, w = LogicalToDeviceUnits(4);
        using var pen = new Pen(color, 1.6f);
        g.DrawLines(pen, new[] { new PointF(cx - w, cy - w / 2), new PointF(cx, cy + w / 2), new PointF(cx + w, cy - w / 2) });
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        using var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Theme.Accent : Theme.Input);
        e.Graphics.FillRectangle(b, e.Bounds);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, e.Bounds, Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

internal sealed class DarkMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Surface;
    public override Color ImageMarginGradientBegin => Theme.Surface;
    public override Color ImageMarginGradientMiddle => Theme.Surface;
    public override Color ImageMarginGradientEnd => Theme.Surface;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Theme.Accent;
    public override Color MenuItemSelected => Theme.Input;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
}

internal static class IconFactory
{
    /// <summary>Écran + triangle, dessinés dans un repère de 32×32.</summary>
    public static Bitmap Draw(int size, Color color)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 32f, size / 32f);
        using var b = new SolidBrush(color);
        using var w = new SolidBrush(Color.White);
        using (var screen = Theme.Round(new Rectangle(2, 3, 28, 20), 4)) g.FillPath(b, screen);
        g.FillPolygon(w, new[] { new PointF(16, 13), new PointF(5, 30), new PointF(27, 30) });
        g.FillPolygon(b, new[] { new PointF(16, 16.5f), new PointF(8.5f, 28), new PointF(23.5f, 28) });
        return bmp;
    }

    public static Icon Create(Color color)
    {
        using var bmp = Draw(32, color);
        var h = bmp.GetHicon();
        using var tmp = Icon.FromHandle(h);
        var icon = (Icon)tmp.Clone();
        NativeMethods.DestroyIcon(h);
        return icon;
    }

    /// <summary>Fichier .ico (images PNG) utilisé comme icône de l'exécutable.</summary>
    public static void SaveIco(string file, Color color)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 256 };
        var images = sizes.Select(s =>
        {
            using var bmp = Draw(s, color);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToList();
        using var w = new BinaryWriter(File.Create(file));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); // 0 = 256
            w.Write((short)0); w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
