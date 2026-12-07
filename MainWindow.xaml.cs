using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NoctixApp;

public partial class MainWindow : Window
{
    private readonly ConfigStore _store = new();
    private readonly AppConfig _config;
    private CoreWebView2Environment _env;

    private readonly Dictionary<string, WebView2> _views = new();
    private readonly Dictionary<string, Button> _siteButtons = new();
    private readonly Dictionary<string, string> _gainScripts = new();
    private readonly HashSet<string> _gainDirty = new();
    private HubItem _active;
    private WebView2 _musicView;               // the tab that played sound most recently

    private bool _ready;                       // XAML finished loading, events may run
    private bool _initStarted;
    private bool _startHidden;
    private bool _exiting;
    private bool _muted;
    private WindowState _lastState = WindowState.Normal;

    // fullscreen video
    private bool _isFullscreen;
    private WebView2 _fsView;
    private WindowState _preFsState;
    private Rect _preFsBounds;

    // tray
    private System.Windows.Forms.NotifyIcon _tray;

    // player title line
    private string _trackTitle = "";
    private string _statusMsg = "";
    private string _marqueeText;

    private readonly DispatcherTimer _statusTimer = new();
    private readonly DispatcherTimer _mixerTimer = new();
    private readonly DispatcherTimer _saveTimer = new();
    private readonly DispatcherTimer _gainTimer = new();
    private readonly DispatcherTimer _gameTimer = new();

    public AppConfig Config => _config;
    public void SaveConfig() => _store.Save(_config);

    public MainWindow()
    {
        InitializeComponent();
        _config = _store.Load();
        RestoreWindowPlacement();
        _lastState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;

        if (App.StartHidden)
        {
            // Автозапуск: окно мелькает свёрнутым без значка на панели и сразу прячется в трей.
            _startHidden = true;
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
        }

        MasterSlider.Value = _config.MasterVolume;
        UpdateVolIcon();
        InitTray();
        InitTimers();
        RefreshTitleLine();

        // При выключении Windows не мешаем закрытию (иначе «в трей» заблокирует завершение системы).
        Application.Current.SessionEnding += (_, _) => _exiting = true;

        SourceInitialized += (_, _) => WindowEffects.Apply(this);
        StateChanged += OnStateChanged;
        Deactivated += (_, _) => { if (!MixerBorder.IsMouseOver) CloseMixer(); };
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += async (_, _) =>
        {
            if (_startHidden)
            {
                _startHidden = false;
                Hide();
                ShowInTaskbar = true;
                return;                         // WebView2 поднимем, когда окно впервые покажут
            }
            await InitAsync();
        };

        UpdateMaximizeState();
        _ready = true;
    }

    // ===================================================================== startup

    private async Task InitAsync()
    {
        if (_initStarted) return;
        _initStarted = true;

        RebuildSidebar();

        try
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NOCTIX", "WebData");
            Directory.CreateDirectory(dataDir);
            // One shared profile for all tabs: logins (Google, Discord) are kept between launches.
            _env = await CoreWebView2Environment.CreateAsync(null, dataDir);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Запуск WebView2", ex);
            ShowEmpty("Нет WebView2", "Установи Microsoft Edge WebView2 Runtime и перезапусти NOCTIX.");
            return;
        }

        var start = _config.Items.FirstOrDefault(i => i.Kind == ItemKind.Site && i.Id == _config.LastActiveId)
                    ?? _config.Items.FirstOrDefault(i => i.Kind == ItemKind.Site);

