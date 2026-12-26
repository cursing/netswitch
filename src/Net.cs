using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NetSwitch;

public sealed record Adapter(string Id, string Name, int Index, IPAddress Ip, NetworkInterface Nic)
{
    public override string ToString() => $"{Name} ({Ip})";
}

public static class Net
{
    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var p = n.GetIPProperties();
            var ip = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            if (ip == null || !p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            list.Add(new Adapter(n.Id, n.Name, p.GetIPv4Properties().Index, ip, n));
        }
        return list;
    }

    public static string Run(string file, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var err = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text + err.Result;
    }

    static void PowerShell(string script) => Run("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"");

    // Lower metric = preferred default route.
    public static void Prefer(Adapter first, Adapter second)
    {
        PowerShell($"Set-NetIPInterface -InterfaceIndex {first.Index} -InterfaceMetric 5; " +
                   $"Set-NetIPInterface -InterfaceIndex {second.Index} -InterfaceMetric 50");
    }

    public static void AutoMetric(params Adapter[] adapters)
    {
        foreach (var a in adapters)
            PowerShell($"Set-NetIPInterface -InterfaceIndex {a.Index} -AutomaticMetric Enabled");
    }

    [DllImport("iphlpapi.dll")] static extern uint SetTcpEntry(int[] row);

    // Drops the open IPv4 connections of one adapter, so applications reconnect over the new default line.
    public static void ResetConnections(IPAddress local)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        size += 4096;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) return;
            int ip = BitConverter.ToInt32(local.GetAddressBytes());
            for (int i = 0, count = Marshal.ReadInt32(buf); i < count; i++)
            {
                int at = 4 + i * 24;
                if (Marshal.ReadInt32(buf, at + 4) != ip) continue;
                // MIB_TCPROW with state 12 = MIB_TCP_STATE_DELETE_TCB
                SetTcpEntry(new[] { 12, ip, Marshal.ReadInt32(buf, at + 8), Marshal.ReadInt32(buf, at + 12), Marshal.ReadInt32(buf, at + 16) });
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [DllImport("iphlpapi.dll")] static extern IntPtr IcmpCreateFile();
    [DllImport("iphlpapi.dll")] static extern bool IcmpCloseHandle(IntPtr h);
    [DllImport("iphlpapi.dll")]
    static extern uint IcmpSendEcho2Ex(IntPtr h, IntPtr ev, IntPtr apc, IntPtr ctx, uint src, uint dst,
        byte[] data, ushort size, IntPtr options, byte[] reply, uint replySize, uint timeout);

    // Ping bound to one adapter's source address. Returns -1 on timeout.
    public static int Ping(IPAddress source)
    {
        var h = IcmpCreateFile();
        try
        {
            var reply = new byte[256];
            var n = IcmpSendEcho2Ex(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                BitConverter.ToUInt32(source.GetAddressBytes()), BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes()),
                new byte[32], 32, IntPtr.Zero, reply, (uint)reply.Length, 1000);
            return n == 0 || BitConverter.ToUInt32(reply, 4) != 0 ? -1 : (int)BitConverter.ToUInt32(reply, 8);
        }
        finally { IcmpCloseHandle(h); }
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    // PID that owns a local TCP port, or 0. Covers connections still in SYN_SENT.
    public static int PidOfPort(int port, bool ipv6)
    {
        int family = ipv6 ? 23 : 2, size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
        size += 4096;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, family, 5, 0) != 0) return 0;
            int count = Marshal.ReadInt32(buf);
            int row = ipv6 ? 56 : 24, portAt = ipv6 ? 20 : 8, pidAt = ipv6 ? 52 : 20;
            for (int i = 0; i < count; i++)
            {
                int at = 4 + i * row;
                int p = (Marshal.ReadByte(buf, at + portAt) << 8) | Marshal.ReadByte(buf, at + portAt + 1);
                if (p == port) return Marshal.ReadInt32(buf, at + pidAt);
            }
            return 0;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
