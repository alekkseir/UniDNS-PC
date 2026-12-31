using UniDNS;
using System.Net;
using System.Net.Sockets;

static class Tests
{
    static int passed;
    static void Check(bool ok,string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine($"PASS {++passed}   {name}");
    }
    static bool Throws(Action f) { try { f(); return false; } catch { return true; } }

    sealed class MemoryStore : IAdapterStore
    {
        public Dictionary<Binding,string> Current = [];
        public Dictionary<Binding,string> Journal = [];
        public bool FailV6, FailSave;
        public string? Read(Binding b) => Current.GetValueOrDefault(b);
        public void Write(Binding b,string value)
        {
            if (value==b.Local && !Journal.ContainsKey(b)) throw new InvalidOperationException("journal missing");
            if (b.V6 && FailV6) throw new IOException();
            Current[b]=value;
        }
        public Dictionary<Binding,string> Load()=>new(Journal);
        public void Save(Dictionary<Binding,string> value)
        {
            if (FailSave) throw new IOException();
            Journal=new(value);
        }
    }

    static void Lease()
    {
        var a=new Binding(Guid.NewGuid(),false);
        var b=a with { V6=true };
        var c=new Binding(Guid.NewGuid(),false);
        var store=new MemoryStore { Current={{a,""},{b,"2606:4700:4700::1111"},{c,"1.1.1.1,8.8.8.8"}} };
        var lease=new DnsLease(store);
        lease.Acquire([a,b]);
        lease.Acquire([a,b]);
        Check(store.Current[a]==a.Local && store.Current[b]==b.Local && store.Journal.Count==2,"idempotent dual-stack attach");
        lease.Acquire([c]);
        Check(store.Current[a]=="" && store.Current[b]=="2606:4700:4700::1111" && store.Current[c]==c.Local,"handover restores DHCP and IPv6");
        new DnsLease(store).Restore();
        Check(store.Journal.Count==0 && store.Current[c]=="1.1.1.1,8.8.8.8","crash recovery restores static list");
        lease=new DnsLease(store);
        lease.Acquire([a,b]);
        store.Current[a]="9.9.9.9";
        Check(Throws(()=>lease.Acquire([a,b])) && store.Current[a]=="9.9.9.9" && store.Journal.Count==0,"external change wins");
        store.FailV6=true;
        Check(Throws(()=>lease.Acquire([a,b])) && store.Current[a]=="9.9.9.9" && store.Journal.Count==0,"partial failure rolls back");
        store.FailV6=false;
        store.FailSave=true;
        Check(Throws(()=>lease.Acquire([a])) && store.Current[a]=="9.9.9.9","journal failure changes nothing");
        store.FailSave=false;
        store.Current[a]="127.0.0.2";
        Check(Throws(()=>lease.Acquire([a])) && store.Current[a]=="127.0.0.2","preserves existing loopback DNS");
        lease.Acquire([b]);
        store.FailV6=true;
        Check(Throws(()=>lease.Restore()) && store.Journal.ContainsKey(b),"failed recovery retained");
        store.FailV6=false;
        new DnsLease(store).Restore();
        Check(store.Journal.Count==0,"retry recovery");
    }

    static byte[] Answer(byte[] q)
    {
        var data=q.Concat(new byte[]{192,12,0,1,0,1,0,0,0,60,0,4,8,8,4,4}).ToArray();
        data[2]=129;
        data[3]=128;
        data[7]=1;
        return data;
    }

    sealed class Stub : ITransport
    {
        public readonly List<string> Calls=[];
        public int Delay;
        public readonly HashSet<string> Bad=[];
        public async Task<byte[]> Exchange(string server,byte[] request,CancellationToken ct)
        {
            lock(Calls) Calls.Add(server);
            if (Delay>0) await Task.Delay(Delay,ct);
            if (Bad.Contains(server)) throw new IOException();
            return Answer(request);
        }
        public void Dispose() { }
    }

