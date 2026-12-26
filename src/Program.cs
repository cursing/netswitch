namespace NetSwitch;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var once = new Mutex(true, "Global\\NetSwitch", out var first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
