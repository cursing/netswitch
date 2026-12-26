using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NetSwitch;

public static class Updater
{
    const string Repo = "cursing/netswitch";

    sealed record Asset([property: JsonPropertyName("name")] string Name,
                        [property: JsonPropertyName("browser_download_url")] string Url);
    sealed record Release([property: JsonPropertyName("tag_name")] string Tag,
                          [property: JsonPropertyName("assets")] List<Asset> Assets);

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version!;

    // Returns true when an update was started and the app must exit.
    public static async Task<bool> Check(Func<Version, bool> confirm)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSwitch");
        var rel = await http.GetFromJsonAsync<Release>($"https://api.github.com/repos/{Repo}/releases/latest");
        if (rel == null || !Version.TryParse(rel.Tag.TrimStart('v'), out var latest)) return false;
        if (latest <= new Version(Current.Major, Current.Minor, Current.Build) || !confirm(latest)) return false;

        var zip = rel.Assets.First(a => a.Name == "NetSwitch.zip");
        var sum = rel.Assets.First(a => a.Name == "NetSwitch.zip.sha256");
        var data = await http.GetByteArrayAsync(zip.Url);
        var expected = (await http.GetStringAsync(sum.Url)).Trim().Split(' ')[0];
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Το αρχείο της ενημέρωσης δεν ταιριάζει με το checksum.");

        var work = Path.Combine(Path.GetTempPath(), "NetSwitch-" + Guid.NewGuid().ToString("N"));
        var files = Path.Combine(work, "files");
        Directory.CreateDirectory(files);
        ZipFile.ExtractToDirectory(new MemoryStream(data), files);

        Redirector.UnloadDriver();
        var app = AppContext.BaseDirectory.TrimEnd('\\');
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = Path.Combine(work, "update.ps1");
        File.WriteAllText(script,
            $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue\n" +
            $"Start-Sleep -Seconds 1\n" +
            $"Copy-Item -Path (Join-Path {Q(files)} '*') -Destination {Q(app)} -Recurse -Force\n" +
            $"Start-Process {Q(Path.Combine(app, "NetSwitch.exe"))}\n", System.Text.Encoding.UTF8);
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"")
        { UseShellExecute = false, CreateNoWindow = true });
        return true;
    }
}
