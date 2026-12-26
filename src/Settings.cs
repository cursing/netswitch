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
