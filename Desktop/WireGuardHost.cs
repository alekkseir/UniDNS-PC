using Microsoft.Win32;
using System.Diagnostics;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UniDNS;

// Only the elevated guard writes to the official manager's import directory.
// The UI supplies neither executable/config paths nor service names.
internal static class WireGuardHost
{
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WireGuard");
    static readonly string Folder=Path.Combine(Root,"Data","Configurations");
    const string State=@"SOFTWARE\UniDNS-PC\WireGuard";
    const string Services=@"SYSTEM\CurrentControlSet\Services";
    const string Prefix="WireGuardTunnel$";
    public static string App => Path.Combine(Root,"wireguard.exe");
    static string Wg => Path.Combine(Root,"wg.exe");
    public static bool Installed => File.Exists(App) && File.Exists(Wg);
    public static string? Pending => Registry.GetValue(@"HKEY_LOCAL_MACHINE\"+State,"Active",null) as string;
    static string PathFor(string id)=>Path.Combine(Folder,id+".conf.dpapi");

    static async Task<string> Import(string encoded)
    {
        if (!Directory.Exists(Folder)) return "MANAGER";
        string text;
        try
        {
            if (encoded.Length > VpnConfig.Limit*2) return "FORMAT";
            text=VpnConfig.Validate(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        }
        catch (FormatException) { return "FORMAT"; }
        string id="UniDNS-"+Guid.NewGuid().ToString("N")[..12];
        string tmp=Path.Combine(Folder,id+".tmp");
        string source=Path.Combine(Folder,id+".conf");
        var acl=new FileSecurity();
        acl.SetAccessRuleProtection(true,false);
        foreach (var who in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who,null),FileSystemRights.FullControl,AccessControlType.Allow));
        if (File.Exists(PathFor(id)) || File.Exists(source)) return "IMPORT";
        using(var stream=new FileInfo(tmp).Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,4096,FileOptions.None,acl))
        {
            try { stream.Write(Encoding.UTF8.GetBytes(text)); }
            catch { stream.Dispose(); File.Delete(tmp); throw; }
        }
        try { File.Move(tmp,source); }
        finally { File.Delete(tmp); }
        try
        {
            for (int i=0;i<60;i++)
            {
                await Task.Delay(200);
                if (!File.Exists(source) && File.Exists(PathFor(id))) return id;
            }
            return "MANAGER";
        }
        finally { if (File.Exists(source)) File.Delete(source); }
    }

    static async Task<string> Run(string exe,params string[] args)
    {
        var spec=new ProcessStartInfo(exe) { UseShellExecute=false,CreateNoWindow=true,
            WorkingDirectory=Root,RedirectStandardOutput=true,RedirectStandardError=true };
        foreach (string a in args) spec.ArgumentList.Add(a);
        using var p=Process.Start(spec) ?? throw new IOException();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var output=p.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors=p.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await p.WaitForExitAsync(timeout.Token);
            await errors;
            if (p.ExitCode!=0) throw new IOException();
            return await output;
        }
        catch { if (!p.HasExited) p.Kill(); throw; }
    }

    static bool Exists(string id)
    {
        using var key=Registry.LocalMachine.OpenSubKey(Services+"\\"+Prefix+id);
        return key!=null;
    }
    static async Task Stop(string id)
    {
        if (Pending!=id || !VpnProfile.ValidId(id)) throw new IOException();
        if (Exists(id))
        {
            await Run(App,"/uninstalltunnelservice",id);
            for (int i=0;i<25 && Exists(id);i++) await Task.Delay(200);
            if (Exists(id)) throw new IOException();
        }
        using var key=Registry.LocalMachine.CreateSubKey(State);
        key.DeleteValue("Active",false);
    }

    static async Task<string> Inspect(string id)
    {
        if (!Exists(id) || Pending!=id) return "LOST";
        try
        {
            if (!VpnConfig.FullRoute(await Run(Wg,"show",id,"allowed-ips"))) return "ROUTES";
            var stamp=await Run(Wg,"show",id,"latest-handshakes");
            return VpnConfig.Fresh(stamp,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ? "UP" : "WAIT";
        }
        catch { return "WAIT"; }
    }

    public static async Task<int> Watch(Stream pipe)
    {
        using var input=new StreamReader(pipe,leaveOpen:true);
        using var output=new StreamWriter(pipe,leaveOpen:true) { AutoFlush=true };
        await output.WriteLineAsync("READY");
        using var start=new CancellationTokenSource(30000);
        var command=await input.ReadLineAsync(start.Token);
        if (command==null || command=="STOP") return 0;
        async Task<int> Reply(string s) { await output.WriteLineAsync(s); return 0; }
        if (!Installed) return await Reply("MISSING");
        if (command.StartsWith("IMPORT ",StringComparison.Ordinal))
            return await Reply(await Import(command[7..]));
        if (command=="RECOVER")
        {
            if (Pending is string saved) await Stop(saved);
            return await Reply("OK");
        }
        if (!VpnProfile.ValidId(command)) return await Reply("FORMAT");
        string id=command;
        if (Pending!=null) return await Reply("PENDING");
        if (!File.Exists(PathFor(id))) return await Reply("DELETED");
        using var services=Registry.LocalMachine.OpenSubKey(Services)!;
        if (services.GetSubKeyNames().Any(n=>n.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)))
            return await Reply("BUSY");
        using var state=Registry.LocalMachine.CreateSubKey(State);
        state.SetValue("Active",id);
        try
        {
            await Run(App,"/installtunnelservice",PathFor(id));
            // WireGuard installs auto-start services. Limit this one to manual
            // startup so a normal reboot does not silently re-enable the VPN.
            await Run(Path.Combine(Environment.SystemDirectory,"sc.exe"),"config",Prefix+id,"start=","demand");
            await output.WriteLineAsync("STARTED");
            while (true)
            {
                using var timeout=new CancellationTokenSource(50000);
                if (await input.ReadLineAsync(timeout.Token)!="STATUS") break;
                await output.WriteLineAsync(await Inspect(id));
            }
        }
        finally { await Stop(id); }
        return 0;
    }
}
