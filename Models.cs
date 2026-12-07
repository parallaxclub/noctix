using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace NoctixApp;

/// <summary>Название, версия, автор — меняются в одном месте.</summary>
public static class AppInfo
{
    public const string Name = "NOCTIX";
    public const string Developer = "Dizmoralkin";
    public const string Brand = "PARALLAX CLUB";

    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "0.2.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}

public enum ItemKind { Site, Game }

public class HubItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public ItemKind Kind { get; set; } = ItemKind.Site;

    /// <summary>Адрес сайта, либо для игры: путь к .exe/.lnk или ссылка вроде steam://rungameid/730.</summary>
    public string Target { get; set; } = "";

    /// <summary>Иконка-глиф (Segoe Fluent Icons). Пусто = монограмма из названия.</summary>
    public string Glyph { get; set; }

    /// <summary>Громкость этого сайта/игры в микшере, 0–100.</summary>
    public int Volume { get; set; } = 100;
}

public class AppConfig
{
    public List<HubItem> Items { get; set; } = new();
    public string LastActiveId { get; set; }

    /// <summary>Общая громкость плеера, 0–100.</summary>
    public int MasterVolume { get; set; } = 100;

    /// <summary>Крестик прячет окно в трей вместо выхода.</summary>
    public bool MinimizeToTray { get; set; } = true;

    public bool TrayHintShown { get; set; }

    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }

    public static AppConfig CreateDefault() => new()
    {
        Items =
        {
            new HubItem { Name = "YouTube Music", Kind = ItemKind.Site, Target = "https://music.youtube.com", Glyph = "" },
            new HubItem { Name = "Discord", Kind = ItemKind.Site, Target = "https://discord.com/app", Glyph = "" },
        }
    };
}

public class ConfigStore
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NOCTIX");

    public static string FilePath => Path.Combine(Folder, "config.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Options);
                if (cfg?.Items != null) return cfg;
            }
        }
        catch (Exception ex) { ErrorLog.Write("Чтение config.json", ex); }
        return AppConfig.CreateDefault();
    }

    public void Save(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(cfg, Options));
        }
        catch (Exception ex) { ErrorLog.Write("Запись config.json", ex); }
    }

    /// <summary>Сохраняет резервную копию: сайты, игры, громкости — без позиции окна.</summary>
    public static void Export(AppConfig cfg, string path)
    {
        var copy = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg, Options), Options);
        copy.Left = null;
        copy.Top = null;
        copy.Width = null;
        copy.Height = null;
        copy.Maximized = false;
        copy.TrayHintShown = false;
        File.WriteAllText(path, JsonSerializer.Serialize(copy, Options));
    }

    /// <summary>Читает резервную копию из файла или из папки с config.json. Бросает InvalidDataException с понятным текстом.</summary>
    public static AppConfig Import(string path, out int skipped)
    {
        skipped = 0;
        string file = path;

        if (Directory.Exists(path))
        {
            file = Path.Combine(path, "config.json");
            if (!File.Exists(file))
                file = Directory.EnumerateFiles(path, "*.json").FirstOrDefault();
            if (file == null)
                throw new InvalidDataException("В этой папке нет файла настроек (config.json).");
        }

        if (!File.Exists(file)) throw new InvalidDataException("Файл не найден.");
        if (new FileInfo(file).Length > 5_000_000) throw new InvalidDataException("Файл слишком большой для настроек NOCTIX.");

        AppConfig cfg;
        try { cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(file), Options); }
        catch (JsonException) { throw new InvalidDataException("Это не файл настроек NOCTIX."); }
        if (cfg?.Items == null) throw new InvalidDataException("Это не файл настроек NOCTIX.");

        var seen = new HashSet<string>();
        var clean = new List<HubItem>();
        foreach (var it in cfg.Items)
        {
            if (it == null || string.IsNullOrWhiteSpace(it.Target)) { skipped++; continue; }
            it.Target = it.Target.Trim();

            if (it.Kind == ItemKind.Site)
            {
                string url = it.Target.Contains("://") ? it.Target : "https://" + it.Target;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    skipped++;
                    continue;
                }
                it.Target = url;
                if (string.IsNullOrWhiteSpace(it.Name)) it.Name = uri.Host;
            }
            else if (string.IsNullOrWhiteSpace(it.Name))
            {
                it.Name = "Игра";
            }

            if (string.IsNullOrWhiteSpace(it.Id) || seen.Contains(it.Id)) it.Id = Guid.NewGuid().ToString("N");
            seen.Add(it.Id);

            it.Volume = Math.Clamp(it.Volume, 0, 100);
            if (it.Glyph != null && it.Glyph.Length > 4) it.Glyph = null;
            clean.Add(it);
        }

        cfg.Items = clean;
        cfg.MasterVolume = Math.Clamp(cfg.MasterVolume, 0, 100);
        if (cfg.LastActiveId != null && !clean.Any(i => i.Id == cfg.LastActiveId)) cfg.LastActiveId = null;
        return cfg;
    }
}

/// <summary>Файл ошибок: %AppData%\NOCTIX\error.log</summary>
public static class ErrorLog
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(ConfigStore.Folder, "error.log");

    public static void Write(string context, Exception ex = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                string text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}";
                if (ex != null) text += "\n" + ex;
                File.AppendAllText(FilePath, text + "\n\n");
            }
        }
        catch { }
    }
}

/// <summary>Запуск вместе с Windows (в трей).</summary>
public static class Autostart
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NOCTIX";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) != null;
        }
        catch { return false; }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (key == null) return;
            if (enabled) key.SetValue(ValueName, "\"" + Environment.ProcessPath + "\" --tray");
            else key.DeleteValue(ValueName, false);
        }
        catch (Exception ex) { ErrorLog.Write("Автозапуск", ex); }
    }
}
