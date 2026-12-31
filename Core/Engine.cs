using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;

namespace UniDNS;

public enum Route { Public, AI, Gemini, Other }

public sealed record Preferences
{
    public bool Russian { get; set; }
    public List<VpnProfile> Profiles { get; set; } = [];
    public string Wifi { get; set; } = "Cloudflare";
    public string Ethernet { get; set; } = "Cloudflare";
    public List<string> Hosts { get; set; } = [];
    public string Pin { get; set; } = "";
    public bool Extended { get; set; }
    public bool GoogleApis { get; set; }
    public static readonly string[] Presets = ["dns.geohide.ru", "dns.malw.link", "dns.dns-ai.ru", "d.webshiftvpn.ru",
        "free.pereval.top", "dns.magicdns.ru", "xbox-dns.ru", "dns.comss.one", "dns.bezmezhau.com"];
    public static readonly string[] Sites = ["chatgpt.com", "claude.ai", "gemini.google.com"];
    static readonly string[] Ai = ["chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com", "claude.ai", "claude.com", "anthropic.com"];
    static readonly string[] Apis = ["robinfrontend-pa.googleapis.com", "proactivebackend-pa.googleapis.com",
        "assistant-s3-pa.googleapis.com", "assistantfrontend-pa.googleapis.com", "generativelanguage.googleapis.com"];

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

    public Preferences Copy()
    {
        var hosts = Hosts.Select(Normalize).Distinct().Take(8).ToList();
        return this with { Profiles = Profiles.Where(p=>VpnProfile.ValidId(p.Id)).DistinctBy(p=>p.Id).Take(8).Select(p=>p with { Label=VpnProfile.Caption(p.Label) }).ToList(), Hosts = hosts, Pin = hosts.Contains(Pin) ? Pin : "", Extended = Extended && hosts.Contains(Pin),
            Wifi = Wifi == "Google" ? Wifi : "Cloudflare", Ethernet = Ethernet == "Google" ? Ethernet : "Cloudflare" };
    }

    public Route Group(string host)
    {
        bool Match(string name) => host == name || host.EndsWith("." + name, StringComparison.Ordinal);
        if (Match(Sites[2]) || GoogleApis && Apis.Contains(host)) return Route.Gemini;
        if (Ai.Any(Match)) return Route.AI;
        return Extended && Pin.Length > 0 ? Route.Other : Route.Public;
    }

    public string[] Smart(Route group) => group switch
    {
        Route.Public => [],
        Route.Gemini or Route.Other when Pin.Length > 0 => [Pin],
        _ => Hosts.ToArray()
    };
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
            Log($"START UniDNS-PC=0.2.0-alpha domains={names}");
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
    public long Until, LastSuccess = -1, LastFailure;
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
            LastFailure = now;
            Until = now + Math.Min(300000, 5000 << Math.Min(Streak++, 6));
        }
    }
    public int Timeout(bool wifi) => Math.Clamp((int)(Good < 3 ? (wifi ? 3900 : 2800) : Latency * 3 + 1000)
        + Streak * 600, wifi ? 3000 : 2000, 6000);
    public double Score => (Good + 1.0) / (Good + Bad + 2) * 100 - Latency / 100 - Streak * 15;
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
        return (true, successes >= 4 ? 180 : 60);
    }
}

public record Outcome(string Server, byte[] Data, Reply Reply, bool Cached = false);
public record Stats(long Requests, long Errors, long Hits, long Merged, long Switches, long Ms,
    string Public, string Smart, string[] Ratings);

public sealed class Engine : IDisposable
{
    readonly Preferences settings;
    readonly string[] ordinary;
    readonly bool wifi;
    readonly ITransport transport;
    readonly Journal journal;
    readonly Func<long> clock;
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<(Route, string), Rating> ratings = new();
    readonly Dictionary<Route, string> last = new();
    readonly Dictionary<(string, string), (long Time, Outcome Answer)> cache = new();
    readonly ConcurrentDictionary<string, Lazy<Task<Outcome?>>> pending = new();
    readonly object gate = new();
    long requests, errors, hits, merged, switches, elapsed;
    int urgent;
    public bool NeedsProbe => Interlocked.Exchange(ref urgent, 0) != 0;

    public Engine(Preferences config, bool wifi, Journal log, ITransport? transport = null, Func<long>? clock = null)
    {
        settings = config.Copy();
        this.wifi = wifi;
        ordinary = (wifi ? settings.Wifi : settings.Ethernet) == "Google" ? ["Google", "Cloudflare"] : ["Cloudflare", "Google"];
        this.transport = transport ?? new Transport();
        this.clock = clock ?? (() => Environment.TickCount64);
        journal = log;
    }

    string Label(string provider) => ordinary.Contains(provider) || Preferences.Presets.Contains(provider)
        ? provider : "custom-" + (settings.Hosts.IndexOf(provider) + 1);

    Rating Get(Route route, string name)
    {
        if (!ratings.TryGetValue((route, name), out var r)) ratings[(route, name)] = r = new();
        return r;
    }

