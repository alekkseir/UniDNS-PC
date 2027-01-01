using System.Net;

namespace UniDNS;

public record SiteSample(string Server, string Host, int Code, long DnsMs, long WebMs, string? Error)
{
    public long Total => DnsMs + WebMs;
    public bool Good => Code==200 && Error==null;
    public bool Slow => Total>=2500 || Code==0;
    public string Summary(bool ru)
    {
        string unit=ru?"мс":"ms";
        string status=Error switch
        {
            "region" => ru?"Регион":"Region",
            "blocked" => ru?"Отказ":"Blocked",
            "redirect" => ru?$"Переход {Code}":$"Redirect {Code}",
            "empty" => ru?"Пустой ответ":"Empty",
            "unknown" => ru?"Неясно":"Unknown",
            "timeout" => ru?"Тайм-аут":"Timeout",
            "dns" => ru?"Ошибка DNS":"DNS error",
            "https" => ru?"Ошибка HTTPS":"HTTPS error",
            _ => $"HTTP {Code}"
        };
        return $"{status} · {Total} {unit}";
    }
}

public sealed record ReviewSchedule(long Active=0,long All=0)
{
    public long Next => Math.Min(Active,All);
    public static (int Active,int All) Minutes(int speed) => speed switch
    {
        0 => (1,3), 2 => (5,15), _ => (2,5)
    };
    public ReviewSchedule After(long start,bool full,int speed=1)
    {
        var minutes=Minutes(speed);
        return new(start+minutes.Active*60000,full ? start+minutes.All*60000 : All);
    }
}

public record ProviderScore(string Server, SiteSample[] Sites, bool Pinned=false)
{
    public DateTimeOffset Updated { get; } = DateTimeOffset.Now;
    IEnumerable<SiteSample> Ranked => Sites.Where(s=>!Pinned || s.Host!="gemini.google.com");
    public int Good => Ranked.Count(s=>s.Good);
    public int Fast => Ranked.Count(s=>s.Good && !s.Slow);
    public long Cost => Ranked.Sum(s=>s.Good ? Math.Min(s.Total,4000) : 0L);
    // Fast denials must not improve the speed tie-breaker. Missing pages
    // trigger a new comparison, never a Windows adapter rollback.
    public bool Degraded => Ranked.Any(s=>!s.Good || s.Slow);
    public static ProviderScore? Alternative(ProviderScore[] scores,SiteSample current,string pin,
        DateTimeOffset now,int speed)
    {
        if (pin!="" && current.Host=="gemini.google.com") return null;
        var oldest=now.AddMinutes(-ReviewSchedule.Minutes(speed).All);
        return scores.Where(x=>x.Server!=current.Server && x.Updated>=oldest && x.Updated<=now)
            .Where(x=>x.Sites.Any(s=>s.Host==current.Host && s.Good && (!current.Good || s.Total<current.Total)))
            .OrderByDescending(x=>x.Good).ThenBy(x=>x.Sites.First(s=>s.Host==current.Host).Total).FirstOrDefault();
    }

    public static ProviderScore Best(ProviderScore current, IEnumerable<ProviderScore> candidates)
    {
        var top=candidates.Prepend(current).OrderByDescending(x=>x.Good)
            .ThenByDescending(x=>x.Fast).ThenBy(x=>x.Cost).First();
        if (top.Good==0) return current;
        if (top.Good>current.Good || top.Fast>current.Fast) return top;
        // Avoid churn for small timing differences on an otherwise similar route.
        return current.Cost-top.Cost>=500 && top.Cost*5<=current.Cost*4 ? top : current;
    }
}

public sealed partial class Engine
{
    readonly Func<string,IEnumerable<IPAddress>,CancellationToken,Task<WebResult>> website;
    readonly SemaphoreSlim qualityGate=new(1,1);
    int slowRounds;
    volatile ProviderScore[] comparison=[];
    public ProviderScore[] LastComparison => comparison;

    volatile bool manualChoice;
    public bool ManualChoice => manualChoice;

    public bool Choose(string server)
    {
        lock (gate)
        {
            if (selected==null || selected==server || !servers.Contains(server) ||
                !comparison.Any(x=>x.Server==server && x.Sites.Any(s=>s.Code>0))) return false;
            Publish(revision,server,SwitchReason.Manual);
            manualChoice=true;
            slowRounds=0;
            journal.Log($"QUALITY manual={Label(server)}");
            return true;
        }
    }

