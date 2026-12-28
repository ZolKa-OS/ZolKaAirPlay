using System.Collections.Specialized;
using System.Windows;

namespace ZolKaAirPlay.Ui;

public partial class LogWindow : GlassWindow
{
    private readonly LogBuffer _log;

    public LogWindow(LogBuffer log)
    {
        _log = log;
        InitializeComponent();
        List.ItemsSource = log.Lines;
        log.Lines.CollectionChanged += OnLines;
        Closed += (_, _) => log.Lines.CollectionChanged -= OnLines;
        Loaded += (_, _) => ScrollToEnd();
    }

    private void OnLines(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Suit les nouvelles lignes, sauf si une ligne est sélectionnée pour être lue ou copiée
        if (e.Action == NotifyCollectionChangedAction.Add && List.SelectedItem == null) Dispatcher.BeginInvoke(ScrollToEnd);
    }

    private void ScrollToEnd()
    {
        if (List.Items.Count > 0) List.ScrollIntoView(List.Items[^1]);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => _log.CopyToClipboard();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
