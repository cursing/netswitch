using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NetSwitch;

// Per-app routing. New TCP connections of the chosen apps are reflected (WinDivert "streamdump"
// technique) into a local relay, which reopens them from the mobile adapter's address.
public sealed class Redirector : IDisposable
{
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    struct Address
    {
        [FieldOffset(8)] public uint Flags;
    }

    const uint OutboundBit = 1u << 17;

    [DllImport("WinDivert.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    static extern IntPtr WinDivertOpen(string filter, int layer, short priority, ulong flags);
    [DllImport("WinDivert.dll", SetLastError = true)]
    static extern bool WinDivertRecv(IntPtr h, byte[] packet, uint len, out uint read, ref Address addr);
    [DllImport("WinDivert.dll", SetLastError = true)]
    static extern bool WinDivertSend(IntPtr h, byte[] packet, uint len, out uint sent, ref Address addr);
    [DllImport("WinDivert.dll")] static extern bool WinDivertShutdown(IntPtr h, int how);
    [DllImport("WinDivert.dll")] static extern bool WinDivertClose(IntPtr h);
    [DllImport("WinDivert.dll")]
    static extern bool WinDivertHelperCalcChecksums(byte[] packet, uint len, ref Address addr, ulong flags);

    sealed record Target(IPAddress Server, int ServerPort);

    readonly ConcurrentDictionary<int, Target> _map = new();   // client port -> real destination
    readonly HashSet<string> _apps;
    readonly ConcurrentDictionary<int, bool> _pidCache = new();
    readonly Adapter _mobile;
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<TcpClient, bool> _clients = new();
    TcpListener? _listener;
    IntPtr _handle;
    Thread? _pump;
    int _relayPort;

    public Redirector(IEnumerable<string> apps, Adapter mobile)
    {
        _apps = new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase);
        _mobile = mobile;
    }

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, 0);
        _listener.Start(512);
        _relayPort = ((IPEndPoint)_listener.LocalEndpoint).Port;

        Driver.Prepare();
        var exe = Environment.ProcessPath;
        Net.Run("netsh", "advfirewall firewall delete rule name=NetSwitch");
        Net.Run("netsh", $"advfirewall firewall add rule name=NetSwitch dir=in action=allow protocol=TCP program=\"{exe}\"");

        _handle = WinDivertOpen("outbound and !loopback and (tcp or udp.DstPort == 443)", 0, 0, 0);
        if (_handle == new IntPtr(-1))
            throw new InvalidOperationException($"Ο WinDivert δεν άνοιξε (σφάλμα {Marshal.GetLastWin32Error()}).");

