using System.Windows;

namespace UniDNS;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var login=StartupRegistration.Parse(args);
        if (login==LoginMode.Off && args.Length!=0 && args is not ["--ui-test"])
        {
            try { return Guard.Run(args); }
            catch { return 1; }
        }
        using var mutex = new Mutex(true, @"Local\UniDNS-PC-window", out var first);
        if (!first)
        {
            if (login==LoginMode.Off) MessageBox.Show("UniDNS is already running. Check the system tray.", "UniDNS");
            return 0;
        }
        var app = new Application();
        var window = new MainWindow();
        bool testing=args is ["--ui-test"];
        if (login!=LoginMode.Off || testing)
        {
            // Run the dispatcher and tray icon without displaying a window first.
            app.MainWindow=window;
            app.Startup+=(_,_)=>
            {
                window.StartInTray(testing ? LoginMode.Tray : login);
                if (!testing) return;
                if (window.IsVisible) throw new InvalidOperationException("Sign-in window must start hidden");
                window.ContentRendered+=(_,_)=>window.SmokeTest();
                window.Show();
            };
            return app.Run();
        }
        return app.Run(window);
    }
}
