using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NoctixApp;

public partial class App : Application
{
    // Только один экземпляр: второй запуск просто показывает окно первого (из трея).
    private static Mutex _mutex;
    private static EventWaitHandle _showEvent;

    /// <summary>Запущено с ключом --tray (автозапуск): окно не показываем, сидим в трее.</summary>
    public static bool StartHidden { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ErrorLog.Write("Необработанная ошибка", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Write("Ошибка фоновой задачи", args.Exception);
            args.SetObserved();
        };

        _mutex = new Mutex(true, @"Local\NOCTIX_SingleInstance_A441D525", out bool isFirst);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NOCTIX_ShowWindow_A441D525");

        if (!isFirst)
        {
            try { _showEvent.Set(); } catch { }
            Shutdown();
            return;
        }

        StartHidden = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        var listener = new Thread(() =>
        {
            while (true)
            {
                _showEvent.WaitOne();
                Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    (Current.MainWindow as NoctixApp.MainWindow)?.ShowFromTray();
                }));
            }
        })
        { IsBackground = true };
        listener.Start();

        base.OnStartup(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Одна кривая страница не должна ронять весь хаб: пишем ошибку в лог.
        ErrorLog.Write("Ошибка интерфейса", e.Exception);
        e.Handled = true;
    }
}
