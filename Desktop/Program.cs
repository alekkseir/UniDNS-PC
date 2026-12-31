using System.Windows;

namespace UniDNS;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] != "--ui-test")
        {
            try { return Guard.Run(args); }
            catch { return 1; }
        }
        using var mutex = new Mutex(true, @"Local\UniDNS-PC-window", out var first);
        if (!first) { MessageBox.Show("UniDNS is already running. Check the system tray.", "UniDNS"); return 0; }
        var app = new Application();
        var window = new MainWindow();
        if (args is ["--ui-test"])
        {
            window.ContentRendered += (_,_) => window.SmokeTest();
        }
        return app.Run(window);
    }
}
