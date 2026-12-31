using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace UniDNS;

// The elevated process gets no shell commands or arbitrary file paths
// from the desktop app. VPN commands use the restricted protocol in WireGuardHost.
internal static class Guard
{
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);

    public static int Run(string[] args)
    {
        using var mutex = new Mutex(false, @"Global\UniDNS-PC-DNS-guard-v1");
        try { if (!mutex.WaitOne(0)) return 3; }
        catch (AbandonedMutexException) { }
        try
        {
            if (args is ["--restore"])
            {
                new DnsLease(new WindowsDns()).Restore();
                return 0;
            }
            if (args.Length != 3 || args[0] is not ("--guard" or "--vpn") || !int.TryParse(args[1],out var pid) ||
                !Guid.TryParseExact(args[2],"N",out var id)) return 4;
            using var parent = Process.GetProcessById(pid);
            using var pipe = new NamedPipeClientStream(".", "UniDNS-" + id.ToString("N"), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(12000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var actual) || actual != pid ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 5;
            return (args[0] == "--vpn" ? WireGuardHost.Watch(pipe) : Watch(pipe,parent)).GetAwaiter().GetResult();
        }
        catch { return 2; }
        finally { mutex.ReleaseMutex(); }
    }

    static async Task<int> Watch(Stream pipe, Process parent)
    {
        var lease = new DnsLease(new WindowsDns());
        using var input = new StreamReader(pipe, leaveOpen:true);
        using var output = new StreamWriter(pipe, leaveOpen:true) { AutoFlush = true };
        try
        {
            lease.Restore();
            await output.WriteLineAsync("READY");
            while (!parent.HasExited)
            {
                using var timeout = new CancellationTokenSource(25000);
                string? command = await input.ReadLineAsync(timeout.Token);
                if (command is null or "STOP") break;
                if (command == "PAUSE") lease.Restore();
                else if (command.StartsWith("ON ") && Guid.TryParse(command[3..],out var target))
                {
                    var link = Link.Current();
                    if (link == null || link.Id != target)
                    {
                        lease.Restore();
                        await output.WriteLineAsync("CHANGED");
                        continue;
                    }
                    var set = new List<Binding> { new(link.Id,false) };
                    if (link.IPv6) set.Add(new(link.Id,true));
                    lease.Acquire(set);
                }
                else return 4;
                await output.WriteLineAsync("OK");
            }
        }
        finally { lease.Restore(); }
        return 0;
    }
}

internal sealed class GuardClient : IAsyncDisposable
{
    readonly Guid id = Guid.NewGuid();
    readonly NamedPipeServerStream pipe;
    Process? process;
    StreamReader? reader;
    StreamWriter? writer;

    public GuardClient()
    {
        pipe = new NamedPipeServerStream("UniDNS-" + id.ToString("N"), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    static Process Launch(string args) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args)
        { UseShellExecute = true, Verb = "runas" }) ?? throw new IOException();

    public static async Task<bool> Restore()
    {
        using var helper = await Task.Run(() => Launch("--restore"));
        await helper.WaitForExitAsync();
        return helper.ExitCode == 0;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);

    public async Task<string> Request(string text, int seconds=30)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        await writer!.WriteLineAsync(text.AsMemory(),timeout.Token);
        return await reader!.ReadLineAsync(timeout.Token) ?? throw new IOException();
    }

    public async Task Start(CancellationToken ct, bool vpn = false)
    {
        string mode = vpn ? "--vpn" : "--guard";
        process = await Task.Run(() => Launch($"{mode} {Environment.ProcessId} {id:N}"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(15000);
        var connected = pipe.WaitForConnectionAsync(timeout.Token);
        if (await Task.WhenAny(connected,process.WaitForExitAsync(timeout.Token)) != connected)
            throw new IOException("Guard unavailable");
        await connected;
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid) || pid!=process.Id) throw new IOException();
        reader = new StreamReader(pipe,leaveOpen:true);
        writer = new StreamWriter(pipe,leaveOpen:true) { AutoFlush = true };
        if (await reader.ReadLineAsync(timeout.Token) != "READY") throw new IOException("Recovery failed");
    }

    public async Task<bool> Sync(Link? link)
    {
        using var timeout = new CancellationTokenSource(10000);
        await writer!.WriteLineAsync((link == null ? "PAUSE" : $"ON {link.Id}").AsMemory(),timeout.Token);
        return await reader!.ReadLineAsync(timeout.Token) switch
        {
            "OK" => true, "CHANGED" => false, _ => throw new IOException("Guard disconnected")
        };
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (pipe.IsConnected && writer != null) await writer.WriteLineAsync("STOP");
        }
        catch (IOException) { }
        finally { pipe.Dispose(); }
        if (process != null)
        {
            using var helper = process;
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
            if (helper.ExitCode != 0) throw new IOException("Check DNS recovery");
        }
    }
}
