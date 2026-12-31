using System.Reflection;
using System.Runtime.InteropServices;

namespace NetSwitch;

// The WinDivert files travel inside NetSwitch.exe. They are written to Program Files,
// which only administrators can modify, just before the driver is used.
public static class Driver
{
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NetSwitch", "driver");

    public static void Register() =>
        NativeLibrary.SetDllImportResolver(typeof(Driver).Assembly, (name, _, _) =>
            name == "WinDivert.dll" ? NativeLibrary.Load(Path.Combine(Dir, name)) : IntPtr.Zero);

    public static void Prepare()
    {
        Directory.CreateDirectory(Dir);
        foreach (var name in new[] { "WinDivert.dll", "WinDivert64.sys" })
        {
            using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new FileNotFoundException("Λείπει από το πρόγραμμα το " + name);
            var data = new MemoryStream();
            res.CopyTo(data);
            var path = Path.Combine(Dir, name);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data.ToArray()))
                File.WriteAllBytes(path, data.ToArray());
        }
    }
}
