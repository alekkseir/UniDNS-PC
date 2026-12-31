using Microsoft.Win32;

namespace UniDNS;

internal enum LoginMode { Off, Tray, Connect, Other, Unavailable }

// The Run value is the source of truth. Reading it never creates or repairs
// an entry, so removing startup outside UniDNS is respected.
internal sealed class StartupRegistration(string executable, string keyPath)
{
    internal static readonly StartupRegistration Current = new(Environment.ProcessPath!,
        @"Software\Microsoft\Windows\CurrentVersion\Run");
    const string Name = "UniDNS-PC";

    internal static LoginMode Parse(string[] args) => args switch
    {
        ["--startup"] => LoginMode.Tray,
        ["--startup","--connect"] => LoginMode.Connect,
        _ => LoginMode.Off
    };

    string Command(LoginMode mode) => $"\"{executable}\" --startup" + (mode==LoginMode.Connect ? " --connect" : "");

    internal LoginMode Read()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(keyPath);
            var value=key?.GetValue(Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value==null) return LoginMode.Off;
            if (value is string line)
            {
                if (line.Equals(Command(LoginMode.Tray),StringComparison.OrdinalIgnoreCase)) return LoginMode.Tray;
                if (line.Equals(Command(LoginMode.Connect),StringComparison.OrdinalIgnoreCase)) return LoginMode.Connect;
            }
            return LoginMode.Other;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { return LoginMode.Unavailable; }
    }

    internal void Set(LoginMode expected, LoginMode mode)
    {
        if (mode is not (LoginMode.Off or LoginMode.Tray or LoginMode.Connect) ||
            expected==LoginMode.Unavailable || Read()!=expected) throw new InvalidOperationException();
        if (mode==LoginMode.Off)
        {
            using var key=Registry.CurrentUser.OpenSubKey(keyPath,true);
            key?.DeleteValue(Name,false);
        }
        else
        {
            string command=Command(mode);
            if (command.Length>260) throw new PathTooLongException();
            using var key=Registry.CurrentUser.CreateSubKey(keyPath);
            key.SetValue(Name,command,RegistryValueKind.String);
        }
        if (Read()!=mode) throw new IOException("Startup setting was not saved.");
    }
}
