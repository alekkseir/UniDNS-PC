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
        public bool SeparateAddresses,Fail65;
        public readonly HashSet<string> Bad=[];
        public async Task<byte[]> Exchange(string server,byte[] request,CancellationToken ct)
        {
            lock(Calls) Calls.Add(server);
            if (Delay>0) await Task.Delay(Delay,ct);
            if (Bad.Contains(server)) throw new IOException();
            if (Fail65 && server=="one.example" && Wire.Request(request).Type==65) throw new InvalidDataException();
            var data=Answer(request);
            if (SeparateAddresses) data[^1]=server switch { "one.example"=>1, "two.example"=>2, _=>3 };
            return data;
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
        Check(engine.NeedsProbe && await engine.Probe(default),"persistent address failure triggers confirmed failover");
        await engine.Answer(Wire.Query("claude.ai"),true);
        Check(stub.Calls.Count==12 && stub.Calls.Last()=="two.example","different domain uses new provider");
        now+=6500;
        stub.Bad.Clear();
        Check(await engine.Probe(default) && stub.Calls.Last()=="two.example","backup retained after cooldown");
        stub.Bad.Add("two.example");
        await engine.Answer(Wire.Query("another.example"),true);
        Check(stub.Calls.TakeLast(2).SequenceEqual(["two.example","three.example"]) &&
            engine.NeedsProbe && await engine.Probe(default) && engine.Snapshot().Switches==2,"advance to next in queue");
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

    sealed class SampleStream(int size) : MemoryStream(new byte[size])
    {
        public long Consumed;
        protected override void Dispose(bool disposing)
        {
            if (CanRead) Consumed=Position;
            base.Dispose(disposing);
        }
    }

    static async Task PageTests()
    {
        static async Task<WebResult> Inspect(string html, int code=200, string? location=null)
        {
            using var response=new HttpResponseMessage((HttpStatusCode)code)
            {
                Content=new StringContent(html,System.Text.Encoding.UTF8,"text/html")
            };
            if (location!=null) response.Headers.Location=new Uri(location,UriKind.RelativeOrAbsolute);
            return await WebResult.Inspect(response,default);
        }
        Check((await Inspect("<p>Gemini пока не поддерживается <b>в вашей</b>&nbsp;стране.</p>")).Reason=="region",
            "Russian regional message inside HTTP 200");
        Check((await Inspect("Gemini isn&#39;t currently supported in your country")).Reason=="region",
            "English regional message with encoded apostrophe");
        Check((await Inspect("<p>Claude is only available in certain regions</p>")).Reason=="region",
            "regional availability page");
        Check((await Inspect("Unable to load site")).Reason=="blocked" &&
            (await Inspect("<title>Just a moment…</title>")).Reason=="blocked","error page and challenge rejected");
        Check((await Inspect("<script>Access denied</script><!-- App unavailable --><title>Welcome</title>")).Reason==null,
            "ignore hidden messages in scripts and comments");
        Check((await Inspect("",302,"/unavailable")).Reason=="region" &&
            (await Inspect("",302,"/login?next=/unavailable")).Reason=="redirect","classify redirects without following");
        Check((await Inspect("",204)).Reason=="empty" && (await Inspect("")).Reason=="empty" &&
            (await Inspect("<script>load()</script>")).Reason=="unknown","empty replies and script-only shells");
        using var stream=new SampleStream(WebResult.Limit+50);
        using var response=new HttpResponseMessage(HttpStatusCode.OK) { Content=new StreamContent(stream) };
        response.Content.Headers.ContentType=new("text/html");
        await WebResult.Inspect(response,default);
        Check(stream.Consumed==WebResult.Limit && !stream.CanRead,"sample bounded and stream disposed");

        static ProviderScore Row(string server,params (int code,int ms)[] samples) =>
            new(server,samples.Select((s,i)=>new SiteSample(server,Preferences.Sites[i],s.code,0,s.ms,null)).ToArray());
        var quick=Row("one.example",(403,78),(302,78),(200,375));
        var pages=Row("two.example",(200,547),(403,234),(200,469));
        Check(quick.Good==1 && pages.Good==2 && ProviderScore.Best(quick,[pages])==pages &&
            ProviderScore.Best(pages,[quick])==pages,"redirect and quick denial cannot beat two pages");
        var now=DateTimeOffset.Now;
        Check(ProviderScore.Alternative([quick,pages],quick.Sites[0],"",now,1)==pages &&
            ProviderScore.Alternative([quick,pages],quick.Sites[0],"",now.AddMinutes(6),1)==null &&
            ProviderScore.Alternative([quick,pages],quick.Sites[1],"",now,1)==null &&
            ProviderScore.Alternative([quick,pages],quick.Sites[2],"",now,1)==null &&
            ProviderScore.Alternative([quick,pages],pages.Sites[2],"two.example",now,1)==null,
            "only recommend a fresh improvement for the affected unpinned website");
        Check(quick.Cost==375 && Row("other.example",(204,20),(403,70),(302,35)).Good==0,
            "exclude failed and empty replies from timing");
        var blocked=new ProviderScore("other.example",[new("other.example","claude.ai",200,10,5,"region")]);
        Check(blocked.Good==0 && ProviderScore.Best(quick,[blocked])==quick,"regional HTTP 200 cannot win");
    }

    static async Task QualityTests()
    {
        var config=new Preferences { Hosts=["one.example","two.example","three.example"] };
        var journal=new Journal();
        journal.Start(false);
        var stub=new Stub { SeparateAddresses=true };
        int mode=0;
        Task<WebResult> Website(string host,IEnumerable<IPAddress> ips,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            byte resolver=ips.Single().GetAddressBytes()[3];
            if (mode==3 || (mode==0 && resolver==1) || (mode==2 && resolver==2 && host=="chatgpt.com"))
                throw new TaskCanceledException();
            return Task.FromResult(new WebResult(mode==1 || host=="claude.ai" && resolver!=3 ? 403 : 200));
        }
        using var e=new Engine(config,false,journal,stub,website:Website);
        Check(await e.Probe(default),"initial provider responds to DNS");
        stub.Fail65=true;
        var q=Wire.Query("parallel.example",65);
        await e.Answer(q,true);
        await e.Answer(Wire.Query("parallel.example"),true);
        Check(stub.Calls.TakeLast(3).SequenceEqual(["one.example","two.example","one.example"]) &&
            !e.NeedsProbe && e.Snapshot().Smart=="one.example","single HTTPS-record error leaves A resolver intact");
        stub.Fail65=false;
        stub.Bad.Add("one.example");
        await e.Answer(Wire.Query("brief.example"),true);
        stub.Bad.Clear();
        Check(e.NeedsProbe && await e.Probe(default) && e.Snapshot().Switches==0,"transient A error confirmed before switching");
        await e.Review(true,default);
        Check(e.Snapshot().Smart=="three.example" && e.Snapshot().Switches==1,"manual check switches despite successful DNS");
        Check(e.LastComparison[0].Sites.All(s=>s.Error=="timeout") && e.LastComparison[1].Good==2 &&
            e.LastComparison[2].Good==3,"timeout and HTTP denial are distinct");
        Check(journal.Snapshot().Contains("dns_ms=") && journal.Snapshot().Contains("https_ms=") &&
            !journal.Snapshot().Contains("one.example"),"timings and redaction");
        await e.Answer(Wire.Query("parallel.example"),true);
        Check(stub.Calls.Last()=="three.example","new active server receives the next real query");
        mode=1;
        await e.Review(true,default);
        Check(e.Snapshot().Switches==1 && e.LastComparison.All(x=>x.Good==0),"all return HTTP 403, no futile switch");
        mode=3;
        await e.Review(true,default);
        Check(e.Snapshot().Switches==1,"all HTTPS routes time out, no futile switch");
        mode=0;
        using var auto=new Engine(config,false,journal,stub,website:Website);
        await auto.Probe(default);
        await auto.Review(false,default);
        Check(auto.Snapshot().Smart=="three.example","all sites time out, automatic comparison is immediate");
        Check(!auto.Choose("other.example") && !auto.Choose("one.example"),"reject unknown or unresponsive manual target");
        Check(auto.Choose("two.example") && auto.ManualChoice,"manually choose another responding resolver");
        await auto.Review(true,default);
        Check(auto.History[0] is { Reason:SwitchReason.Manual, To:"two.example" },"manual change history");
        Check(auto.Snapshot().Smart=="two.example","automatic comparison respects manual choice");
        await auto.Review(true,default,userRequested:true);
        Check(auto.Snapshot().Smart=="three.example" && !auto.ManualChoice,"explicit check resumes selection");
        Check(auto.Choose("two.example"),"choose a second time");
        stub.Bad.Add("two.example");
        Check(await auto.Probe(default) && auto.Snapshot().Smart=="three.example" && !auto.ManualChoice,
            "real DNS failure still replaces manually chosen server");
        stub.Bad.Clear();
        using var partial=new Engine(new(){ Hosts=["two.example","three.example"] },false,journal,stub,website:Website);
        mode=2;
        await partial.Probe(default);
        await partial.Review(false,default);
        Check(partial.Snapshot().Switches==0,"one partial slowdown waits for confirmation");
        await partial.Review(false,default);
        Check(partial.Snapshot().Smart=="three.example","repeated partial slowdown selects working backup");
        ProviderScore Sample(string server,int ms)=>new(server,Preferences.Sites.Select(h=>new SiteSample(server,h,200,100,ms,null)).ToArray());
        var first=Sample("one.example",500);
        Check(ProviderScore.Best(first,[Sample("two.example",420)])==first,"ignore small jitter");
        Check(ProviderScore.Best(Sample("one.example",2900),[first])==first,"prefer responsive HTTPS over slow proxy");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        try { await e.Review(true,cts.Token); throw new Exception("cancel ignored"); }
        catch (OperationCanceledException) { Check(e.Snapshot().Switches==1,"cancelled comparison cannot switch DNS"); }
    }

    static async Task ParityTests()
    {
        var schedule=new ReviewSchedule().After(0,true);
        Check(new ReviewSchedule().After(0,true,0)==new ReviewSchedule(60000,180000) &&
            new ReviewSchedule().After(0,true,2)==new ReviewSchedule(300000,900000) &&
            new ReviewSchedule().After(0,true,42)==schedule,"adjustable comparison cadence");
        Check(schedule.Next==120000 && schedule.All==300000,"active and full deadlines");
        schedule=schedule.After(schedule.Active,false).After(240000,false);
        Check(schedule.Next==300000 && schedule.After(300000,true).Next==420000,"partial checks cannot postpone the queue");
        var prefs=new Preferences { Light=true, AiOnly=true, GoogleWifi=true,
            Hosts=["one.example","two.example","three.example"],GeminiHost="two.example" };
        var saved=System.Text.Json.JsonSerializer.Serialize(prefs);
        Check(System.Text.Json.JsonSerializer.Deserialize<Preferences>(saved)?.Copy() is
            { Light:true,AiOnly:true,GoogleWifi:true,GeminiHost:"two.example" },"persist theme, network and pin");
        Check((prefs with { Hosts=["one.example"] }).Copy().GeminiHost=="","removal clears the pin");
        var stub=new Stub { SeparateAddresses=true };
        using var engine=new Engine(prefs,true,new Journal(),stub,website:(host,ips,token)=>
            Task.FromResult(new WebResult(200)));
        Check(await engine.Probe(default),"selective DNS checks both paths");
        async Task<string> Via(string name)
        {
            await engine.Answer(Wire.Query(name),true);
            return stub.Calls.Last();
        }
        Check(await Via("x.chatgpt.com")=="one.example" && await Via("chatgpt.com.example")=="Google" &&
              await Via("notclaude.ai")=="Google","exact domain boundaries and Wi-Fi public resolver");
        Check(await Via("gemini.google.com")=="two.example" &&
              await Via("generativelanguage.googleapis.com")=="two.example","Gemini pin covers website and API");
        await engine.Review(true,default);
        var dns=await engine.CheckAddresses(default);
        Check(dns["one.example"][2]==null && dns["two.example"][2]==true && engine.Snapshot().Switches==0,
            "direct DNS comparison respects the pin and leaves provider unchanged");
        var rows=engine.LastComparison;
        Check(rows.All(x=>x.Good==2) && rows.Count(x=>x.Sites[2].Error=="pin")==2 &&
            rows.Single(x=>x.Server=="two.example").Sites[2].Good,"pin excluded from ranking and other providers");
        var old=rows.Single(x=>x.Server=="three.example");
        await engine.Review(false,default);
        Check(engine.LastComparison.Contains(old) && ReferenceEquals(old,engine.LastComparison.Single(x=>x.Server==old.Server)),
            "untested rows keep completion timestamps");
        Check(engine.Choose("three.example") && await Via("claude.ai")=="three.example" &&
            await Via("api.gemini.google.com")=="two.example","manual selection preserves pin");
        stub.Bad.Add("two.example");
        Check(await Via("sub.gemini.google.com")=="Google","pin failure uses only opt-in public fallback");
        stub.Bad.Add("Google");
        Check(await Via("other.example")=="Cloudflare","other public provider handles outage");
        using var direct=new Engine(prefs with { Hosts=[] },false,new Journal(),stub);
        Check(await direct.Probe(default) && direct.Snapshot().Smart=="Cloudflare","Ethernet public-only mode");
        using var all=new Engine(prefs with { AiOnly=false },false,new Journal(),stub);
        await all.Answer(Wire.Query("ordinary.example"),true);
        Check(stub.Calls.Last()=="one.example","default all-domain handling preserved");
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
        await PageTests();
        await QualityTests();
        await ParityTests();
        await SocketTests();
        var r=new Recovery();
        Check(r.Check(false,true,false)==(true,1),"confirm one transient failure");
        Check(new[]{5,10,20,30,60,60}.All(n=>r.Check(false,false,true)==(false,n)),"bounded retry delay");
        Check(!r.Check(true,false,false).Active && !r.Check(false,false,false).Active && !r.Check(true,false,false).Active
            && r.Check(true,false,false).Active,"two consecutive rounds before reconnect");
        Console.WriteLine($"{passed} checks passed");
    }
}