    string[] Order(Route route, string[] servers)
    {
        lock (gate)
        {
            long now = clock();
            var ready = servers.Where(h => Get(route, h).Until <= now).ToList();
            if (ready.Count > 1 && Get(route, ready[0]) is { Streak: >= 2 } first && now - first.LastFailure < 60000)
            {
                var best = ready.Skip(1).Where(h => Get(route,h).Good > 0 && Get(route,h).Streak == 0)
                    .OrderByDescending(h => Get(route,h).Score).FirstOrDefault();
                if (best != null) { ready.Remove(best); ready.Insert(0, best); }
            }
            return ready.ToArray();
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

    async Task<Outcome?> Try(string server, byte[] b, Question q, Route route, string? key,
        bool probe, bool test, CancellationToken token)
    {
        long start = clock();
        string tag = $"group={route} type={q.Type} resolver={Label(server)} origin={(test ? "test" : probe ? "health" : "device")}";
        if (Cached(server, key, b) is { } hit)
        {
            journal.Log(tag + " cache=hit", q.Name);
            return hit;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (gate) limit.CancelAfter(!ordinary.Contains(server) ? 5500 : test ? 4500 : Get(route, server).Timeout(wifi));
        try
        {
            var bytes = await transport.Exchange(server, b, limit.Token).ConfigureAwait(false);
            var reply = Wire.Validate(b, q, bytes);
            if (probe && (reply.Rcode != 0 || !reply.Addresses.Any(Wire.Public))) throw new InvalidDataException();
            if (route is Route.AI or Route.Gemini && (reply.Rcode == 3 || q.Type == 1 && reply.Addresses.Count == 0 && !reply.Alias))
            {
                journal.Log(tag + " reject=no_address", q.Name);
                return null;
            }
            var result = new Outcome(server, bytes, reply);
            lock (gate)
            {
                if (!test) Get(route,server).Update(start, clock(), true);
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
            if (!test) lock (gate) Get(route, server).Update(start, clock(), false);
            journal.Log($"{tag} error={(ex is OperationCanceledException ? "timeout" : ex.GetType().Name)} ms={clock()-start}", q.Name);
            return null;
        }
    }

    void Publish(Route route, string server)
    {
        lock (gate)
        {
            if (last.TryGetValue(route, out var before) && before != server)
            {
                switches++;
                journal.Log($"SWITCH group={route} from={Label(before)} to={Label(server)}");
            }
            last[route] = server;
        }
    }

    async Task<Outcome?> Resolve(byte[] b, Question q, string? key, bool test, CancellationToken ct)
    {
        long start = clock();
        Route group = settings.Group(q.Name);
        foreach (var route in group == Route.Public ? new[] { group } : new[] { group, Route.Public })
        {
            string[] pool = route == Route.Public ? ordinary : settings.Smart(route);
            bool first = true;
            foreach (var server in test ? pool : Order(route, pool))
            {
                ct.ThrowIfCancellationRequested();
                if (!first && clock() - start >= (route == Route.Public ? 9000 : 6000)) break;
                first = false;
                var result = await Try(server, b, q, route, key, false, test, ct);
                if (result == null) continue;
                if (!test) Publish(route, server);
                return result;
            }
            if (route != Route.Public && pool.Length > 0) journal.Log($"FALLBACK group={route} public=true", q.Name);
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
            if (result == null) { errors++; Interlocked.Exchange(ref urgent,1); }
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
        var query = Wire.Query("example.com");
        var q = Wire.Request(query);
        var answers = await Task.WhenAll(ordinary.Select(s => Try(s,query,q,Route.Public,null,true,false,ct)));
        var ok = answers.FirstOrDefault(x => x != null);
        if (ok != null) Publish(Route.Public, ok.Server);
        return ok != null;
    }

    public async Task<bool> TestHost(string host, CancellationToken ct)
    {
        var b = Wire.Query("example.com");
        return await Try(Preferences.Normalize(host),b,Wire.Request(b),Route.AI,null,true,true,ct) != null;
    }

    public async Task<string> CheckSite(string host, CancellationToken ct)
    {
        if (!Preferences.Sites.Contains(host)) throw new ArgumentException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(14000);
        var b = Wire.Query(host);
        string via = "";
        try
        {
            var answer = await Resolve(b,Wire.Request(b),null,true,limit.Token);
            if (answer == null) return "DNS ×";
            via = answer.Server;
            int code = await Transport.Website(host, answer.Reply.Addresses, limit.Token);
            journal.Log($"HTTPS site={host} via={Label(via)} code={code}");
            return $"HTTP {code} · {via}";
        }
        catch (Exception ex)
        {
            journal.Log($"HTTPS site={host} error={ex.GetType().Name}");
            return "× " + via;
        }
    }

    public Stats Snapshot()
    {
        lock (gate) return new(requests,errors,hits,merged,switches,elapsed/Math.Max(1,requests-errors),
            last.GetValueOrDefault(Route.Public,"—"), last.GetValueOrDefault(Route.AI, last.GetValueOrDefault(Route.Gemini,"—")),
            ratings.Select(x => $"{x.Key.Item1} · {x.Key.Item2}    {x.Value.Good}/{x.Value.Good+x.Value.Bad}    {x.Value.Latency:F0} ms").ToArray());
    }
    public void Dispose() { lifetime.Cancel(); transport.Dispose(); }
}
