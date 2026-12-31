using UniDNS;
using System.Net;
using System.Net.Sockets;

// Only run this integration test in the disposable Windows job. It never forwards
// OS traffic outside the machine. The guard owns and restores the adapter lease.
if (args.Length!=0) return Guard.Run(args);
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted") return 1;
var log=new Journal();
var link=Link.Current() ?? throw new IOException("No primary interface");
var store=new WindowsDns();
var v4=new Binding(link.Id,false);
var v6=new Binding(link.Id,true);
var original4=store.Read(v4);
var original6=store.Read(v6);
if (store.Load().Count!=0) throw new IOException("Existing lease");
string testName=$"unidns-{Guid.NewGuid():N}.example";
using (var engine=new Engine(new Preferences { Hosts=["test.example"] },false,log,new LocalReply(testName)))
using (var listener=new Proxy(engine,log,53,Socket.OSSupportsIPv6))
{
    await using var guard=new GuardClient();
    await guard.Start(CancellationToken.None);
    if (!await guard.Sync(link) || store.Read(v4)!=v4.Local || link.IPv6 && store.Read(v6)!=v6.Local)
        throw new IOException("DNS assignment failed");
    var result=await Dns.GetHostAddressesAsync(testName,AddressFamily.InterNetwork).WaitAsync(TimeSpan.FromSeconds(4));
    if (result.Length!=1 || !result[0].Equals(IPAddress.Parse("192.0.2.42")))
        throw new IOException("Windows did not use the test listener");
    Console.WriteLine("PASS  Windows DNS used the local listener.");
    if (!await guard.Sync(link,true) || guard.FlushFailed) throw new IOException("Cache flush failed");
    Console.WriteLine("PASS  Provider switch flushed Windows DNS.");
    if (!await guard.Sync(null) || store.Read(v4)!=original4 || store.Read(v6)!=original6)
        throw new IOException("Pause did not restore original DNS");
    if (!await guard.Sync(link)) throw new IOException("Resume failed");
}
if (store.Load().Count!=0 || store.Read(v4)!=original4 || store.Read(v6)!=original6)
    throw new IOException("Disconnect did not restore original DNS");
Console.WriteLine("PASS  Pause, resume and disconnect restored the adapter.");
return 0;

sealed class LocalReply(string name) : ITransport
{
    public Task<byte[]> Exchange(string server,byte[] request,CancellationToken ct)
    {
        var q=Wire.Request(request);
        if (q.Name!=name || q.Type!=1) throw new IOException();
        var reply=Wire.Error(request,q).Concat(new byte[]{192,12,0,1,0,1,0,0,0,5,0,4,192,0,2,42}).ToArray();
        reply[3]=128;
        reply[7]=1;
        return Task.FromResult(reply);
    }
    public void Dispose() { }
}
