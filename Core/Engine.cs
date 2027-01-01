using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;

namespace UniDNS;

public sealed record Preferences
{
    public bool AutoQuality { get; set; } = true;
    public int ReviewSpeed { get; set; } = 1;
    public bool Light { get; set; }
    public bool AiOnly { get; set; }
    public bool GoogleWifi { get; set; }
    public bool GoogleEthernet { get; set; }
    public string GeminiHost { get; set; } = "";
    public bool Russian { get; set; }
    public List<string> Hosts { get; set; } = Presets.Take(4).ToList();
    public static readonly string[] Presets = ["dns.geohide.ru", "dns.malw.link", "dns.dns-ai.ru", "d.webshiftvpn.ru",
        "free.pereval.top", "dns.magicdns.ru", "xbox-dns.ru", "dns.comss.one", "dns.bezmezhau.com"];
    public static readonly string[] Sites = ["chatgpt.com", "claude.ai", "gemini.google.com"];
    public static string Normalize(string input)
    {
        string h = input.ToLowerInvariant().Trim();
        if (h.StartsWith("tls://")) h = h[6..];
        if (h.EndsWith(":853")) h = h[..^4];
        if (h.EndsWith('.')) h = h[..^1];
        if (h.Length is < 3 or > 253 || !h.Contains('.') || IPAddress.TryParse(h, out _) ||
            !h.Split('.').Last().Any(char.IsAsciiLetter) ||
            h.Split('.').Any(x => !Regex.IsMatch(x, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z")))
            throw new FormatException();
        return h;
    }

    public static Preferences Upgrade(Preferences previous)
    {
        var old = previous.Copy();
        if (old.Hosts.Count==0) return new() { Russian=old.Russian };
        // Preserve the saved list. Prefer the known Android choice when present.
        if (old.Hosts.Remove(Presets[0])) old.Hosts.Insert(0,Presets[0]);
        return old;
    }

    public Preferences Copy()
    {
        var hosts=Hosts.Select(Normalize).Distinct().Take(8).ToList();
        return this with { ReviewSpeed=ReviewSpeed is >=0 and <=2 ? ReviewSpeed : 1, Hosts=hosts, GeminiHost=hosts.Contains(GeminiHost) ? GeminiHost : "" };
    }
}

public sealed class Journal
{
    readonly Queue<string> lines = new();
    long until;
    bool domains;
    public bool Recording { get { lock (lines) return until > Environment.TickCount64; } }
    public void Start(bool names)
    {
        lock (lines)
        {
            lines.Clear();
            domains = names;
            until = Environment.TickCount64 + 600000;
            Log($"START UniDNS-PC=0.4.0-alpha domains={names}");
        }
    }
    public void Stop() { lock (lines) { Log("STOP"); until = 0; } }
    public void Clear() { lock (lines) { until = 0; lines.Clear(); } }
    public void Log(string text, string? target = null)
    {
        lock (lines)
        {
            if (!Recording) return;
            if (lines.Count >= 2500) lines.Dequeue();
            string suffix = target == null ? "" : " target=" + (domains ? target : "hidden");
            lines.Enqueue($"{DateTime.UtcNow:O} {text}{suffix}");
        }
    }
    public string Snapshot(int count = 2500)
    {
        lock (lines) return string.Join(Environment.NewLine,lines.TakeLast(count));
    }
}

public sealed class Rating
{
    public long Until, LastSuccess = -1;
    public int Good, Bad, Streak;
    public double Latency;
    public void Update(long started, long now, bool ok)
    {
        if (ok)
        {
            Latency = Good++ == 0 ? now - started : .75 * Latency + .25 * (now - started);
            Streak = 0;
            Until = 0;
            LastSuccess = now;
        }
        else
        {
            Bad++;
            if (LastSuccess > started || Until > now) return;
            Until = now + Math.Min(300000, 5000 << Math.Min(Streak++, 6));
        }
    }
    public int Timeout(bool wifi) => Math.Clamp((int)(Good < 3 ? (wifi ? 3900 : 2800) : Latency * 3 + 1000)
        + Streak * 600, wifi ? 3000 : 2000, 6000);
}

public sealed class Recovery
{
    int failures, successes;
    bool suspended;
    public (bool Active, int Seconds) Check(bool good, bool active, bool urgent)
    {
        if (!good)
        {
            successes = 0;
            if (active && !urgent && failures == 0) { failures++; return (true, 1); }
            if (!suspended) failures = 0;
            suspended = true;
            return (false, new[] {5, 10, 20, 30, 60}[Math.Min(failures++, 4)]);
        }
        if (++successes < 2 && suspended) return (false, 3);
        suspended = false;
        failures = 0;
        return (true, successes >= 4 ? 60 : 30);
    }
}

public enum SwitchReason { Failover, Comparison, Manual }
public record SwitchRecord(string From, string To, SwitchReason Reason, DateTimeOffset At);
public record Outcome(string Server, byte[] Data, Reply Reply, bool Cached = false);
public record Stats(long Requests, long Errors, long Hits, long Merged, long Switches, long Ms,
    string Smart, string[] Ratings);

public sealed partial class Engine : IDisposable
{
    readonly string[] servers;
    readonly string[] publicDns;
    readonly string pin;
    readonly bool aiOnly;
    static readonly string[] aiDomains=["chatgpt.com","openai.com","oaistatic.com","oaiusercontent.com",
        "anthropic.com","claude.ai","claude.com","gemini.google.com"];
    static bool Matches(string name,string host) => name==host || name.EndsWith("."+host,StringComparison.Ordinal);
    static bool Gemini(string name) => Matches(name,"gemini.google.com") || name is
        "generativelanguage.googleapis.com" or "robinfrontend-pa.googleapis.com" or
        "proactivebackend-pa.googleapis.com" or "assistant-s3-pa.googleapis.com" or "assistantfrontend-pa.googleapis.com";
    readonly bool wifi;
    readonly ITransport transport;
    readonly Journal journal;
    readonly Func<long> clock;
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<string, Rating> ratings = new();
    string? selected;
    long revision;
    readonly Dictionary<(string, string), (long Time, Outcome Answer)> cache = new();
    readonly ConcurrentDictionary<string, Lazy<Task<Outcome?>>> pending = new();
    readonly object gate = new();
    long requests, errors, hits, merged, switches, elapsed;
    int urgent;
    public bool NeedsProbe => Interlocked.Exchange(ref urgent, 0) != 0;

    public Engine(Preferences config, bool wifi, Journal log, ITransport? transport = null, Func<long>? clock = null,
        Func<string,IEnumerable<IPAddress>,CancellationToken,Task<WebResult>>? website = null)
    {
        var settings=config.Copy();
        aiOnly=settings.AiOnly;
        pin=settings.GeminiHost;
        publicDns=(wifi ? settings.GoogleWifi : settings.GoogleEthernet) ? ["Google","Cloudflare"] : ["Cloudflare","Google"];
        servers = settings.Hosts.Count==0 && aiOnly ? publicDns : settings.Hosts.ToArray();
        this.wifi = wifi;
        this.website = website ?? Transport.Website;
        this.transport = transport ?? new Transport();
        this.clock = clock ?? (() => Environment.TickCount64);
        journal = log;
    }

    string Label(string provider) => provider is "Cloudflare" or "Google" || Preferences.Presets.Contains(provider)
        ? provider : "custom-" + (Array.IndexOf(servers,provider) + 1);

    Rating Get(string name)
    {
        if (!ratings.TryGetValue(name,out var r)) ratings[name] = r = new();
        return r;
    }

    // Rotate the shared queue independently of pins and optional public routing.
    (long Revision,string[] Pool) Order(bool probe)
    {
        lock (gate)
        {
            long now = clock();
            int index=selected==null ? 0 : Array.IndexOf(servers,selected);
            var pool=servers.Skip(index).Concat(servers.Take(index));
            // Keep failed site checks behind other backups for this session.
            return (revision,pool.Where(h=>probe || h==selected || Get(h).Until<=now)
                .OrderBy(h=>h!=selected && LastComparison.Any(x=>x.Server==h && x.Good==0)).ToArray());
        }
    }

    Outcome? Cached(string server, string? key, byte[] request)
    {
        if (key == null) return null;
        lock (gate)
        {
            if (!cache.TryGetValue((server,key), out var entry)) return null;
            long age = clock() - entry.Time;
            var result = entry.Answer;
            if (age < 0 || age >= 300000 || result.Reply.Ttls.Any(t => t.Value * 1000L <= age))
            {
                cache.Remove((server, key));
                return null;
            }
            var data = result.Data.ToArray();
            foreach (var t in result.Reply.Ttls)
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(t.Offset), (uint)((t.Value * 1000L - age) / 1000));
            request.AsSpan(0,2).CopyTo(data);
            return result with { Data = data, Cached = true };
        }
    }

    async Task<Outcome?> Try(string server, byte[] b, Question q, string? key,
        bool probe, bool test, CancellationToken token)
    {
        long start = clock();
        string tag = $"type={q.Type} resolver={Label(server)} origin={(test ? "test" : probe ? "health" : "device")}";
        if (Cached(server, key, b) is { } hit)
        {
            journal.Log(tag + " cache=hit", q.Name);
            return hit;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (gate) limit.CancelAfter(probe || test ? 5500 : Get(server).Timeout(wifi));
        try
        {
            var bytes = await transport.Exchange(server, b, limit.Token).ConfigureAwait(false);
            var reply = Wire.Validate(b, q, bytes);
            if (probe && (reply.Rcode != 0 || !reply.Addresses.Any(Wire.Public))) throw new InvalidDataException();
            var result = new Outcome(server, bytes, reply);
            lock (gate)
            {
                if (!test) Get(server).Update(start, clock(), true);
                if (key != null && reply.Ttls.Count > 0 && reply.Ttls.All(t => t.Value > 0))
                {
                    if (cache.Count >= 256) cache.Remove(cache.MinBy(pair => pair.Value.Time).Key);
                    cache[(server,key)] = (clock(),result);
                }
            }
            journal.Log($"{tag} rcode={reply.Rcode} ms={clock()-start}", q.Name);
            return result;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            if (!test)
            {
                lock (gate)
                {
                    if (probe || server!=selected && (q.Type is 1 or 28)) Get(server).Update(start,clock(),false);
                    else Get(server).Bad++;
                    if (!probe && server==selected && (q.Type is 1 or 28))
                        Interlocked.Exchange(ref urgent,1);
                }
            }
            journal.Log($"{tag} error={(ex is OperationCanceledException ? "timeout" : ex.GetType().Name)} ms={clock()-start}", q.Name);
            return null;
        }
    }

    readonly Queue<SwitchRecord> history = new();
    public SwitchRecord[] History { get { lock (gate) return history.Reverse().ToArray(); } }

    void Publish(long observed, string server, SwitchReason reason=SwitchReason.Failover)
    {
        lock (gate)
        {
            // A late answer from an earlier request cannot undo a switch.
            if (observed!=revision || selected==server) return;
            if (selected!=null)
            {
                switches++;
                history.Enqueue(new(selected,server,reason,DateTimeOffset.Now));
                if (history.Count>20) history.Dequeue();
                journal.Log($"SWITCH from={Label(selected)} to={Label(server)} reason={reason}");
            }
            cache.Clear();
            manualChoice=false;
            selected=server;
            revision++;
        }
    }

    async Task<Outcome?> Resolve(byte[] b, Question q, string? key, bool test, CancellationToken ct)
    {
        var (observed,pool)=Order(test);
        bool pinned=pin!="" && Gemini(q.Name);
        bool separate=aiOnly && servers!=publicDns;
        bool ordinary=separate && !Gemini(q.Name) && !aiDomains.Any(h=>Matches(q.Name,h));
        if (pinned) pool=[pin];
        if (separate)
        {
            // Demote a failed public provider during its cooldown. Keep a last
            // resort in case both endpoints were down on the previous query.
            string[] backups;
            lock (gate) backups=publicDns.OrderBy(s=>Get(s).Until>clock()).ToArray();
            pool=ordinary ? backups : [..pool,..backups];
        }
        long start=clock();
        foreach (var server in pool)
        {
            ct.ThrowIfCancellationRequested();
            if (!test && clock()-start>=6000 && !(separate && server==pool[^2])) break;
            var result=await Try(server,b,q,key,false,test,ct);
            if (result==null) continue;
            if (ordinary || pinned || separate && publicDns.Contains(server)) return result;
            // Retry this request immediately but only change the entire PC after
            // an independent A probe. HTTPS/SVCB errors can be record-specific.
            if (!test)
            {
                lock (gate)
                {
                    if (selected==null) Publish(observed,server);
                    else if (server!=selected) journal.Log($"RETRY type={q.Type} via={Label(server)}",q.Name);
                }
            }
            return result;
        }
        return null;
    }

    public async Task<byte[]> Answer(byte[] b, bool udp)
    {
        var q = Wire.Request(b);
        long start = clock();
        string? key = q.Simple ? Convert.ToBase64String(b, 2, b.Length - 2) : null;
        Outcome? result;
        if (key != null)
        {
            var work = new Lazy<Task<Outcome?>>(() => Resolve(b,q,key,false,lifetime.Token));
            var shared = pending.GetOrAdd(key, work);
            if (shared != work) lock (gate) merged++;
            try { result = await shared.Value; }
            finally { pending.TryRemove(new KeyValuePair<string, Lazy<Task<Outcome?>>>(key, shared)); }
        }
        else result = await Resolve(b,q,null,false,lifetime.Token);
        lock (gate)
        {
            requests++;
            if (result == null) { errors++; if (q.Type is 1 or 28) Interlocked.Exchange(ref urgent,1); }
            else { elapsed += clock()-start; if (result.Cached) hits++; }
        }
        if (result == null) return Wire.Error(b,q);
        if (udp && result.Data.Length > q.UdpSize) return Wire.Error(b,q,true);
        var response = result.Data.ToArray();
        b.AsSpan(0,2).CopyTo(response);
        return response;
    }

    public async Task<bool> Probe(CancellationToken ct)
    {
        var (observed,pool)=Order(true);
        if (pool.Length==0) return false;
        var query=Wire.Query("example.com");
        var q=Wire.Request(query);
        // Keep the normal case at one probe. Check remaining candidates
        // concurrently on failure, then choose in priority order. This also
        // bounds the delay between heartbeats to the elevated recovery guard.
        // In selective mode normal browsing must have a working public path.
        var ordinary=aiOnly && servers!=publicDns
            ? Task.WhenAll(publicDns.Select(s=>Try(s,query,q,null,true,false,ct))) : null;
        var ok=await Try(pool[0],query,q,null,true,false,ct);
        if (ok==null)
        {
            var rest=await Task.WhenAll(pool.Skip(1).Select(s=>Try(s,query,q,null,true,false,ct)));
            ok=rest.FirstOrDefault(answer=>answer!=null);
        }
        if (ordinary!=null && !(await ordinary).Any(x=>x!=null)) return false;
        if (ok!=null) Publish(observed,ok.Server);
        return ok!=null;
    }

    public async Task<bool> TestHost(string host, CancellationToken ct)
    {
        var b = Wire.Query("example.com");
        return await Try(Preferences.Normalize(host),b,Wire.Request(b),null,true,true,ct) != null;
    }

    public Stats Snapshot()
    {
        lock (gate) return new(requests,errors,hits,merged,switches,elapsed/Math.Max(1,requests-errors),
            selected ?? "—",
            ratings.Select(x => $"{x.Key}    {x.Value.Good}/{x.Value.Good+x.Value.Bad}    {x.Value.Latency:F0} ms").ToArray());
    }
    public void Dispose() { lifetime.Cancel(); transport.Dispose(); }
}
