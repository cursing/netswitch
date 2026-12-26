using System.Net;
using System.Net.Sockets;

namespace NetSwitch;

// Minimal local SOCKS5 proxy (CONNECT, no auth, loopback only) whose outgoing
// connections leave from the chosen adapter. No driver, no injection.
public sealed class SocksProxy : IDisposable
{
    public const int Port = 10808;

    volatile Adapter _line;
    readonly System.Collections.Concurrent.ConcurrentDictionary<TcpClient, bool> _clients = new();
    readonly CancellationTokenSource _stop = new();
    readonly TcpListener _listener = new(IPAddress.Loopback, Port);

    public SocksProxy(Adapter line) => _line = line;

    // Changes the outgoing adapter. Open connections are dropped so Chrome reconnects over the new one.
    public void Use(Adapter line)
    {
        _line = line;
        foreach (var c in _clients.Keys) c.Close();
    }

    public void Start()
    {
        _listener.Start();
        _ = Accept();
    }

    async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { _ = Serve(await _listener.AcceptTcpClientAsync(_stop.Token)); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { }
        }
    }

    async Task Serve(TcpClient client)
    {
        _clients[client] = true;
        using (client)
        using (var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        using (var reg = _stop.Token.Register(client.Close))
        {
            try
            {
                var s = client.GetStream();
                var head = await Read(s, 2);
                if (head[0] != 5) return;
                await Read(s, head[1]);
                await s.WriteAsync(new byte[] { 5, 0 }, _stop.Token);

                var req = await Read(s, 4);
                if (req[1] != 1) { await Reply(s, 7); return; }
                IPAddress? target = null;
                if (req[3] == 1) target = new IPAddress(await Read(s, 4));
                else if (req[3] == 3)
                {
                    var name = System.Text.Encoding.ASCII.GetString(await Read(s, (await Read(s, 1))[0]));
                    target = (await Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, _stop.Token)).FirstOrDefault();
                }
                var p = await Read(s, req[3] == 4 ? 18 : 2);
                if (target == null) { await Reply(s, 4); return; }

                // IP_UNICAST_IF (31) pins the socket to the chosen adapter.
                var line = _line;
                server.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(line.Index));
                server.Bind(new IPEndPoint(line.Ip, 0));
                try { await server.ConnectAsync(new IPEndPoint(target, (p[0] << 8) | p[1]), _stop.Token); }
                catch (SocketException) { await Reply(s, 1); return; }
                await Reply(s, 0);

                using var up = new NetworkStream(server, false);
                await Task.WhenAll(Pipe(s, up, server), Pipe(up, s, client.Client));
            }
            catch { /* connection closed or adapter gone */ }
            finally { _clients.TryRemove(client, out _); }
        }
    }

    async Task<byte[]> Read(Stream s, int count)
    {
        var b = new byte[count];
        await s.ReadExactlyAsync(b, _stop.Token);
        return b;
    }

    async Task Reply(Stream s, byte code) =>
        await s.WriteAsync(new byte[] { 5, code, 0, 1, 0, 0, 0, 0, 0, 0 }, _stop.Token);

    async Task Pipe(Stream from, Stream to, Socket toSocket)
    {
        await from.CopyToAsync(to, 65536, _stop.Token);
        toSocket.Shutdown(SocketShutdown.Send);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
