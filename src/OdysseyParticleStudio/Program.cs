using System.Windows.Forms;

namespace OdysseyParticleStudio;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Parse first: relative paths on the command line are resolved against the launch directory.
        var options = StartupOptions.Parse(args);

        // Cafe Shader Studio's ImGui controller loads its fonts from "Lib/" relative to the working directory.
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        var state = new AppState(AppConfig.Load());
        using var window = new AppWindow(state, options);
        window.Run(60.0);
    }
}
