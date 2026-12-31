namespace NetSwitch;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var once = new Mutex(true, "Global\\NetSwitch", out var first);
        if (!first)
        {
            // After an update the previous version is still closing.
            if (!args.Contains("--updated")) return;
            try { if (!once.WaitOne(15000)) return; }
            catch (AbandonedMutexException) { }
        }
        Updater.Cleanup();
        Driver.Register();
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
