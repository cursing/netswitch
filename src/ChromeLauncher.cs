using Microsoft.Win32;

namespace NetSwitch;

public static class ChromeLauncher
{
    // Opens a separate Chrome profile that goes through the local proxy. The shortcut is
    // opened by Explorer so that Chrome does not inherit this app's administrator rights.
    public static void Start()
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
        var chrome = (Registry.LocalMachine.OpenSubKey(key) ?? Registry.CurrentUser.OpenSubKey(key))?.GetValue(null) as string
            ?? throw new FileNotFoundException("Δεν βρέθηκε το Google Chrome.");
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetSwitch");
        Directory.CreateDirectory(dir);
        var link = Path.Combine(dir, "Chrome-kinito.lnk");
        var args = $"--proxy-server=socks5://127.0.0.1:{SocksProxy.Port} --user-data-dir=\"{Path.Combine(dir, "ChromeMobile")}\" --no-first-run";

        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = $"$l=(New-Object -ComObject WScript.Shell).CreateShortcut({Q(link)});$l.TargetPath={Q(chrome)};$l.Arguments={Q(args)};$l.Save()";
        Net.Run("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " +
            Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        Net.Run("explorer.exe", $"\"{link}\"");
    }
}
