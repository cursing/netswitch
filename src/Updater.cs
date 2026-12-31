using System.Diagnostics;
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

    public static void Cleanup()
    {
        try { File.Delete(Environment.ProcessPath + ".old"); } catch { /* still in use */ }
    }

    // Returns true when the new version was started and the app must exit.
    public static async Task<bool> Check(Func<Version, bool> confirm)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSwitch");
        var rel = await http.GetFromJsonAsync<Release>($"https://api.github.com/repos/{Repo}/releases/latest");
        if (rel == null || !Version.TryParse(rel.Tag.TrimStart('v'), out var latest)) return false;
        if (latest <= new Version(Current.Major, Current.Minor, Current.Build) || !confirm(latest)) return false;

        var exeAsset = rel.Assets.First(a => a.Name == "NetSwitch.exe");
        var sum = rel.Assets.First(a => a.Name == "NetSwitch.exe.sha256");
        var data = await http.GetByteArrayAsync(exeAsset.Url);
        var expected = (await http.GetStringAsync(sum.Url)).Trim().Split(' ')[0];
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Το αρχείο της ενημέρωσης δεν ταιριάζει με το checksum.");

        var exe = Environment.ProcessPath!;
        var fresh = exe + ".new";
        var old = exe + ".old";
        await File.WriteAllBytesAsync(fresh, data);
        // A running exe cannot be overwritten, but it can be renamed.
        File.Move(exe, old, true);
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe); throw; }
        Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
        return true;
    }
}
