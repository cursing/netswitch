using System.Text.Json;

namespace NetSwitch;

public sealed class Settings
{
    public string VdslId { get; set; } = "";
    public string MobileId { get; set; } = "";
    public List<string> MobileApps { get; set; } = new() { "steam", "steamwebhelper", "EpicGamesLauncher", "Battle.net", "EADesktop", "chrome", "msedge", "firefox", "qbittorrent" };
    public bool ChromeMobile { get; set; } = true;
    public bool TorrentMobile { get; set; }
    public int QbPort { get; set; } = 8080;
    public bool NotifySwitch { get; set; } = true;
    public bool NotifyDriver { get; set; } = true;
    public bool NotifyDownloads { get; set; } = true;
    public bool NotifyAdapters { get; set; } = true;
    public bool Sound { get; set; } = true;
    public bool QuietWhileGaming { get; set; } = true;
    public int OnGame { get; set; } = 1;       // 0 nothing, 1 stop driver, 2 all VDSL
    public int OnMobile { get; set; }          // 0 nothing, 1 gaming+download, 2 all mobile
    public int OnLimit { get; set; }           // 0 notify only, 1 all VDSL
    public int DailyLimitGb { get; set; }      // 0 = no limit
    public string UsageDay { get; set; } = "";
    public long DayBytes { get; set; }
    public string UsageMonth { get; set; } = "";
    public long MonthBytes { get; set; }
    public bool UseDriver { get; set; }
    public List<string> GuardGames { get; set; } = new();

    static string File_ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetSwitch", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(File_)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
        File.WriteAllText(File_, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
