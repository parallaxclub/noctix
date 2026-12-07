using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NoctixApp;

/// <summary>Чёрное меню значка в трее (обычное меню Windows не покрасить).</summary>
public partial class TrayMenuWindow : Window
{
    private readonly MainWindow _main;
    private bool _closing;

    public TrayMenuWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;

        SourceInitialized += (_, _) => WindowEffects.Apply(this);
        Deactivated += (_, _) => CloseOnce();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseOnce(); };
    }

    // Деактивация срабатывает и при самом закрытии — второй Close() не нужен.
    private void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    /// <summary>Показывает меню у курсора: над панелью задач, не выходя за край экрана.</summary>
    public void ShowAtCursor()
    {
        var cursor = System.Windows.Forms.Control.MousePosition;      // пиксели экрана
        Show();
        UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);

        var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        int x = cursor.X - w / 2;
        int y = cursor.Y > area.Top + area.Height / 2 ? cursor.Y - h - 8 : cursor.Y + 8;
        x = Math.Max(area.Left, Math.Min(x, area.Right - w));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - h));

        WindowEffects.MoveTopmost(this, x, y, w, h);
        Activate();
        WindowEffects.Foreground(this);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _main.ShowFromTray();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _main.TrayPlayPause();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _main.TrayNext();
    }

    private void Prev_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _main.TrayPrev();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _main.ExitApp();
    }
}
