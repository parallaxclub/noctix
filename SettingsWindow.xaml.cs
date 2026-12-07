using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace NoctixApp;

public partial class SettingsWindow : Window
{
    private readonly MainWindow _main;

    public SettingsWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;

        SourceInitialized += (_, _) => WindowEffects.Apply(this);

        TrayToggle.IsChecked = _main.Config.MinimizeToTray;
        AutostartToggle.IsChecked = Autostart.IsEnabled();
        DataPathText.Text = "Папка данных: " + ConfigStore.Folder;

        AppNameText.Text = AppInfo.Name;
        VersionText.Text = "Версия " + AppInfo.Version;
        VersionValue.Text = AppInfo.Version;
        DeveloperValue.Text = AppInfo.Developer;
        BrandValue.Text = AppInfo.Brand;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ===================================================================== общие

    private void TrayToggle_Click(object sender, RoutedEventArgs e)
    {
        _main.Config.MinimizeToTray = TrayToggle.IsChecked == true;
        _main.SaveConfig();
    }

    private void AutostartToggle_Click(object sender, RoutedEventArgs e)
    {
        Autostart.Set(AutostartToggle.IsChecked == true);
        AutostartToggle.IsChecked = Autostart.IsEnabled();   // показываем, что реально записалось
    }

    // ===================================================================== резервная копия

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить настройки NOCTIX",
            FileName = $"NOCTIX-backup-{DateTime.Now:yyyy-MM-dd}.json",
            Filter = "Резервная копия NOCTIX (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ConfigStore.Export(_main.Config, dialog.FileName);
            SetStatus("Сохранено: " + dialog.FileName, ok: true);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Экспорт настроек", ex);
            SetStatus("Не получилось сохранить: " + ex.Message, ok: false);
        }
    }

    private void ImportFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбери файл с настройками NOCTIX",
            Filter = "Резервная копия NOCTIX (*.json)|*.json|Все файлы (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true) DoImport(dialog.FileName);
    }

    private void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выбери папку с настройками (где лежит config.json)" };
        if (dialog.ShowDialog(this) == true) DoImport(dialog.FolderName);
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.Folder);
            OpenInShell(ConfigStore.Folder);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Открытие папки данных", ex);
            SetStatus("Не получилось открыть папку.", ok: false);
        }
    }

    private void DoImport(string path)
    {
        AppConfig imported;
        int skipped;
        try
        {
            imported = ConfigStore.Import(path, out skipped);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Импорт настроек", ex);
            SetStatus(ex is InvalidDataException ? ex.Message : "Не получилось прочитать: " + ex.Message, ok: false);
            return;
        }

        string message =
            $"Заменить текущие сайты и игры ({_main.Config.Items.Count}) на данные из копии ({imported.Items.Count})?\n\n" +
            "Текущий список будет перезаписан. Если не уверен, сначала нажми «Экспорт» и сохрани его.";
        if (!DarkDialog.Ask(this, "ИМПОРТ НАСТРОЕК", message, "Импортировать", "Отмена")) return;

        _main.ApplyImportedConfig(imported);
        string done = $"Импортировано: {imported.Items.Count}";
        if (skipped > 0) done += $" (пропущено повреждённых: {skipped})";
        SetStatus(done, ok: true);
    }

    private void SetStatus(string text, bool ok)
    {
        BackupStatus.Text = text;
        BackupStatus.Foreground = ok ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
        BackupStatus.Visibility = Visibility.Visible;
    }

    // ===================================================================== перетаскивание файла или папки

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        Frame.BorderBrush = files ? Brushes.White : (Brush)FindResource("Dim");
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => Frame.BorderBrush = (Brush)FindResource("Dim");

    private void Window_Drop(object sender, DragEventArgs e)
    {
        Frame.BorderBrush = (Brush)FindResource("Dim");
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            DoImport(paths[0]);
    }

    // ===================================================================== о программе

    private void OpenProgramFolder_Click(object sender, RoutedEventArgs e)
    {
        try { OpenInShell(AppContext.BaseDirectory.TrimEnd('\\', '/')); }
        catch (Exception ex) { ErrorLog.Write("Открытие папки программы", ex); }
    }

    private void OpenErrorLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(ErrorLog.FilePath)) OpenInShell(ErrorLog.FilePath);
            else DarkDialog.Ask(this, "ФАЙЛ ОШИБОК", "Файл ошибок пока не создан: значит, ошибок ещё не было.", "Понятно");
        }
        catch (Exception ex) { ErrorLog.Write("Открытие файла ошибок", ex); }
    }

    private static void OpenInShell(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
