using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetSwitch;

// Changes qBittorrent's network interface through its Web UI API on this PC.
public static class QBittorrent
{
    sealed record Iface([property: JsonPropertyName("name")] string Name,
                        [property: JsonPropertyName("value")] string Value);

    public static async Task SetInterface(int port, string adapterName)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/api/v2/"),
            Timeout = TimeSpan.FromSeconds(3)
        };
        var list = await http.GetFromJsonAsync<List<Iface>>("app/networkInterfaceList").ConfigureAwait(false);
        var match = list?.FirstOrDefault(i => i.Name == adapterName)
            ?? throw new InvalidOperationException($"Το qBittorrent δεν βλέπει τον adapter «{adapterName}».");
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["current_network_interface"] = match.Value,
            ["current_interface_address"] = ""
        });
        using var res = await http.PostAsync("app/setPreferences",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["json"] = json })).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
    }
}
