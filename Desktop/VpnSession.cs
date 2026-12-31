using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace UniDNS;

internal sealed class VpnSession(string id,Journal journal)
{
    public volatile string State="START";
    public volatile string Region="—";
    public volatile string ExitIP="—";
    public volatile string Latency="—";
    public long Started;
    public bool Active => State is "UP" or "UNVERIFIED";

    void Set(string state)
    {
        if (State!=state) journal.Log("VPN state="+state);
        State=state;
    }

    IPAddress? Address()
    {
        var nic=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.Name==id && n.OperationalStatus==OperationalStatus.Up);
        return nic?.GetIPProperties().UnicastAddresses.FirstOrDefault(a=>a.Address.AddressFamily==AddressFamily.InterNetwork)?.Address;
    }

    // Constrain the TCP connection to the tunnel's local address. No system
    // HTTP proxy, redirects, cookies or automatic fallback to a normal client.
    HttpClient Client(int seconds)
    {
        var local=Address() ?? throw new IOException();
        return new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect=false,UseProxy=false,UseCookies=false,
            ConnectCallback=async (ctx,ct)=>
            {
                var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                try
                {
                    socket.Bind(new IPEndPoint(local,0));
                    await socket.ConnectAsync(ctx.DnsEndPoint,ct);
                    return new NetworkStream(socket,true);
                }
                catch { socket.Dispose(); throw; }
            }
        }) { Timeout=TimeSpan.FromSeconds(seconds),MaxResponseContentBufferSize=8192 };
    }

    async Task Probe(CancellationToken ct)
    {
        Region=ExitIP=Latency="—";
        try
        {
            var start=Environment.TickCount64;
            using var client=Client(5);
            string body=await client.GetStringAsync("https://1.1.1.1/cdn-cgi/trace",ct);
            string Field(string key)=>body.Split('\n').FirstOrDefault(s=>s.StartsWith(key+"=",StringComparison.Ordinal))?[(key.Length+1)..].Trim()??"";
            string country=Field("loc");
            if (country.Length!=2 || !country.All(char.IsAsciiLetter) || !IPAddress.TryParse(Field("ip"),out var ip)) return;
            Region=country;
            ExitIP=ip.ToString();
            Latency=$"{Environment.TickCount64-start} ms";
        }
        catch (Exception) when (!ct.IsCancellationRequested) { journal.Log("VPN exit-check=unavailable"); }
    }

    public async Task<string> CheckSite(string name,CancellationToken ct)
    {
        if (!Active || !Preferences.Sites.Contains(name)) return "—";
        try
        {
            using var client=Client(9);
            using var request=new HttpRequestMessage(HttpMethod.Head,"https://"+name+"/");
            using var result=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            journal.Log($"VPN site status={(int)result.StatusCode}",name);
            return $"HTTP {(int)result.StatusCode}";
        }
        catch (Exception e) { journal.Log("VPN site error="+e.GetType().Name,name); return "×"; }
    }

    public async Task Run(CancellationToken ct)
    {
        string final="OFF";
        var guard=new GuardClient();
        try
        {
            await guard.Start(ct,true);
            ct.ThrowIfCancellationRequested();
            string response=await guard.Request(id);
            if (response!="STARTED") { final=response; return; }
            Started=Environment.TickCount64;
            Set("WAIT");
            long probeAt=0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                long now=Environment.TickCount64;
                bool probe=now>=probeAt;
                if (probe)
                {
                    // Traffic initiates a WireGuard handshake even without keepalive.
                    await Probe(ct);
                    probeAt=now+(Region=="—"?15000:60000);
                }
                string result=await guard.Request("STATUS");
                if (result is "LOST" or "ROUTES") { final=result; break; }
                if (result=="UP" && Address()!=null) Set(Region=="—"?"UNVERIFIED":"UP");
                else
                {
                    Region=ExitIP=Latency="—";
                    if (!probe) probeAt=Math.Min(probeAt,now+5000);
                    Set(now-Started>25000?"RETRY":"WAIT");
                }
                await Task.Delay(Active?10000:3000,ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode==1223) { final="CANCEL"; }
        catch (Exception e) { final="FAILED"; journal.Log("VPN error="+e.GetType().Name); }
        finally
        {
            Set("STOP");
            try { await guard.DisposeAsync(); }
            catch { final="FAILED"; }
            if (WireGuardHost.Pending==id) final="PENDING";
            Region=ExitIP=Latency="—";
            Set(final);
        }
    }
}
