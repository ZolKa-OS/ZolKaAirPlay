using System.Collections.Concurrent;

namespace ZolKaAirPlay.Tests;

/// <summary>Supervision réelle d'un processus, avec le faux moteur.</summary>
public sealed class HostTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ConcurrentQueue<(LogLevel Level, string Line)> _lines = new();
    private readonly UxPlayHost _host;

    public HostTests()
    {
        NativeMethods.FreeConsole(); // comme le vrai lanceur WinForms : condition pour envoyer Ctrl+C
        var paths = PortablePaths.ForRoot(_dir.Path);
        paths.EnsureWritableDirs();
        Directory.CreateDirectory(paths.RuntimeBin);
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fake")))
            File.Copy(f, Path.Combine(paths.RuntimeBin, Path.GetFileName(f)));
        var log = new Logger(null);
        log.LineLogged += (l, s) => _lines.Enqueue((l, s));
        _host = new UxPlayHost(paths, log);
    }

    public void Dispose() { _host.Dispose(); _dir.Dispose(); }

    private static LauncherSettings Named(string name) => new() { ReceiverName = name, AutoRestart = false };

    private static bool Wait(Func<bool> f) => SpinWait.SpinUntil(f, TimeSpan.FromSeconds(15));

    private string Dump() => string.Join("\n", _lines.Select(l => l.Line));

    [Fact]
    public void Start_then_clean_stop_repeatedly()
    {
        // Répété : l'erreur « No process is associated » était une course entre Stop() et Exited
        for (var i = 0; i < 8; i++)
        {
            string? device = null;
            void OnClient(string? d) => device = d ?? device;
            _host.ClientChanged += OnClient;
            Assert.True(_host.Start(Named("ok")));
            Assert.True(Wait(() => device == "iPhone de Test"), Dump());
            _host.ClientChanged -= OnClient;
            _host.Stop();
            Assert.True(Wait(() => _host.State == ServerState.Stopped), Dump());
        }
        Assert.DoesNotContain(_lines, l => l.Level is LogLevel.Error or LogLevel.Warn);
        Assert.Equal(8, _lines.Count(l => l.Line.Contains("arrêté (code 0)")));
    }

    [Fact]
    public void Stubborn_engine_is_killed()
    {
        Assert.True(_host.Start(Named("tetu")));
        Assert.True(Wait(() => _lines.Any(l => l.Line.Contains("connection request"))), Dump());
        _host.Stop();
        Assert.True(Wait(() => _host.State == ServerState.Stopped), Dump());
        Assert.Contains(_lines, l => l.Line.Contains("terminé de force"));
    }

    [Fact]
    public void Crash_is_reported()
    {
        Assert.True(_host.Start(Named("crash")));
        Assert.True(Wait(() => _lines.Any(l => l.Line.Contains("inattendue (code 3"))), Dump());
        Assert.True(Wait(() => _host.State == ServerState.Stopped), Dump());
    }
}
