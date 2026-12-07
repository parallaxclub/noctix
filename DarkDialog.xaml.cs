using System.Windows;
using System.Windows.Input;

namespace NoctixApp;

/// <summary>Чёрное окно сообщения или вопроса (вместо белого MessageBox).</summary>
public partial class DarkDialog : Window
{
    private DarkDialog(string title, string message, string ok, string cancel)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        OkButton.Content = ok;

        if (string.IsNullOrEmpty(cancel)) CancelButton.Visibility = Visibility.Collapsed;
        else CancelButton.Content = cancel;

        SourceInitialized += (_, _) => WindowEffects.Apply(this);
        MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch { } };
    }

    /// <returns>true, если нажали главную кнопку.</returns>
    public static bool Ask(Window owner, string title, string message, string ok = "OK", string cancel = null)
    {
        var dialog = new DarkDialog(title, message, ok, cancel) { Owner = owner };
        return dialog.ShowDialog() == true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
