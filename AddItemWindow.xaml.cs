using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace NoctixApp;

public partial class AddItemWindow : Window
{
    public HubItem Result { get; private set; }

    public AddItemWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowEffects.Apply(this);
        Loaded += (_, _) => NameBox.Focus();
    }

    private bool IsGame => GameRadio.IsChecked == true;

    private void Kind_Changed(object sender, RoutedEventArgs e)
    {
        // Fires during InitializeComponent too, before every control exists.
        if (TargetLabel == null || BrowseButton == null || HintText == null) return;

        TargetLabel.Text = IsGame ? "Путь к игре" : "Адрес сайта";
        BrowseButton.Visibility = IsGame ? Visibility.Visible : Visibility.Collapsed;
        HintText.Text = IsGame
            ? "Файл .exe / ярлык, или ссылка Steam, например steam://rungameid/730"
            : "Например: twitch.tv или youtube.com";
        if (ErrorText != null) ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выбери игру",
            Filter = "Игры и ярлыки (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|Все файлы (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        TargetBox.Text = dlg.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        string target = TargetBox.Text.Trim().Trim('"');

        if (target.Length == 0)
        {
            ShowError(IsGame ? "Укажи путь к игре." : "Укажи адрес сайта.");
            return;
        }

        if (!IsGame)
        {
            if (!target.Contains("://")) target = "https://" + target;
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                ShowError("Это не похоже на адрес сайта.");
                return;
            }
            if (name.Length == 0)
            {
                var host = uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
                name = host.Split('.')[0];
                name = name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : host;
            }
        }
        else
        {
            bool isLink = target.Contains("://");
            if (!isLink && !File.Exists(target))
            {
                ShowError("Файл не найден.");
                return;
            }
            if (name.Length == 0)
                name = isLink ? "Игра" : Path.GetFileNameWithoutExtension(target);
        }

        Result = new HubItem
        {
            Name = name,
            Kind = IsGame ? ItemKind.Game : ItemKind.Site,
            Target = target
        };
        DialogResult = true;
    }

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }
}
