using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace ZolKaAirPlay.Ui;

/// <summary>Dernières lignes du journal, gardées même quand la fenêtre du journal est fermée.</summary>
public sealed class LogBuffer
{
    private const int MaxLines = 4000;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;

    public sealed record Line(LogLevel Level, string Text);

    public ObservableCollection<Line> Lines { get; } = new();

    public LogBuffer(Logger log) => log.LineLogged += (level, text) => _ui.BeginInvoke(() =>
    {
        if (Lines.Count >= MaxLines) Lines.RemoveAt(0);
        Lines.Add(new Line(level, text));
    });

    public void CopyToClipboard()
    {
        if (Lines.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, Lines.Select(l => l.Text))); }
        catch (COMException) { /* presse-papiers occupé par une autre application */ }
    }
}
