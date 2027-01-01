using System.Net.Sockets;

namespace UniDNS;

internal enum Phase { Off, Checking, Starting, Waiting, Active, Fallback, Recovering, Stopping, Conflict, Consent, Failure, Restore }

internal sealed class Session(Journal log)
{
    volatile Engine? engine;
    volatile Phase state;
    volatile string network = "";
    public string Network => network;
    public Phase State => state;
    public Stats? Stats => engine?.Snapshot();
    public ProviderScore[] Comparison => engine?.LastComparison ?? [];
    volatile ReviewSchedule schedule = new();
    public ReviewSchedule Schedule => schedule;
    int requested;
    volatile Task? reviewing;
    public bool Reviewing => Volatile.Read(ref requested)!=0 || reviewing is { IsCompleted:false };
    public SwitchRecord[] History => engine?.History ?? [];
    public volatile bool AutoQuality;
    public bool ManualChoice => engine?.ManualChoice==true;
    public void Choose(string server)
    {
        if (state==Phase.Active && !Reviewing) engine?.Choose(server);
    }
    public void CheckNow() => Interlocked.Exchange(ref requested,1);

    async Task CheckSites(Engine current,bool full,bool manual,CancellationToken token)
    {
        try { await current.Review(full,token,manual); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log.Log("QUALITY error="+ex.GetType().Name); }
    }

    public long Next;
    public long Started;
    public string Detail = "";

    void Set(Phase phase)
    {
        if (phase != state) log.Log($"STATE status={phase}");
        state = phase;
    }

    public async Task Run(Preferences prefs, CancellationToken token)
    {
        Set(Phase.Starting);
        GuardClient? guard = null;
        Proxy? proxy = null;
        Phase end = Phase.Off;
        try
        {
            engine = new Engine(prefs,false,log);
            proxy = new Proxy(engine,log,53,Socket.OSSupportsIPv6);
            guard = new GuardClient();
            await guard.Start(token);
            Started = Environment.TickCount64;
            Link? link = null;
            bool active = false;
            long reviewedSwitches=0, flushed=0;
            var recovery = new Recovery();
            while (!token.IsCancellationRequested)
            {
                if (!proxy.Healthy) throw new IOException("Listener failure");
                Link? now;
                try { now = Link.Current(); }
                catch (System.Net.NetworkInformation.NetworkInformationException) { now = null; }
                if (now != link)
                {
                    await guard.Sync(null);
                    Started = Environment.TickCount64;
                    network = now?.Name ?? "";
                    log.Log("NETWORK " + (now == null ? "offline" : now.Wifi ? "wifi" : "ethernet"));
                    link = now;
                    engine = new Engine(prefs,link?.Wifi == true,log);
                    Interlocked.Exchange(ref proxy.Engine,engine).Dispose();
                    recovery = new Recovery();
                    reviewedSwitches=flushed=0;
                    schedule=new();
                    active = false;
                    Next = 0;
                }
                if (link == null)
                {
                    Set(Phase.Waiting);
                    await guard.Sync(null);
                }
                else
                {
                    bool urgent = engine.NeedsProbe && active;
                    if (Environment.TickCount64 >= Next || urgent)
                    {
                        if (!active && Next == 0) Set(Phase.Checking);
                        bool ok = await engine.Probe(token);
                        token.ThrowIfCancellationRequested();
                        var result = recovery.Check(ok,active,urgent);
                        active = result.Active;
                        Next = Environment.TickCount64 + result.Seconds * 1000;
                        log.Log($"HEALTH ok={ok} next_s={result.Seconds}");
                        if (!active)
                        {
                            schedule=new();
                            Set(ok ? Phase.Recovering : Phase.Fallback);
                        }
                    }
                    long switches=engine.Snapshot().Switches;
                    if (!await guard.Sync(active ? link : null,active && switches!=flushed))
                    {
                        active = false;
                        Next = 0;
                        Set(Phase.Waiting);
                    }
                    else if (active)
                    {
                        if (guard.FlushFailed) log.Log("SWITCH windows_cache=flush_failed");
                        flushed=switches;
                        Set(Phase.Active);
                        if (reviewing is not { IsCompleted:false })
                        {
                            bool manual=Interlocked.Exchange(ref requested,0)!=0;
                            bool changed=switches!=reviewedSwitches;
                            long start=Environment.TickCount64;
                            if (manual || AutoQuality && !engine.ManualChoice && (changed || start>=schedule.Next))
                            {
                                reviewedSwitches=switches;
                                bool full=manual || start>=schedule.All;
                                schedule=schedule.After(start,full,prefs.ReviewSpeed);
                                reviewing=CheckSites(engine,full,manual,token);
                            }
                        }
                    }
                }
                await Task.Delay(2000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException e) { end = Phase.Conflict; Detail = e.SocketErrorCode.ToString(); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { end = Phase.Consent; }
        catch (Exception e) { end = Phase.Failure; Detail = e.GetType().Name; }
        finally
        {
            Set(Phase.Stopping);
            if (guard != null)
            {
                try { await guard.DisposeAsync(); }
                catch (Exception e) { end = Phase.Restore; Detail = e.GetType().Name; }
            }
            proxy?.Dispose();
            engine?.Dispose();
            if (Detail.Length > 0) log.Log("ERROR kind=" + Detail);
            Set(end);
        }
    }
}