    static async Task Routing()
    {
        var defaults=new Preferences();
        Check(defaults.Hosts.Count==4 && defaults.Hosts[0]=="dns.geohide.ru","default Android resolver first");
        var old=Preferences.Upgrade(new() { Russian=true,Hosts=[] });
        Check(old.Russian && old.Hosts.SequenceEqual(defaults.Hosts),"empty legacy configuration upgraded");
        Check(Preferences.Upgrade(new() { Hosts=["one.example","dns.geohide.ru"] }).Hosts.SequenceEqual(["dns.geohide.ru","one.example"]),"GeoHide first on migration");
        Check(new Preferences { Hosts=[] }.Copy().Hosts.Count==0,"intentional removal remains saved");
        Check(Preferences.Normalize(" TLS://DNS.Example.:853 ")=="dns.example","hostname normalization");
        Check(new[]{"localhost","http://x.net","::1","1.2.3.4","*.example","a..com","foo.net/","-x.test"}.All(x=>Throws(()=>Preferences.Normalize(x))),"invalid host rejection");
        Check(!Wire.Public(IPAddress.Loopback) && !Wire.Public(IPAddress.Parse("192.168.3.4")) && Wire.Public(IPAddress.Parse("1.1.1.1")),"public checks block local targets");
        var q = Wire.Query("chatgpt.com");
        var a=Answer(q);
        var request=Wire.Request(q);
        Check(Wire.Validate(q,request,a).Addresses.Single().Equals(IPAddress.Parse("8.8.4.4")),"valid answer");
        a[0]^=1;
        Check(Throws(()=>Wire.Validate(q,request,a)),"incorrect response id");
        Check(Enumerable.Range(0,q.Length).All(i=>Throws(()=>Wire.Request(q[..i]))),"truncated queries");
        var log=new Journal();
        log.Start(false);
        var stub=new Stub();
        long now=0;
        var settings = new Preferences { Hosts=["one.example","two.example","three.example"] };
        using var engine=new Engine(settings,true,log,stub,()=>now);
        Check(await engine.Probe(default) && engine.Snapshot().Smart=="one.example","startup uses the first Smart DNS");
        foreach (var name in Preferences.Sites.Append("private.example").Append("unlisted.googleapis.com"))
            await engine.Answer(Wire.Query(name),true);
        Check(stub.Calls.Count==6 && stub.Calls.All(s=>s=="one.example"),"all domains share one provider, no public resolver");
        now=12000;
        var q2=Wire.Query("chatgpt.com");
        var hit=Wire.Validate(q2,Wire.Request(q2),await engine.Answer(q2,true));
        Check(stub.Calls.Count==6 && hit.Ttls.Single().Value==48 && engine.Snapshot().Hits==1,"cache ID and remaining TTL");
        now=61000;
        stub.Bad.Add("one.example");
        await engine.Answer(q2,true);
        Check(stub.Calls.TakeLast(2).SequenceEqual(["one.example","two.example"]),"expiry and smart failover");
        await engine.Answer(Wire.Query("claude.ai"),true);
        Check(stub.Calls.Count==9 && stub.Calls.Last()=="two.example","different domain uses new provider");
        now+=6500;
        stub.Bad.Clear();
        Check(await engine.Probe(default) && stub.Calls.Last()=="two.example","backup retained after cooldown");
        stub.Bad.Add("two.example");
        await engine.Answer(Wire.Query("another.example"),true);
        Check(stub.Calls.TakeLast(2).SequenceEqual(["two.example","three.example"]) && engine.Snapshot().Switches==2,"advance to next in queue");
        Check(!log.Snapshot().Contains("private.example") && !log.Snapshot().Contains("one.example"),"redacted logs");
        log.Stop();
        log.Start(true);
        stub.Delay=100;
        var inputs=Enumerable.Range(0,100).Select(i=> { var b=Wire.Query("burst.example");Wire.Write(b,0,(ushort)i);return b; }).ToArray();
        int before=stub.Calls.Count;
        var replies=await Task.WhenAll(inputs.Select(b=>engine.Answer(b,true)));
        Check(stub.Calls.Count==before+1 && engine.Snapshot().Merged==99 &&
            replies.Select((b,i)=>Wire.Validate(inputs[i],Wire.Request(inputs[i]),b)).All(x=>x.Rcode==0),"100 simultaneous queries, one exchange, unique IDs");
        Check(log.Snapshot().Contains("burst.example"),"explicit domain recording");
        stub.Delay=0;
        stub.Bad.UnionWith(settings.Hosts);
        var error=await engine.Answer(Wire.Query("unavailable.example"),true);
        Check((error[3]&15)==2 && engine.NeedsProbe && !engine.NeedsProbe,"outage sends SERVFAIL and triggers health probe");
        Check(!await engine.Probe(default) && stub.Calls.All(settings.Hosts.Contains),"entire queue down without leaking user queries to public DoH");
        stub.Bad.Remove("one.example");
        Check(await engine.Probe(default) && engine.Snapshot().Smart=="one.example","probe recovers during cooldown");
        stub.Bad.Clear();
        using var fresh=new Engine(settings,false,log,stub);
        Check(await fresh.Probe(default) && fresh.Snapshot().Smart=="one.example","network change resets priority");
        stub.Bad.Add("one.example");
        Check(await fresh.Probe(default) && fresh.Snapshot().Smart=="two.example","background health failure selects next server");
        Check(!await fresh.TestHost("one.example",default) && await fresh.TestHost("three.example",default)
            && fresh.Snapshot().Smart=="two.example","manual tests leave session unchanged");
        using var empty=new Engine(new() { Hosts=[] },false,log,stub);
        Check(!await empty.Probe(default),"empty queue cannot activate");
    }

