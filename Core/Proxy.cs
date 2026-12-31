using System.Net;
using System.Net.Sockets;

namespace UniDNS;

// Bind every endpoint before the guard receives permission to change DNS.
public sealed class Proxy : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly List<IDisposable> sockets = [];
    readonly List<Task> listeners = [];
    readonly SemaphoreSlim capacity = new(144);
    readonly SemaphoreSlim udpSlots = new(24);
    readonly SemaphoreSlim tcpSlots = new(16);
    readonly Journal log;
    public bool Healthy => listeners.Count > 0 && listeners.All(task => !task.IsCompleted);
    public Engine Engine;

    public Proxy(Engine engine, Journal log, int port = 53, bool ipv6 = true)
    {
        this.log = log;
        Engine = engine;
        try
        {
            foreach (var ip in ipv6 ? new[]{IPAddress.Loopback, IPAddress.IPv6Loopback} : [IPAddress.Loopback])
            {
                var endpoint = new IPEndPoint(ip, port);
                var udp = new UdpClient(ip.AddressFamily);
                sockets.Add(udp);
                udp.Client.ExclusiveAddressUse = true;
                udp.Client.Bind(endpoint);
                var tcp = new TcpListener(endpoint) { ExclusiveAddressUse = true };
                sockets.Add(tcp);
                tcp.Start(48);
                listeners.Add(ListenUdp(udp, stop.Token));
                listeners.Add(ListenTcp(tcp, stop.Token));
            }
        }
        catch { Dispose(); throw; }
    }

    async Task ListenUdp(UdpClient socket, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await socket.ReceiveAsync(token).ConfigureAwait(false); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
            if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)) continue;
            if (capacity.Wait(0)) _ = HandleUdp(socket, packet, token);
            else
            {
                log.Log("UDP overflow");
                try { await socket.SendAsync(Wire.Error(packet.Buffer, Wire.Request(packet.Buffer)), packet.RemoteEndPoint, token); }
                catch (Exception) { }
            }
        }
    }

    async Task HandleUdp(UdpClient socket, UdpReceiveResult packet, CancellationToken token)
    {
        try
        {
            bool acquired = await udpSlots.WaitAsync(4000, token).ConfigureAwait(false);
            byte[] data;
            if (acquired)
            {
                try { data = await Volatile.Read(ref Engine).Answer(packet.Buffer, true).ConfigureAwait(false); }
                finally { udpSlots.Release(); }
            }
            else
            {
                log.Log("UDP expired");
                data = Wire.Error(packet.Buffer, Wire.Request(packet.Buffer));
            }
            await socket.SendAsync(data, packet.RemoteEndPoint, token);
        }
        catch (Exception e) { log.Log("UDP " + e.GetType().Name); }
        finally { capacity.Release(); }
    }

    async Task ListenTcp(TcpListener server, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var client = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
            if (client.Client.RemoteEndPoint is IPEndPoint ep && IPAddress.IsLoopback(ep.Address) && tcpSlots.Wait(0))
                _ = HandleTcp(client, token);
            else client.Dispose();
        }
    }

    async Task HandleTcp(TcpClient client, CancellationToken token)
    {
        try
        {
            using var stream = client.GetStream();
            for (int i = 0; i < 32; i++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(20000);
                var query = await Framing.Read(stream, timeout.Token);
                var answer = await Volatile.Read(ref Engine).Answer(query, false);
                await Framing.Write(stream, answer, timeout.Token);
            }
        }
        catch (EndOfStreamException) { }
        catch (Exception e) { log.Log("TCP " + e.GetType().Name); }
        finally { client.Dispose(); tcpSlots.Release(); }
    }

    public void Dispose()
    {
        stop.Cancel();
        foreach (var item in sockets) item.Dispose();
    }
}
