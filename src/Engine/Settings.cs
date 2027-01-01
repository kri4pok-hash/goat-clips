using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Otkat;

public enum Track { Mix = 0, Game = 1, Discord = 2, Music = 3, Browser = 4, Mic = 5, Other = 6 }

public static class Tracks
{
    public const int Count = 7;
    public static readonly string[] Names = { "Всё вместе", "Игра", "Discord", "Музыка", "Браузер", "Микрофон", "Остальное" };
}

public sealed class Settings
{
    public const int MinReplay = 90, MaxReplay = 360;

    public bool ReplayEnabled { get; set; } = true;
    public int ReplaySeconds { get; set; } = 195;
    public int Fps { get; set; } = 120;
    /// <summary>0 = экономно, 1 = высокое, 2 = максимум</summary>
    public int Quality { get; set; } = 2;
    public string Codec { get; set; } = "h264";
    /// <summary>0 = размер как в игре, без растягивания</summary>
    public int OutWidth { get; set; } = 1920;
    public int OutHeight { get; set; } = 1080;
    /// <summary>Пусто = основной монитор</summary>
    public string Monitor { get; set; } = "";
    public bool MicEnabled { get; set; } = true;
    /// <summary>Пусто = микрофон по умолчанию</summary>
    public string MicId { get; set; } = "";
    public double MicGain { get; set; } = 1.0;
    public string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "NVIDIA");
    public bool Sounds { get; set; } = true;
    /// <summary>Заставка при открытии окна</summary>
    public bool Splash { get; set; } = true;

    public string KeyOverlay { get; set; } = "Alt+Z";
    public string KeyReplay { get; set; } = "PageDown";
    public string KeyRecord { get; set; } = "Home";
    public string KeyMic { get; set; } = "Ctrl+Alt+M";

    public string GameApps { get; set; } = "GTA5, GTA5_Enhanced, GTAIV, GTA6, RAGEMP, ragemp_v, ragemp_game_ui, Majestic, FiveM, altv";
    public string MusicApps { get; set; } = "GOAT Music, Яндекс Музыка, Yandex Music, YandexMusic, Spotify, AIMP, foobar2000, Winamp, MusicBee, Microsoft.Media.Player, VK Музыка, TIDAL, Deezer";
    public string BrowserApps { get; set; } = "chrome, msedge, firefox, opera, opera_gx, browser, brave, vivaldi, zen";
    public string DiscordApps { get; set; } = "Discord, DiscordPTB, DiscordCanary, Vesktop";

    [JsonIgnore] public static string Dir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Otkat");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        Settings s = null;
        try { if (File.Exists(FilePath)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)); }
        catch (Exception e) { Log.Error("settings", e); }
        s ??= new Settings();
        s.ReplaySeconds = Math.Clamp(s.ReplaySeconds, MinReplay, MaxReplay);
        if (s.Fps is not (30 or 60 or 120)) s.Fps = 60;
        s.Quality = Math.Clamp(s.Quality, 0, 2);
        if (s.Codec is not ("h264" or "hevc")) s.Codec = "h264";
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Error("settings save", e); }
    }

    public Settings Clone() => (Settings)MemberwiseClone();

    [JsonIgnore] public int Cq => Quality switch { 0 => 28, 1 => 23, _ => 19 };
    /// <summary>Потолок битрейта, бит/с</summary>
    [JsonIgnore]
    public long MaxRate
    {
        get
        {
            double mbit = Quality switch { 0 => 20, 1 => 45, _ => 75 };
            mbit *= Fps switch { 30 => 0.7, 120 => 1.45, _ => 1 };
            if (OutHeight >= 1440) mbit *= 1.5;
            if (Codec == "hevc") mbit *= 0.75;
            return (long)(mbit * 1_000_000);
        }
    }
}

public static class Log
{
    static readonly object L = new();
    public static bool Console;
    public static void Info(string m)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {m}";
        lock (L)
        {
            if (Console) System.Console.WriteLine(line);
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var f = Path.Combine(Settings.Dir, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 2_000_000) File.Move(f, f + ".old", true);
                File.AppendAllText(f, line + Environment.NewLine);
            }
            catch { }
        }
    }
    public static void Error(string where, Exception e) => Info($"ОШИБКА [{where}] {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
}
