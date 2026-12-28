namespace ZolKaAirPlay.Video;

/// <summary>Calculs de taille de la fenêtre vidéo, en pixels. Sans dépendance à l'interface.</summary>
public static class VideoGeometry
{
    /// <summary>Plus grande image au ratio donné tenant dans la zone.</summary>
    public static (int W, int H) Fit(double ratio, double maxW, double maxH)
    {
        maxW = Math.Max(1, maxW);
        maxH = Math.Max(1, maxH);
        var w = Math.Min(maxW, maxH * ratio);
        return (Math.Max(1, (int)Math.Round(w)), Math.Max(1, (int)Math.Round(w / ratio)));
    }

    /// <summary>Même surface à l'écran, nouveau ratio (rotation de l'iPhone), sans dépasser la zone de travail.</summary>
    public static (int W, int H) KeepArea(int w, int h, double ratio, double maxW, double maxH)
    {
        var height = Math.Sqrt((double)w * h / ratio);
        var width = height * ratio;
        return width <= maxW && height <= maxH
            ? ((int)Math.Round(width), (int)Math.Round(height))
            : Fit(ratio, maxW, maxH);
    }

    /// <summary>
    /// Corrige le rectangle proposé par Windows pendant un redimensionnement (WM_SIZING) pour garder le ratio.
    /// </summary>
    /// <param name="edge">WMSZ_* : 1 gauche, 2 droite, 3 haut, 4/5 coins hauts, 6 bas, 7/8 coins bas.</param>
    /// <param name="padding">Épaisseur du cadre autour de l'image.</param>
    public static NativeMethods.RECT Constrain(NativeMethods.RECT r, int edge, double ratio, int padding, int minShortSide)
    {
        var p = 2 * padding;
        double w = r.Width - p, h = r.Height - p;
        if (edge is 3 or 6) w = h * ratio; // bord haut ou bas : la hauteur commande
        else h = w / ratio;

        var scale = Math.Max(1, minShortSide / Math.Max(1, Math.Min(w, h)));
        int newW = (int)Math.Round(w * scale) + p, newH = (int)Math.Round(h * scale) + p;

        if (edge is 1 or 4 or 7) r.Left = r.Right - newW; else r.Right = r.Left + newW;
        if (edge is 3 or 4 or 5) r.Top = r.Bottom - newH; else r.Bottom = r.Top + newH;
        return r;
    }
}
