using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;

namespace UniDNS;

public interface ITransport : IDisposable
{
    Task<byte[]> Exchange(string server, byte[] request, CancellationToken token);
}

// The system resolver points at us while connected. Never use it to bootstrap
// the encrypted endpoints. TLS still verifies the original DNS hostname.
public sealed class Transport : ITransport
{
    readonly ConcurrentDictionary<string, (long Until, IPAddress[] IPs)> bootstrap = new();
    readonly Dictionary<string, HttpClient> clients = new()
    {
        ["Cloudflare"] = Client("cloudflare-dns.com", [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("1.0.0.1")]),
        ["Google"] = Client("dns.google", [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4")])
    };

    static HttpClient Client(string host, IPAddress[] ips)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3), MaxConnectionsPerServer = 12,
            ConnectCallback = async (ctx, ct) =>
            {
                if (!host.Equals(ctx.DnsEndPoint.Host, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(ips, 443, ct);
                    return new NetworkStream(socket, true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        return new(handler) { BaseAddress = new Uri($"https://{host}/"), MaxResponseContentBufferSize = 65535 };
    }

    async Task<byte[]> Doh(string provider, byte[] request, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, "dns-query")
        {
            Content = new ByteArrayContent(request),
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        msg.Headers.Accept.ParseAdd("application/dns-message");
        using var response = await clients[provider].SendAsync(msg, ct);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "application/dns-message")
            throw new InvalidDataException();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    async Task<IPAddress[]> Bootstrap(string host, CancellationToken ct)
    {
        if (bootstrap.TryGetValue(host, out var item) && item.Until > Environment.TickCount64) return item.IPs;
        foreach (var provider in clients.Keys)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(2000);
                var q = Wire.Query(host);
                var reply = Wire.Validate(q, Wire.Request(q), await Doh(provider, q, timeout.Token));
                var ips = reply.Addresses.Where(Wire.Public).Distinct().Take(2).ToArray();
                if (ips.Length == 0 || reply.Rcode != 0) continue;
                long ttl = Math.Min(300, reply.Ttls.MinBy(x => x.Value).Value);
                if (ttl > 0) bootstrap[host] = (Environment.TickCount64 + ttl * 1000, ips);
                return ips;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        throw new IOException("Bootstrap failed");
    }

    public async Task<byte[]> Exchange(string server, byte[] request, CancellationToken token)
    {
        if (clients.ContainsKey(server)) return await Doh(server, request, token);
        var ips = await Bootstrap(server, token);
        using var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(ips, 853, token);
            using var tls = new SslStream(tcp.GetStream());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = server }, token);
            return await Framing.Send(tls, request, token);
        }
        catch { bootstrap.TryRemove(server, out _); throw; }
    }

    public static async Task<int> Website(string host, IEnumerable<IPAddress> addresses, CancellationToken ct)
    {
        var ips = addresses.Where(Wire.Public).ToArray();
        if (ips.Length == 0) throw new InvalidDataException();
        using var client = Client(host, ips);
        using var request = new HttpRequestMessage(HttpMethod.Head, "/");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        return (int)response.StatusCode;
    }

    public void Dispose()
    {
        foreach (var client in clients.Values) client.Dispose();
    }
}

public static class Framing
{
    public static async Task Write(Stream stream, byte[] data, CancellationToken ct)
    {
        var buf = new byte[2 + data.Length];
        Wire.Write(buf, 0, checked((ushort)data.Length));
        data.CopyTo(buf, 2);
        await stream.WriteAsync(buf, ct);
    }

    public static async Task<byte[]> Read(Stream stream, CancellationToken ct)
    {
        var buf = new byte[2];
        await stream.ReadExactlyAsync(buf, ct);
        var result = new byte[buf[0] * 256 + buf[1]];
        await stream.ReadExactlyAsync(result, ct);
        return result;
    }

    public static async Task<byte[]> Send(Stream stream, byte[] data, CancellationToken ct)
    {
        await Write(stream, data, ct);
        return await Read(stream, ct);
    }
}