    public async Task<SiteSample> Measure(string host, CancellationToken ct, string? server=null)
    {
        if (pin!="" && host=="gemini.google.com")
        {
            if (server!=null && server!=pin) return new(server,host,0,0,0,"pin");
            server=pin;
        }
        if (!Preferences.Sites.Contains(host) || server!=null && !servers.Contains(server))
            throw new ArgumentException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        limit.CancelAfter(4000);
        var b=Wire.Query(host);
        string via=server ?? "";
        long start=clock(), webStart=-1;
        SiteSample Finish(int code,string? error)
        {
            long now=clock();
            var sample=new SiteSample(via,host,code,(webStart<0?now:webStart)-start,webStart<0?0:now-webStart,error);
            journal.Log($"HTTPS site={host} via={(via==""?"none":Label(via))} code={code} dns_ms={sample.DnsMs} https_ms={sample.WebMs} result={error??"reply"}");
            return sample;
        }
        try
        {
            var answer=server==null
                ? await Resolve(b,Wire.Request(b),null,true,limit.Token)
                : await Try(server,b,Wire.Request(b),null,false,true,limit.Token);
            if (answer==null) return Finish(0,"dns");
            via=answer.Server;
            if (!answer.Reply.Addresses.Any(Wire.Public)) return Finish(0,"dns");
            webStart=clock();
            var web=await website(host,answer.Reply.Addresses,limit.Token);
            return Finish(web.Code,web.Reason);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            lifetime.Token.ThrowIfCancellationRequested();
            return Finish(0,ex is OperationCanceledException ? "timeout" : webStart<0 ? "dns":"https");
        }
    }

    async Task<ProviderScore> Score(string server,CancellationToken ct) =>
        new(server,await Task.WhenAll(Preferences.Sites.Select(s=>Measure(s,ct,server))),pin!="");

    // Query only the named resolver, without visiting the website or touching ratings.
    public async Task<Dictionary<string,bool?[]>> CheckAddresses(CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        async Task<bool?> Direct(string server,string site)
        {
            if (pin!="" && site=="gemini.google.com" && server!=pin) return null;
            var query=Wire.Query(site);
            var outcome=await Try(server,query,Wire.Request(query),null,false,true,limit.Token);
            return outcome is {Reply.Rcode:0} && outcome.Reply.Addresses.Any(Wire.Public);
        }
        var rows=new Dictionary<string,bool?[]>();
        foreach (var group in servers.Chunk(4))
        {
            var results=await Task.WhenAll(group.Select(async s=>
                (s,sites:await Task.WhenAll(Preferences.Sites.Select(site=>Direct(s,site))))));
            foreach (var result in results) rows.Add(result.s,result.sites);
        }
        return rows;
    }

    // Called on request or when the user confirms automatic site checks.
    public async Task Review(bool full,CancellationToken ct,bool userRequested=false)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        var token=linked.Token;
        if (!await qualityGate.WaitAsync(0,token)) return;
        try
        {
            long observed;
            string[] pool;
            lock (gate)
            {
                if (manualChoice && !userRequested) return;
                if (userRequested) manualChoice=false;
                (observed,pool)=Order(true);
            }
            if (pool.Length==0) return;
            var scores=new List<ProviderScore>();
            if (!full)
            {
                var active=await Task.WhenAll(pool.Where(s=>s==pool[0] || s==pin).Select(s=>Score(s,token)));
                var current=active[0];
                lock (gate)
                {
                    if (revision!=observed) return;
                    slowRounds=current.Degraded ? slowRounds+1 : 0;
                    if (slowRounds<2 && current.Good>0)
                    {
                        comparison=[..active,..comparison.Where(x=>x.Server!=current.Server && x.Server!=pin)];
                        return;
                    }
                }
                scores.AddRange(active);
            }
            foreach (var group in pool.Except(scores.Select(x=>x.Server)).Chunk(4))
                scores.AddRange(await Task.WhenAll(group.Select(s=>Score(s,token))));
            token.ThrowIfCancellationRequested();
            var winner=ProviderScore.Best(scores[0],scores.Skip(1));
            lock (gate)
            {
                if (revision!=observed) return;
                slowRounds=0;
                comparison=scores.ToArray();
                if (winner.Server==selected || winner.Good==0) return;
                journal.Log($"QUALITY selected={Label(winner.Server)} good={winner.Good} fast={winner.Fast}");
                Publish(observed,winner.Server,SwitchReason.Comparison);
            }
        }
        finally { qualityGate.Release(); }
    }
}
