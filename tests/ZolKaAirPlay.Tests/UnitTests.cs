namespace ZolKaAirPlay.Tests;

public class SettingsTests
{
    [Theory]
    [InlineData("0001", true)]
    [InlineData("9999", true)]
    [InlineData("0000", false)] // refusé par UxPlay
    [InlineData("123", false)]
    [InlineData("12a4", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Pin_validation(string? pin, bool ok) => Assert.Equal(ok, LauncherSettings.IsValidPin(pin));

    [Fact]
    public void Invalid_values_are_repaired()
    {
        var s = new LauncherSettings { Pin = "0000", Resolution = "8K", Fps = 42 };
        s.Normalize();
        Assert.True(LauncherSettings.IsValidPin(s.Pin));
        Assert.Equal("1080p", s.Resolution);
        Assert.Equal(60, s.Fps);
    }

    [Theory]
    [InlineData(30)] [InlineData(60)] [InlineData(120)]
    public void Supported_frame_rates_reach_the_engine(int fps)
    {
        var s = new LauncherSettings { Fps = fps };
        s.Normalize();
        var args = string.Join(" ", UxPlayHost.BuildArguments(s));
        Assert.Contains($"@{fps} -fps {fps}", args);
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        var log = new Logger(null);
        new LauncherSettings { ReceiverName = "Salon é", Pin = "0042", PinEnabled = false }.Save(file, log);

        Assert.DoesNotContain("ResolutionSize", File.ReadAllText(file));
        var s = LauncherSettings.Load(file, log);
        Assert.Equal("Salon é", s.ReceiverName);
        Assert.Equal("0042", s.Pin);
        Assert.False(s.PinEnabled);
    }
}

public class ArgumentTests
{
    [Fact]
    public void Pin_always_comes_with_the_register()
    {
        var a = UxPlayHost.BuildArguments(new LauncherSettings { Pin = "1234" });
        var i = a.IndexOf("-pin");
        Assert.Equal(new[] { "-pin", "1234", "-reg", "trusted-devices.txt" }, a.Skip(i).Take(4));
    }

    [Fact]
    public void No_pin_when_disabled() =>
        Assert.DoesNotContain("-pin", UxPlayHost.BuildArguments(new LauncherSettings { PinEnabled = false }));

    [Fact]
    public void Pin_is_masked_in_the_log()
    {
        var line = UxPlayHost.FormatForLog(new[] { "-n", "Mon PC", "-pin", "1234", "-pw", "secret" });
        Assert.Equal("-n \"Mon PC\" -pin **** -pw ****", line);
    }

    [Fact]
    public void Extra_args_respect_quotes() =>
        Assert.Equal(new[] { "-m", "a b", "-x" }, UxPlayHost.SplitArgs("-m \"a b\"   -x"));
}

public class ClientTrackerTests
{
    private const string Request = "connection request from iPhone (Léa)  (iPhone12,1) with deviceID = AA:BB:CC:DD:EE:FF";

    [Fact]
    public void Device_leaves_when_its_last_socket_closes()
    {
        var t = new ClientTracker();
        t.Process("Accepted IPv4 client on socket 10, port 1");
        t.Process("Accepted IPv6 client on socket 11, port 2");
        Assert.Equal(EngineEvent.Connected, t.Process(Request));
        Assert.Equal("iPhone (Léa)", t.Device);
        Assert.Equal(EngineEvent.None, t.Process("Connection closed on socket 10"));
        Assert.Equal(EngineEvent.Disconnected, t.Process("Connection closed on socket 11"));
        Assert.Null(t.Device);
    }

    [Fact]
    public void Probe_without_request_is_not_a_device()
    {
        var t = new ClientTracker();
        t.Process("Accepted IPv4 client on socket 10, port 1");
        Assert.Equal(EngineEvent.None, t.Process("Connection closed on socket 10"));
    }

    [Fact]
    public void Pin_in_clear_text_is_a_secret() =>
        Assert.Equal(EngineEvent.PinSecret, new ClientTracker().Process("*** CLIENT MUST NOW ENTER PIN = \"1234\" AS AIRPLAY PASSWORD"));

    [Fact]
    public void Video_size_follows_the_device()
    {
        var t = new ClientTracker();
        Assert.Equal(EngineEvent.VideoSize, t.Process("zolka video-size 500 1080"));
        Assert.Equal((500, 1080), t.VideoSize);
        t.Process("zolka video-size 1920 886");
        Assert.Equal((1920, 886), t.VideoSize);
    }

    [Fact]
    public void Pin_drawing_is_reported_once()
    {
        var t = new ClientTracker();
        Assert.Equal(EngineEvent.PinRequested, t.Process("          .d888b.      d88      "));
        Assert.Equal(EngineEvent.PinSecret, t.Process("          d8P  Y8b    d888      "));
        Assert.Equal(EngineEvent.None, t.Process("Begin streaming to GStreamer video pipeline"));
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("zolka-tests-").FullName;
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}
