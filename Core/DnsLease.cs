using System.Net;

namespace UniDNS;

public readonly record struct Binding(Guid Id, bool V6)
{
    public string Local => V6 ? "::1" : "127.0.0.1";
}

public interface IAdapterStore
{
    string? Read(Binding binding);
    void Write(Binding binding, string servers);
    Dictionary<Binding, string> Load();
    void Save(Dictionary<Binding, string> values);
}

// Journal first, then write. Only undo changes if the adapter is still ours.
public sealed class DnsLease(IAdapterStore store)
{
    readonly Dictionary<Binding, string> saved = store.Load();

    public void Acquire(IEnumerable<Binding> desired)
    {
        var next = desired.ToHashSet();
        if (next.Count == 0) throw new InvalidOperationException("No interface");
        try
        {
            Restore(next);
            foreach (var b in next)
            {
                string before = store.Read(b) ?? throw new IOException("Adapter missing");
                if (saved.ContainsKey(b))
                {
                    if (before != b.Local) throw new InvalidOperationException("External DNS change");
                    continue;
                }
                if (before.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                    .Any(ip => !IPAddress.TryParse(ip, out var address) || IPAddress.IsLoopback(address)))
                    throw new InvalidOperationException("Conflicting DNS");
                saved.Add(b,before);
                store.Save(saved);
                store.Write(b,b.Local);
                if (store.Read(b) != b.Local) throw new IOException("DNS verification failed");
            }
        }
        catch { Restore(); throw; }
    }

    public void Restore(HashSet<Binding>? keep = null)
    {
        var failures = new List<Exception>();
        foreach (var (b, original) in saved.ToArray())
        {
            if (keep?.Contains(b) == true) continue;
            try
            {
                var current = store.Read(b);
                if (current == null) throw new IOException("Adapter missing");
                if (current == b.Local)
                {
                    store.Write(b,original);
                    if (store.Read(b) != original) throw new IOException("Restore verification failed");
                }
                saved.Remove(b);
                store.Save(saved);
            }
            catch (Exception e) { failures.Add(e); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }
}