    static async Task Providers()
    {
        var settings=new Preferences();
        var journal=new Journal();
        journal.Start(false);
        using var engine=new Engine(settings,false,journal);
        await Task.WhenAll(settings.Hosts.Select(async host=>
        {
            bool ok=await engine.TestHost(host,default);
            Console.WriteLine($"DoT {host}: {(ok?"valid reply":"unavailable on this runner")}");
        }));
        Console.WriteLine(journal.Snapshot());
    }

    static async Task SocketTests()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback,0))
        {
            probe.Start();
            port=((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var log = new Journal();
        using var engine=new Engine(new(),false,log,new Stub());
        using (var proxy=new Proxy(engine,log,port,false))
        {
            using var timeout=new CancellationTokenSource(5000);
            var q=Wire.Query("local.example");
            using var udp=new UdpClient();
            await udp.SendAsync(q,new IPEndPoint(IPAddress.Loopback,port),timeout.Token);
            var result=await udp.ReceiveAsync(timeout.Token);
            Check(Wire.Validate(q,Wire.Request(q),result.Buffer).Rcode==0,"loopback UDP");
            using var tcp=new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback,port,timeout.Token);
            byte[] data=await Framing.Send(tcp.GetStream(),q,timeout.Token);
            Check(Wire.Validate(q,Wire.Request(q),data).Rcode==0,"loopback TCP");
            Check(Throws(()=>new Proxy(engine,log,port,false).Dispose()),"port conflict detected");
        }
        using var reopen = new Proxy(engine,log,port,false);
        Check(reopen.Healthy,"listeners released on stop");
    }

    static async Task Main(string[] args)
    {
        if (args is ["--providers"]) { await Providers(); return; }
        Lease();
        await Routing();
        await SocketTests();
        var r=new Recovery();
        Check(r.Check(false,true,false)==(true,1),"confirm one transient failure");
        Check(new[]{5,10,20,30,60,60}.All(n=>r.Check(false,false,true)==(false,n)),"bounded retry delay");
        Check(!r.Check(true,false,false).Active && !r.Check(false,false,false).Active && !r.Check(true,false,false).Active
            && r.Check(true,false,false).Active,"two consecutive rounds before reconnect");
        Console.WriteLine($"{passed} checks passed");
    }
}