        if (start != null) await ActivateAsync(start);
        else ShowEmpty("NOCTIX", "Нажми «+» слева, чтобы добавить сайт или игру.");
    }

    private void InitTimers()
    {
        _statusTimer.Interval = TimeSpan.FromSeconds(3);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            _statusMsg = "";
            RefreshTitleLine();
        };

        _mixerTimer.Interval = TimeSpan.FromMilliseconds(350);
        _mixerTimer.Tick += (_, _) =>
        {
            if (!MixerPopup.IsOpen) { _mixerTimer.Stop(); return; }
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;      // ползунок тянут
            if (MixerButton.IsMouseOver || MixerBorder.IsMouseOver) return;
            CloseMixer();
        };

        _saveTimer.Interval = TimeSpan.FromMilliseconds(600);
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _store.Save(_config);
        };

        _gainTimer.Interval = TimeSpan.FromMilliseconds(500);
        _gainTimer.Tick += async (_, _) =>
        {
            _gainTimer.Stop();
            await FlushGainScriptsAsync();
        };

        // Игры создают звуковую сессию не сразу — периодически подтягиваем сохранённую громкость.
        _gameTimer.Interval = TimeSpan.FromSeconds(6);
        _gameTimer.Tick += (_, _) =>
        {
            foreach (var item in _config.Items.Where(IsExeGame).Where(i => i.Volume < 100))
                GameAudio.TrySetVolume(item.Target, item.Volume / 100f);
        };
        _gameTimer.Start();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ===================================================================== tray

    private void InitTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = AppInfo.Name,
            Icon = LoadTrayIcon(),
            Visible = true
        };

        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowFromTray();
            else if (e.Button == System.Windows.Forms.MouseButtons.Right) ShowTrayMenu();
        };
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/noctix.ico"));
            using var stream = info.Stream;
            return new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Иконка трея", ex);
            return System.Drawing.SystemIcons.Application;
        }
    }

    private void ShowTrayMenu()
    {
        try { new TrayMenuWindow(this).ShowAtCursor(); }
        catch (Exception ex) { ErrorLog.Write("Меню трея", ex); }
    }

    /// <summary>Показать окно из трея (или поднять, если оно уже открыто).</summary>
    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = _lastState;
        Activate();
        if (!_isFullscreen)
        {
            Topmost = true;      // чтобы окно точно оказалось поверх остальных
            Topmost = false;
        }
        Focus();
        if (!_initStarted) _ = InitAsync();
    }

    private void HideToTray()
    {
        CloseMixer();
        if (_isFullscreen)
        {
            try { _fsView?.CoreWebView2?.ExecuteScriptAsync("document.exitFullscreen && document.exitFullscreen()"); } catch { }
            ExitFullscreen();
        }

        SaveWindowPlacement();
        Hide();

        if (!_config.TrayHintShown)
        {
            _config.TrayHintShown = true;
            _store.Save(_config);
            try
            {
                _tray.ShowBalloonTip(3000, AppInfo.Name,
                    "Работаю в трее, музыка продолжает играть. Правая кнопка по значку — меню.",
                    System.Windows.Forms.ToolTipIcon.None);
            }
            catch { }
        }
    }

    /// <summary>Настоящий выход (из меню трея).</summary>
    public void ExitApp()
    {
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _config.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _exiting = true;
        SaveWindowPlacement();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch { }

        foreach (var v in _views.Values)
        {
            try { v.Dispose(); } catch { }
        }

        base.OnClosed(e);
        Application.Current.Shutdown();
    }

    // ===================================================================== sidebar

    private void RebuildSidebar()
    {
        SitesPanel.Children.Clear();
        GamesPanel.Children.Clear();
        _siteButtons.Clear();

        foreach (var item in _config.Items)
        {
            var btn = MakeSideButton(item);
            if (item.Kind == ItemKind.Site)
            {
                SitesPanel.Children.Add(btn);
                _siteButtons[item.Id] = btn;
            }
            else
            {
                GamesPanel.Children.Add(btn);
            }
        }

        bool hasSites = SitesPanel.Children.Count > 0;
        bool hasGames = GamesPanel.Children.Count > 0;
        GamesDivider.Visibility = hasSites && hasGames ? Visibility.Visible : Visibility.Collapsed;

        MarkActiveButton();
    }

    private TextBlock MakeLabel(HubItem item, double glyphSize, double monoSize)
    {
        var label = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };

        if (!string.IsNullOrEmpty(item.Glyph))
        {
            label.Text = item.Glyph;
            label.FontFamily = (FontFamily)FindResource("IconFont");
            label.FontSize = glyphSize;
        }
        else
        {
            label.Text = Monogram(item.Name);
            label.FontSize = monoSize;
            label.FontWeight = FontWeights.Bold;
        }
        return label;
    }

    private Button MakeSideButton(HubItem item)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("SideButton"),
            Content = MakeLabel(item, 17, item.Kind == ItemKind.Game ? 12 : 14),
            ToolTip = item.Kind == ItemKind.Game ? $"{item.Name} — запустить" : item.Name
        };
        ToolTipService.SetPlacement(btn, PlacementMode.Right);
        ToolTipService.SetInitialShowDelay(btn, 250);

        btn.Click += async (_, _) =>
        {
            if (item.Kind == ItemKind.Site) await ActivateAsync(item);
            else LaunchGame(item);
        };
        btn.ContextMenu = BuildMenu(item);
        return btn;
    }

    private ContextMenu BuildMenu(HubItem item)
    {
        var menu = new ContextMenu();

        if (item.Kind == ItemKind.Site)
        {
            menu.Items.Add(MakeMenuItem("Обновить", () => Reload(item)));
            menu.Items.Add(MakeMenuItem("Открыть в браузере", () => OpenExternal(item.Target)));
        }
        else
        {
            menu.Items.Add(MakeMenuItem("Запустить", () => LaunchGame(item)));
        }

        menu.Items.Add(MakeMenuItem("Переместить выше", () => Move(item, -1)));
        menu.Items.Add(MakeMenuItem("Переместить ниже", () => Move(item, +1)));
        menu.Items.Add(MakeMenuItem("Удалить", () => Remove(item)));
        return menu;
    }

    private static MenuItem MakeMenuItem(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    private void MarkActiveButton()
    {
        foreach (var (id, b) in _siteButtons)
            b.Tag = _active != null && id == _active.Id ? "active" : null;
    }

    private static string Monogram(string name)
    {
        var words = (name ?? "").Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        if (words.Length == 1) return words[0].Length >= 2 ? words[0][..2].ToUpper() : words[0].ToUpper();
        return (words[0][..1] + words[1][..1]).ToUpper();
    }

    // ===================================================================== tabs

    private async Task ActivateAsync(HubItem item)
    {
        if (_env == null) return;

        _active = item;
        _config.LastActiveId = item.Id;
        _store.Save(_config);

        bool isNew = false;
        if (!_views.TryGetValue(item.Id, out var view))
        {
            view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
            _views[item.Id] = view;
            ContentHost.Children.Add(view);
            isNew = true;
        }

        // Hidden tabs keep running — music keeps playing while you're in Discord.
        foreach (var (id, v) in _views)
            v.Visibility = id == item.Id ? Visibility.Visible : Visibility.Collapsed;

        EmptyState.Visibility = Visibility.Collapsed;
        NavButtons.Visibility = Visibility.Visible;
        MarkActiveButton();

        if (isNew)
        {
            try
            {
                await view.EnsureCoreWebView2Async(_env);
                await SetupViewAsync(item, view);
                view.CoreWebView2.Navigate(NormalizeUrl(item.Target));
            }
            catch (Exception ex)
            {
                ErrorLog.Write("Открытие сайта " + item.Name, ex);
                ShowStatus("Не удалось открыть " + item.Name);
            }
        }
    }

    private async Task SetupViewAsync(HubItem item, WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        try { core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark; } catch { }
        core.IsMuted = _muted;

        // Links that want a new window: same site -> open here, other sites -> default browser.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (SameSite(item.Target, e.Uri)) core.Navigate(e.Uri);
            else OpenExternal(e.Uri);
        };

        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (core.IsDocumentPlayingAudio) _musicView = view;
            UpdateNowPlaying();
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (view == PickMusicView()) UpdateNowPlaying();
        };

        // Видео на весь экран: прячем интерфейс и растягиваем окно на весь монитор.
        core.ContainsFullScreenElementChanged += (_, _) => OnFullscreenChanged(view);

        core.ProcessFailed += (_, e) =>
        {
            ErrorLog.Write($"WebView2 [{item.Name}]: {e.ProcessFailedKind}, {e.Reason}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                try { core.Reload(); } catch { }
            }
        };

        await RegisterGainScriptAsync(item, view);
    }

    private WebView2 ActiveView =>
        _active != null && _views.TryGetValue(_active.Id, out var v) && v.CoreWebView2 != null ? v : null;

    private void Reload(HubItem item)
    {
        if (_views.TryGetValue(item.Id, out var v) && v.CoreWebView2 != null) v.CoreWebView2.Reload();
    }

    private void DisposeView(string id)
    {
        if (!_views.TryGetValue(id, out var view)) return;
        _views.Remove(id);
        _gainScripts.Remove(id);
        _gainDirty.Remove(id);
        if (_musicView == view) _musicView = null;
        if (_fsView == view) ExitFullscreen();
        ContentHost.Children.Remove(view);
        try { view.Dispose(); } catch { }
    }

    private void Remove(HubItem item)
    {
        _config.Items.Remove(item);
        if (_config.LastActiveId == item.Id) _config.LastActiveId = null;
        _store.Save(_config);

        DisposeView(item.Id);
        UpdateNowPlaying();

        bool wasActive = _active == item;
        if (wasActive) _active = null;
        RebuildSidebar();

        if (wasActive)
        {
            var next = _config.Items.FirstOrDefault(i => i.Kind == ItemKind.Site);
            if (next != null) _ = ActivateAsync(next);
            else
            {
                NavButtons.Visibility = Visibility.Collapsed;
                ShowEmpty("NOCTIX", "Нажми «+» слева, чтобы добавить сайт или игру.");
            }
        }
        ShowStatus($"«{item.Name}» удалён");
    }

    private void Move(HubItem item, int direction)
    {
        var list = _config.Items;
        int i = list.IndexOf(item);
        int j = i + direction;
        // skip over items of the other kind so sites and games reorder within their own group
        while (j >= 0 && j < list.Count && list[j].Kind != item.Kind) j += direction;
        if (i < 0 || j < 0 || j >= list.Count) return;

        (list[i], list[j]) = (list[j], list[i]);
        _store.Save(_config);
        RebuildSidebar();
    }

    private void ShowEmpty(string title, string sub)
    {
        foreach (var v in _views.Values) v.Visibility = Visibility.Collapsed;
        EmptyTitle.Text = title;
        EmptySub.Text = sub;
        EmptyState.Visibility = Visibility.Visible;
    }

    /// <summary>Заменяет весь список сайтов и игр данными из резервной копии (вызывается из настроек).</summary>
    public void ApplyImportedConfig(AppConfig imported)
    {
        CloseMixer();
        if (_isFullscreen) ExitFullscreen();

        foreach (var id in _views.Keys.ToList()) DisposeView(id);
        _views.Clear();
        _gainScripts.Clear();
        _gainDirty.Clear();
        _musicView = null;
        _active = null;

        _config.Items = imported.Items;
        _config.MasterVolume = imported.MasterVolume;
        _config.LastActiveId = imported.LastActiveId;

        MasterSlider.Value = _config.MasterVolume;
        UpdateVolIcon();
        UpdateNowPlaying();
        RebuildSidebar();
        _store.Save(_config);

        var start = _config.Items.FirstOrDefault(i => i.Kind == ItemKind.Site && i.Id == _config.LastActiveId)
                    ?? _config.Items.FirstOrDefault(i => i.Kind == ItemKind.Site);
        if (start != null) _ = ActivateAsync(start);
        else
        {
            NavButtons.Visibility = Visibility.Collapsed;
            ShowEmpty("NOCTIX", "Нажми «+» слева, чтобы добавить сайт или игру.");
        }
    }

    // ===================================================================== fullscreen video

    private void OnFullscreenChanged(WebView2 view)
    {
        var core = view.CoreWebView2;
        if (core == null) return;

        if (core.ContainsFullScreenElement) EnterFullscreen(view);
        else if (view == _fsView) ExitFullscreen();
    }

    private void EnterFullscreen(WebView2 view)
    {
        if (_isFullscreen) return;
        _isFullscreen = true;
        _fsView = view;
        CloseMixer();

        _preFsState = WindowState == WindowState.Minimized ? _lastState : WindowState;
        _preFsBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;

        TopRow.Height = new GridLength(0);
        SideCol.Width = new GridLength(0);
        TopBar.Visibility = Visibility.Collapsed;
        SideBar.Visibility = Visibility.Collapsed;
        SetChrome(false);
        Root.Margin = new Thickness(0);

        WindowState = WindowState.Normal;
        Topmost = true;
        WindowEffects.CoverMonitor(this);      // на весь монитор, поверх панели задач
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        _isFullscreen = false;
        _fsView = null;

        Topmost = false;
        WindowEffects.ClearTopmost(this);

        TopRow.Height = new GridLength(52);
        SideCol.Width = new GridLength(64);
        TopBar.Visibility = Visibility.Visible;
        SideBar.Visibility = Visibility.Visible;
        SetChrome(true);

        WindowState = WindowState.Normal;
        if (!_preFsBounds.IsEmpty)
        {
            Left = _preFsBounds.Left;
            Top = _preFsBounds.Top;
            Width = _preFsBounds.Width;
            Height = _preFsBounds.Height;
        }
        if (_preFsState == WindowState.Maximized) WindowState = WindowState.Maximized;
        UpdateMaximizeState();
    }

    private void SetChrome(bool normal)
    {
        try
        {
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome == null) return;
            chrome.CaptionHeight = normal ? 52 : 0;
            chrome.ResizeBorderThickness = new Thickness(normal ? 6 : 0);
        }
        catch (Exception ex) { ErrorLog.Write("WindowChrome", ex); }
    }

    // ===================================================================== games

    private static bool IsExeGame(HubItem item) =>
        item.Kind == ItemKind.Game
        && !string.IsNullOrWhiteSpace(item.Target)
        && !item.Target.Contains("://")
        && item.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private void LaunchGame(HubItem item)
    {
        try
        {
            var psi = new ProcessStartInfo(item.Target) { UseShellExecute = true };
            if (File.Exists(item.Target))
                psi.WorkingDirectory = Path.GetDirectoryName(item.Target);
            Process.Start(psi);
            ShowStatus($"Запускаю {item.Name}…");
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Запуск игры " + item.Name, ex);
            ShowStatus($"Не удалось запустить {item.Name}");
        }
    }

    // ===================================================================== music controls

    private static bool LooksLikeMusic(HubItem item)
    {
        string t = (item.Target ?? "").ToLowerInvariant();
        return t.Contains("music") || t.Contains("spotify") || t.Contains("youtube")
               || t.Contains("soundcloud") || t.Contains("deezer") || t.Contains("tidal");
    }

    /// <summary>Какая вкладка сейчас «плеер»: музыкальная и играющая, иначе любая играющая, иначе открытая музыкальная.</summary>
    private WebView2 PickMusicView()
    {
        WebView2 firstMusic = null;
        foreach (var item in _config.Items.Where(i => i.Kind == ItemKind.Site && LooksLikeMusic(i)))
        {
            if (!_views.TryGetValue(item.Id, out var v) || v.CoreWebView2 == null) continue;
            if (v.CoreWebView2.IsDocumentPlayingAudio) return v;
            firstMusic ??= v;
        }

        if (_musicView?.CoreWebView2 != null && _musicView.CoreWebView2.IsDocumentPlayingAudio) return _musicView;
        return firstMusic ?? _musicView;
    }

    private async Task MediaAction(string action)
    {
        var view = PickMusicView() ?? ActiveView;
        if (view?.CoreWebView2 == null)
        {
            ShowStatus("Сначала открой YouTube Music");
            return;
        }

        // YouTube Music / YouTube buttons first; any <video>/<audio> on the page as a fallback.
        string script = @"(() => {
  const act = '" + action + @"';
  const sel = {
    toggle: ['ytmusic-player-bar .play-pause-button', '.ytp-play-button'],
    next:   ['ytmusic-player-bar .next-button', '.ytp-next-button'],
    prev:   ['ytmusic-player-bar .previous-button', '.ytp-prev-button']
  }[act] || [];
  for (const s of sel) { const b = document.querySelector(s); if (b) { b.click(); return 'button'; } }
  const m = [...document.querySelectorAll('video,audio')].find(x => x.currentSrc);
  if (!m) return 'none';
  if (act === 'toggle') { m.paused ? m.play() : m.pause(); }
  if (act === 'next') { m.currentTime = Math.min(m.duration || 0, m.currentTime + 10); }
  if (act === 'prev') { m.currentTime = Math.max(0, m.currentTime - 10); }
  return 'media';
})()";

        try
        {
            var result = await view.CoreWebView2.ExecuteScriptAsync(script);
            if (result.Contains("none")) ShowStatus("Сейчас ничего не играет");
        }
        catch (Exception ex) { ErrorLog.Write("Кнопки плеера", ex); }
    }

    // Те же действия для меню в трее
    public void TrayPlayPause() => _ = MediaAction("toggle");
    public void TrayNext() => _ = MediaAction("next");
    public void TrayPrev() => _ = MediaAction("prev");

    private void UpdateNowPlaying()
    {
        var view = PickMusicView();
        var core = view?.CoreWebView2;
        bool playing = core?.IsDocumentPlayingAudio == true;
        PlayIcon.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;

        string title = core?.DocumentTitle ?? "";
        foreach (var suffix in new[] { " - YouTube Music", " - YouTube" })
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                title = title[..^suffix.Length];
        if (title.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase)) title = "";

        _trackTitle = title;
        RefreshTitleLine();

        try
        {
            string tip = string.IsNullOrEmpty(title) ? AppInfo.Name : AppInfo.Name + " — " + title;
            _tray.Text = tip.Length > 60 ? tip[..59] + "…" : tip;      // у значка в трее лимит 63 символа
        }
        catch { }
    }

    // ===================================================================== title line (marquee)

    private void RefreshTitleLine()
    {
        bool hasStatus = !string.IsNullOrEmpty(_statusMsg);
        bool hasTrack = !string.IsNullOrEmpty(_trackTitle);

        string text = hasStatus ? _statusMsg : hasTrack ? _trackTitle : "Ничего не играет";
        var brush = hasStatus ? Brushes.White
                  : hasTrack ? new SolidColorBrush(Color.FromRgb(0xC4, 0xC4, 0xC4))
                  : (Brush)FindResource("Dim");

        NowPlaying.Foreground = brush;
        if (text == _marqueeText) return;           // тот же текст — анимацию не сбрасываем
        _marqueeText = text;
        NowPlaying.Text = text;
        StartMarquee();
    }

    private void StartMarquee()
    {
        NowPlaying.BeginAnimation(Canvas.LeftProperty, null);
        NowPlaying.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double textWidth = NowPlaying.DesiredSize.Width;
        double host = MarqueeHost.Width;
        double pad = 16;                             // под затемнённый край

        if (textWidth <= host - 2 * pad)
        {
            Canvas.SetLeft(NowPlaying, (host - textWidth) / 2);
            return;
        }

        // Строка стоит 2 секунды, уезжает влево целиком и снова заезжает справа.
        const double speed = 45;                     // пикселей в секунду
        double hold = 2.0;
        double tExit = hold + (textWidth + pad) / speed;
        double tEnter = tExit + (host - pad) / speed;

        var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(pad, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(pad, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(hold))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-textWidth, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tExit))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(host, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tExit + 0.001))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(pad, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tEnter + 0.001))));
        NowPlaying.BeginAnimation(Canvas.LeftProperty, anim);
    }

    // ===================================================================== volume

    private double Gain(HubItem item) =>
        Math.Clamp(_config.MasterVolume / 100.0, 0, 1) * Math.Clamp(item.Volume / 100.0, 0, 1);

    private void UpdateVolIcon()
    {
        int v = _config.MasterVolume;
        string glyph = (_muted || v == 0) ? ""
                     : v < 34 ? ""
                     : v < 67 ? ""
                     : "";
        VolIcon.Text = glyph;
        MasterSlider.Opacity = _muted ? 0.45 : 1.0;
    }

    private void SetMuted(bool muted)
    {
        _muted = muted;
        foreach (var v in _views.Values)
        {
            if (v.CoreWebView2 != null) v.CoreWebView2.IsMuted = muted;
        }
        UpdateVolIcon();
    }

    private void VolButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_muted && _config.MasterVolume == 0) { MasterSlider.Value = 50; return; }
        SetMuted(!_muted);
    }

    private void MasterSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _config.MasterVolume = (int)Math.Round(e.NewValue);
        if (_muted && _config.MasterVolume > 0) SetMuted(false);     // потянули ползунок — звук включается
        UpdateVolIcon();

        foreach (var item in _config.Items.Where(i => i.Kind == ItemKind.Site))
            PushGain(item);
        ScheduleSave();
    }

    private void MasterSlider_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        MasterSlider.Value = Math.Clamp(MasterSlider.Value + (e.Delta > 0 ? 5 : -5), 0, 100);
        e.Handled = true;
    }

    /// <summary>
    /// Громкость сайта = общая × своя. Применяется скриптом внутри страницы (медиа-элементы и Web Audio),
    /// поэтому не трогает громкость других приложений на WebView2.
    /// </summary>
    private const string GainScriptTemplate = """
        (function () {
          try {
            if (window.__noctix) { return; }
            var st = { gain: __GAIN__ };
            var own = new WeakMap();
            var seen = new WeakSet();
            var captured = new WeakSet();
            var refs = [];
            var ctxs = [];
            var desc = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'volume');
            if (!desc || !desc.get || !desc.set) { return; }

            function clamp(v) { v = Number(v); if (!(v >= 0)) { v = 0; } return v > 1 ? 1 : v; }

            function track(m) {
              if (!seen.has(m)) { seen.add(m); refs.push(new WeakRef(m)); }
            }

            function applyEl(m) {
              try {
                track(m);
                if (captured.has(m)) { return; }
                if (!own.has(m)) { own.set(m, desc.get.call(m)); }
                var v = clamp(own.get(m) * st.gain);
                if (desc.get.call(m) !== v) { desc.set.call(m, v); }
              } catch (e) {}
            }

            Object.defineProperty(HTMLMediaElement.prototype, 'volume', {
              configurable: true,
              enumerable: desc.enumerable,
              get: function () { return own.has(this) ? own.get(this) : desc.get.call(this); },
              set: function (v) {
                if (!(v >= 0 && v <= 1)) { desc.set.call(this, v); return; }
                own.set(this, v);
                track(this);
                desc.set.call(this, captured.has(this) ? v : clamp(v * st.gain));
              }
            });

            var origPlay = HTMLMediaElement.prototype.play;
            HTMLMediaElement.prototype.play = function () {
              applyEl(this);
              return origPlay.apply(this, arguments);
            };

            var AC = window.AudioContext || window.webkitAudioContext;
            if (AC && window.AudioNode && window.AudioDestinationNode) {
              var oc = AudioNode.prototype.connect;
              var od = AudioNode.prototype.disconnect;

              var gainFor = function (ctx) {
                if (!ctx.__nxG) {
                  var g = ctx.createGain();
                  g.gain.value = st.gain;
                  oc.call(g, ctx.destination);
                  ctx.__nxG = g;
                  ctxs.push(new WeakRef(ctx));
                }
                return ctx.__nxG;
              };

              var isLive = function (dest, src) {
                return dest instanceof AudioDestinationNode && src.context === dest.context &&
                       !(window.OfflineAudioContext && dest.context instanceof OfflineAudioContext);
              };

              AudioNode.prototype.connect = function (dest) {
                try {
                  if (isLive(dest, this)) {
                    var args = Array.prototype.slice.call(arguments);
                    args[0] = gainFor(dest.context);
                    oc.apply(this, args);
                    return dest;
                  }
                } catch (e) {}
                return oc.apply(this, arguments);
              };

              AudioNode.prototype.disconnect = function (dest) {
                try {
                  if (dest instanceof AudioDestinationNode && dest.context.__nxG) {
                    var args = Array.prototype.slice.call(arguments);
                    args[0] = dest.context.__nxG;
                    return od.apply(this, args);
                  }
                } catch (e) {}
                return od.apply(this, arguments);
              };

              if (AC.prototype.createMediaElementSource) {
                var ocm = AC.prototype.createMediaElementSource;
                AC.prototype.createMediaElementSource = function (el) {
                  try { captured.add(el); if (own.has(el)) { desc.set.call(el, own.get(el)); } } catch (e) {}
                  return ocm.apply(this, arguments);
                };
              }
            }

            st.set = function (g) {
              st.gain = Math.max(0, Math.min(1, Number(g) || 0));
              var i, m, c;
              for (i = refs.length - 1; i >= 0; i--) {
                m = refs[i].deref();
                if (m) { applyEl(m); } else { refs.splice(i, 1); }
              }
              var all = document.querySelectorAll('video,audio');
              for (i = 0; i < all.length; i++) { applyEl(all[i]); }
              for (i = ctxs.length - 1; i >= 0; i--) {
                c = ctxs[i].deref();
                if (!c) { ctxs.splice(i, 1); continue; }
                try { c.__nxG.gain.setTargetAtTime(st.gain, c.currentTime, 0.015); }
                catch (e) { try { c.__nxG.gain.value = st.gain; } catch (e2) {} }
              }
            };

            window.__noctix = st;
            st.set(st.gain);
          } catch (e) {}
        })();
        """;

    private static string BuildGainScript(double gain) =>
        GainScriptTemplate.Replace("__GAIN__", gain.ToString("0.####", CultureInfo.InvariantCulture));

    private async Task RegisterGainScriptAsync(HubItem item, WebView2 view)
    {
        var core = view.CoreWebView2;
        if (core == null) return;

        try
        {
            if (_gainScripts.TryGetValue(item.Id, out var oldId))
            {
                try { core.RemoveScriptToExecuteOnDocumentCreated(oldId); } catch { }
            }
            _gainScripts[item.Id] = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildGainScript(Gain(item)));
        }
        catch (Exception ex) { ErrorLog.Write("Скрипт громкости " + item.Name, ex); }
    }

    /// <summary>Применяет громкость к открытой странице сразу, а скрипт для новых страниц обновит чуть позже.</summary>
    private void PushGain(HubItem item)
    {
        if (!_views.TryGetValue(item.Id, out var view) || view.CoreWebView2 == null) return;

        string g = Gain(item).ToString("0.####", CultureInfo.InvariantCulture);
        try { _ = view.CoreWebView2.ExecuteScriptAsync("window.__noctix && window.__noctix.set(" + g + ")"); }
        catch { }

        _gainDirty.Add(item.Id);
        _gainTimer.Stop();
        _gainTimer.Start();
    }

    private async Task FlushGainScriptsAsync()
    {
        var ids = _gainDirty.ToList();
        _gainDirty.Clear();
        foreach (var id in ids)
        {
            var item = _config.Items.FirstOrDefault(i => i.Id == id);
            if (item != null && _views.TryGetValue(id, out var view))
                await RegisterGainScriptAsync(item, view);
        }
    }

    // ===================================================================== mixer

    private void MixerButton_MouseEnter(object sender, MouseEventArgs e) => OpenMixer();

    private void MixerButton_Click(object sender, RoutedEventArgs e) => OpenMixer();

    private void OpenMixer()
    {
        if (MixerPopup.IsOpen || _isFullscreen) return;

        BuildMixerRows();
        MixerPopup.PlacementTarget = MixerButton;
        MixerPopup.HorizontalOffset = MixerButton.ActualWidth - MixerBorder.Width;   // правый край — под стрелкой
        MixerPopup.IsOpen = true;
        _mixerTimer.Start();
    }

    private void CloseMixer()
    {
        if (!MixerPopup.IsOpen) return;
        MixerPopup.IsOpen = false;
        _mixerTimer.Stop();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && MixerPopup.IsOpen)
        {
            CloseMixer();
            e.Handled = true;
        }
    }

    private void BuildMixerRows()
    {
        MixerRows.Children.Clear();
        foreach (var item in _config.Items.Where(i => i.Kind == ItemKind.Site || IsExeGame(i)))
            MixerRows.Children.Add(MakeMixerRow(item));

        MixerEmpty.Visibility = MixerRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement MakeMixerRow(HubItem item)
    {
        var grid = new Grid { Height = 30, Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

        var icon = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = MakeLabel(item, 12, 10)
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var name = new TextBlock
        {
            Text = item.Name,
            FontSize = 12.5,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0),
            ToolTip = item.Kind == ItemKind.Game ? item.Name + " (приложение)" : item.Name
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var percent = new TextBlock
        {
            Text = item.Volume + "%",
            FontSize = 12,
            Foreground = (Brush)FindResource("Muted"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(percent, 3);

        var slider = new Slider
        {
            Style = (Style)FindResource("VolSlider"),
            Value = item.Volume,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.ValueChanged += (_, e) =>
        {
            item.Volume = (int)Math.Round(e.NewValue);
            percent.Text = item.Volume + "%";
            if (item.Kind == ItemKind.Site) PushGain(item);
            else GameAudio.TrySetVolume(item.Target, item.Volume / 100f);
            ScheduleSave();
        };
        Grid.SetColumn(slider, 2);
        grid.Children.Add(slider);
        grid.Children.Add(percent);

        return grid;
    }

    // ===================================================================== add / settings dialogs

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddItemWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result == null) return;

        _config.Items.Add(dlg.Result);
        _store.Save(_config);
        RebuildSidebar();

        if (dlg.Result.Kind == ItemKind.Site) await ActivateAsync(dlg.Result);
        else ShowStatus($"«{dlg.Result.Name}» добавлена в игры");
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        CloseMixer();
        new SettingsWindow(this) { Owner = this }.ShowDialog();
    }

    // ===================================================================== top bar handlers

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var core = ActiveView?.CoreWebView2;
        if (core != null && core.CanGoBack) core.GoBack();
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => ActiveView?.CoreWebView2?.Reload();

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (_active != null) ActiveView?.CoreWebView2?.Navigate(NormalizeUrl(_active.Target));
    }

    private async void Prev_Click(object sender, RoutedEventArgs e) => await MediaAction("prev");
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await MediaAction("toggle");
    private async void Next_Click(object sender, RoutedEventArgs e) => await MediaAction("next");

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged(object sender, EventArgs e)
    {
        if (!_isFullscreen && WindowState != WindowState.Minimized) _lastState = WindowState;
        UpdateMaximizeState();
    }

    private void UpdateMaximizeState()
    {
        if (_isFullscreen)
        {
            Root.Margin = new Thickness(0);
            return;
        }

        bool max = WindowState == WindowState.Maximized;
        // A borderless maximized window hangs over the screen edges; pad it back in.
        var t = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = max ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : new Thickness(0);
        MaxButton.Content = max ? "" : "";
    }

    // ===================================================================== helpers

    /// <summary>Короткое сообщение: показывается в строке плеера и через 3 секунды возвращается название трека.</summary>
    private void ShowStatus(string text)
    {
        _statusMsg = text;
        RefreshTitleLine();
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private static string NormalizeUrl(string url)
    {
        url = (url ?? "").Trim();
        if (!url.Contains("://")) url = "https://" + url;
        return url;
    }

    private static bool SameSite(string a, string b)
    {
        if (!Uri.TryCreate(NormalizeUrl(a), UriKind.Absolute, out var ua) ||
            !Uri.TryCreate(b, UriKind.Absolute, out var ub)) return false;
        return BaseDomain(ua.Host) == BaseDomain(ub.Host);
    }

    private static string BaseDomain(string host)
    {
        var parts = host.ToLowerInvariant().Split('.');
        return parts.Length <= 2 ? host.ToLowerInvariant() : parts[^2] + "." + parts[^1];
    }

    private void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(NormalizeUrl(url)) { UseShellExecute = true }); }
        catch { ShowStatus("Не удалось открыть ссылку"); }
    }

    private void RestoreWindowPlacement()
    {
        if (_config.Width is > 300.0 && _config.Height is > 200.0 && _config.Left.HasValue && _config.Top.HasValue)
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                  SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var wanted = new Rect(_config.Left.Value, _config.Top.Value, _config.Width.Value, _config.Height.Value);
            if (screen.IntersectsWith(wanted))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = wanted.Left; Top = wanted.Top; Width = wanted.Width; Height = wanted.Height;
            }
        }
        if (_config.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement()
    {
        Rect r;
        bool max;
        if (_isFullscreen)
        {
            r = _preFsBounds;
            max = _preFsState == WindowState.Maximized;
        }
        else
        {
            r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            max = WindowState == WindowState.Maximized
                  || (WindowState == WindowState.Minimized && _lastState == WindowState.Maximized);
        }

        if (!r.IsEmpty)
        {
            _config.Left = r.Left; _config.Top = r.Top; _config.Width = r.Width; _config.Height = r.Height;
        }
        _config.Maximized = max;
        _store.Save(_config);
    }
}