        _ = Accept();
        _pump = new Thread(Pump) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _pump.Start();
    }

    bool Selected(int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return false;
        return _pidCache.GetOrAdd(pid, id =>
        {
            try { using var p = Process.GetProcessById(id); return _apps.Contains(p.ProcessName); }
            catch { return false; }
        });
    }

    static bool IsLocal(ReadOnlySpan<byte> ip) =>
        ip[0] == 10 || ip[0] == 127 || ip[0] >= 224 || (ip[0] == 192 && ip[1] == 168) ||
        (ip[0] == 172 && ip[1] >= 16 && ip[1] <= 31) || (ip[0] == 169 && ip[1] == 254);

    void Pump()
    {
        var pkt = new byte[65575];
        var addr = new Address();
        var clock = Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            if (!WinDivertRecv(_handle, pkt, (uint)pkt.Length, out var len, ref addr))
            {
                if (_stop.IsCancellationRequested) break;
                continue;
            }
            if (clock.ElapsedMilliseconds > 5000) { _pidCache.Clear(); clock.Restart(); }
            try
            {
                if (!Handle(pkt, ref addr)) continue;   // dropped
            }
            catch { /* pass the packet through unchanged */ }
            WinDivertSend(_handle, pkt, len, out _, ref addr);
        }
    }

    bool Handle(byte[] p, ref Address addr)
    {
        int version = p[0] >> 4;
        if (version == 6)
        {
            // Selected apps must fall back to IPv4, otherwise they would leave through VDSL.
            if (p[6] == 6 && (p[53] & 0x12) == 0x02 && Selected(Net.PidOfPort((p[40] << 8) | p[41], true))) return false;
            return true;
        }
        int ihl = (p[0] & 0x0F) * 4;
        if (p[9] == 17) return !SelectedUdp((p[ihl] << 8) | p[ihl + 1]);   // block QUIC so browsers use TCP
        if (p[9] != 6) return true;

        int src = (p[ihl] << 8) | p[ihl + 1], dst = (p[ihl + 2] << 8) | p[ihl + 3];

        if (src == _relayPort)   // relay -> application
        {
            if (!_map.TryGetValue(dst, out var back)) return true;
            SetPort(p, ihl, back.ServerPort);
            Reflect(p, ref addr);
            return true;
        }

        bool syn = (p[ihl + 13] & 0x12) == 0x02;
        if (syn)
        {
            var server = p.AsSpan(16, 4);
            if (!IsLocal(server) && Selected(Net.PidOfPort(src, false)))
                _map[src] = new Target(new IPAddress(server), dst);
            else
                _map.TryRemove(src, out _);
        }

        if (_map.TryGetValue(src, out var t) && t.ServerPort == dst && p.AsSpan(16, 4).SequenceEqual(t.Server.GetAddressBytes()))
        {
            SetPort(p, ihl + 2, _relayPort);
            Reflect(p, ref addr);
        }
        return true;
    }

    readonly Dictionary<int, (bool Hit, long At)> _udp = new();

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    bool SelectedUdp(int port)
    {
        long now = Environment.TickCount64;
        if (_udp.TryGetValue(port, out var c) && now - c.At < 5000) return c.Hit;
        bool hit = false;
        int size = 0;
        GetExtendedUdpTable(IntPtr.Zero, ref size, false, 2, 1, 0);
        size += 4096;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedUdpTable(buf, ref size, false, 2, 1, 0) == 0)
                for (int i = 0, n = Marshal.ReadInt32(buf); i < n; i++)
                {
                    int at = 4 + i * 12;
                    if (((Marshal.ReadByte(buf, at + 4) << 8) | Marshal.ReadByte(buf, at + 5)) != port) continue;
                    hit = Selected(Marshal.ReadInt32(buf, at + 8));
                    break;
                }
        }
        finally { Marshal.FreeHGlobal(buf); }
        _udp[port] = (hit, now);
        return hit;
    }

    static void SetPort(byte[] p, int at, int port) { p[at] = (byte)(port >> 8); p[at + 1] = (byte)port; }

    // Swap source and destination and re-inject as inbound.
    void Reflect(byte[] p, ref Address addr)
    {
        for (int i = 0; i < 4; i++) (p[12 + i], p[16 + i]) = (p[16 + i], p[12 + i]);
        addr.Flags &= ~OutboundBit;
        int total = (p[2] << 8) | p[3];
        WinDivertHelperCalcChecksums(p, (uint)total, ref addr, 0);
    }

    async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { _ = Relay(await _listener!.AcceptTcpClientAsync(_stop.Token)); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { }
        }
    }

    async Task Relay(TcpClient client)
    {
        _clients[client] = true;
        using (client)
        using (var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            try
            {
                var from = (IPEndPoint)client.Client.RemoteEndPoint!;
                if (!_map.TryGetValue(from.Port, out var t)) return;
                // IP_UNICAST_IF (31) pins the socket to the mobile adapter.
                server.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(_mobile.Index));
                server.Bind(new IPEndPoint(_mobile.Ip, 0));
                await server.ConnectAsync(new IPEndPoint(t.Server, t.ServerPort), _stop.Token);
                using var up = new NetworkStream(server, false);
                var down = client.GetStream();
                await Task.WhenAll(Pipe(down, up, server), Pipe(up, down, client.Client));
            }
            catch { /* connection closed or adapter gone */ }
            finally { _clients.TryRemove(client, out _); }
        }
    }

    async Task Pipe(Stream from, Stream to, Socket toSocket)
    {
        await from.CopyToAsync(to, 65536, _stop.Token);
        toSocket.Shutdown(SocketShutdown.Send);
    }

    // Closes everything and unloads the kernel driver.
    public void Dispose()
    {
        // Reset the applications' connections while the driver still delivers packets, so they
        // reconnect at once (now over the default line) instead of waiting for a timeout.
        foreach (var c in _clients.Keys)
            try { c.LingerState = new LingerOption(true, 0); c.Close(); } catch { /* already closed */ }
        Thread.Sleep(500);
        _stop.Cancel();
        if (_handle != IntPtr.Zero && _handle != new IntPtr(-1))
        {
            WinDivertShutdown(_handle, 3);
            _pump?.Join(2000);
            WinDivertClose(_handle);
            _handle = IntPtr.Zero;
        }
        _listener?.Stop();
        UnloadDriver();
        Net.Run("netsh", "advfirewall firewall delete rule name=NetSwitch");
    }

    public static void UnloadDriver() => Net.Run("sc.exe", "stop WinDivert");

    public static bool DriverRunning() => Net.Run("sc.exe", "query WinDivert").Contains("RUNNING");
}
