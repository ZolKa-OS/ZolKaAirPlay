using ZolKaAirPlay.Video;

namespace ZolKaAirPlay.Tests;

public class GeometryTests
{
    private const double Portrait = 500.0 / 1080;

    [Theory]
    [InlineData(1920, 1040)]
    [InlineData(300, 3000)]
    public void Fit_stays_inside_and_keeps_the_ratio(int maxW, int maxH)
    {
        var (w, h) = VideoGeometry.Fit(Portrait, maxW, maxH);
        Assert.True(w <= maxW && h <= maxH);
        Assert.Equal(Portrait, (double)w / h, 2);
        Assert.True(w == maxW || h == maxH);
    }

    [Fact]
    public void Turning_the_phone_keeps_the_same_size_on_screen()
    {
        Assert.Equal((1080, 500), VideoGeometry.KeepArea(500, 1080, 1 / Portrait, 1900, 1000));
        var (w, h) = VideoGeometry.KeepArea(900, 400, Portrait, 1900, 700); // trop haut : réduit
        Assert.True(w <= 1900 && h <= 700);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public void Resizing_keeps_the_ratio_and_the_opposite_corner(int edge)
    {
        var from = new NativeMethods.RECT { Left = 100, Top = 100, Right = 850, Bottom = 1100 };
        var r = VideoGeometry.Constrain(from, edge, Portrait, 10, 200);
        Assert.Equal(Portrait, (r.Width - 20.0) / (r.Height - 20), 2);
        if (edge is 1 or 4 or 7) Assert.Equal(from.Right, r.Right); else Assert.Equal(from.Left, r.Left);
        if (edge is 3 or 4 or 5) Assert.Equal(from.Bottom, r.Bottom); else Assert.Equal(from.Top, r.Top);
    }

    [Fact]
    public void Resizing_never_goes_below_the_minimum()
    {
        var r = VideoGeometry.Constrain(new NativeMethods.RECT { Right = 20, Bottom = 20 }, 8, Portrait, 0, 200);
        Assert.Equal(200, r.Width);
    }
}
