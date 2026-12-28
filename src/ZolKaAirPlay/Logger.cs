namespace ZolKaAirPlay;

public enum LogLevel { Info, Ok, Warn, Error, Engine }

/// <summary>
/// Journal thread-safe : fichier logs\launcher.log (sur la clé, rotation à 5 Mo) + événement pour l'UI.
/// </summary>
public sealed class Logger
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private readonly object _lock = new();
    private readonly string? _file;

    public event Action<LogLevel, string>? LineLogged;

    public Logger(string? logsDir)
    {
        if (logsDir == null) return;
        try
        {
            Directory.CreateDirectory(logsDir);
            _file = Path.Combine(logsDir, "launcher.log");
            var fi = new FileInfo(_file);
            if (fi.Exists && fi.Length > MaxBytes)
                File.Move(_file, Path.Combine(logsDir, "launcher.old.log"), overwrite: true);
        }
        catch { _file = null; }
    }

    public void Info(string m) => Write(LogLevel.Info, m);
    public void Ok(string m) => Write(LogLevel.Ok, m);
    public void Warn(string m) => Write(LogLevel.Warn, m);
    public void Error(string m) => Write(LogLevel.Error, m);
    public void Engine(string m) => Write(LogLevel.Engine, m);

    public void Write(LogLevel level, string message)
    {
        var tag = level switch
        {
            LogLevel.Ok => "OK  ",
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERR ",
            LogLevel.Engine => "uxp ",
            _ => "INFO",
        };
        var now = DateTime.Now;
        var line = $"[{tag}] {message}";
        lock (_lock)
        {
            if (_file != null)
            {
                try { File.AppendAllText(_file, $"{now:yyyy-MM-dd HH:mm:ss} {line}" + Environment.NewLine); }
                catch { /* clé retirée / lecture seule : on continue sans fichier */ }
            }
        }
        LineLogged?.Invoke(level, $"{now:HH:mm:ss} {line}");
    }
}
