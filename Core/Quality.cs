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

public record ProviderScore(string Server, SiteSample[] Sites)
{
    public int Good => Sites.Count(s=>s.Good);
    public int Fast => Sites.Count(s=>s.Good && !s.Slow);
    public long Cost => Sites.Sum(s=>s.Good ? Math.Min(s.Total,4000) : 0L);
    // Fast denials must not improve the speed tie-breaker. Missing pages
    // trigger a new comparison, never a Windows adapter rollback.
    public bool Degraded => Sites.Any(s=>!s.Good || s.Slow);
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
            Publish(revision,server);
            manualChoice=true;
            slowRounds=0;
            journal.Log($"QUALITY manual={Label(server)}");
            return true;
        }
    }

    public async Task<SiteSample> Measure(string host, CancellationToken ct, string? server=null)
    {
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
        new(server,await Task.WhenAll(Preferences.Sites.Select(s=>Measure(s,ct,server))));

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
                var current=await Score(pool[0],token);
                lock (gate)
                {
                    if (revision!=observed) return;
                    slowRounds=current.Degraded ? slowRounds+1 : 0;
                    if (slowRounds<2 && current.Good>0)
                    {
                        comparison=[current,.. comparison.Where(x=>x.Server!=current.Server)];
                        return;
                    }
                }
                scores.Add(current);
            }
            foreach (var group in pool.Skip(scores.Count).Chunk(4))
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
                Publish(observed,winner.Server);
            }
        }
        finally { qualityGate.Release(); }
    }
}
