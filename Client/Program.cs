namespace TesVoice;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        _ = Task.Run(LauncherUpdater.CleanUp);
        Application.Run(new MainForm());
    }
}
