using System.Windows;

namespace ZolKaAirPlay.Ui;

/// <summary>Question à deux réponses, dans le style de l'application.</summary>
public partial class GlassDialog : GlassWindow
{
    public GlassDialog(string heading, string message, string confirm)
    {
        InitializeComponent();
        Heading.Text = heading;
        Message.Text = message;
        BtnOk.Content = confirm;
    }

    public static bool Ask(Window owner, string heading, string message, string confirm) =>
        new GlassDialog(heading, message, confirm) { Owner = owner }.ShowDialog() == true;

    private void OnOkClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
