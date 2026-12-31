using Microsoft.Win32;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UniDNS;

internal record Link(Guid Id, string Name, bool Wifi, bool IPv6, string Stamp)
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterface(uint address, out uint index);

    public static Link? Current()
    {
        if (GetBestInterface(0x01010101, out var index) != 0) return null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211) ||
                !nic.Supports(NetworkInterfaceComponent.IPv4) || !Guid.TryParse(nic.Id, out var id)) continue;
            var ip = nic.GetIPProperties();
            if (ip.GetIPv4Properties().Index != index || ip.GatewayAddresses.Count == 0) continue;
            var stamp = string.Join(",", ip.GatewayAddresses.Select(x => x.Address.ToString())) + "/" +
                string.Join(",", ip.UnicastAddresses.Where(x => x.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    .Select(x => x.Address.ToString()));
            return new(id,nic.Name,nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                nic.Supports(NetworkInterfaceComponent.IPv6) && System.Net.Sockets.Socket.OSSupportsIPv6, stamp);
        }
        return null;
    }
}

internal sealed class WindowsDns : IAdapterStore
{
    internal const string JournalPath = @"SOFTWARE\UniDNS-PC\Recovery";

    [StructLayout(LayoutKind.Sequential)]
    struct Settings
    {
        public uint Version;
        public ulong Flags;
        public IntPtr Domain, NameServer, SearchList;
        public uint RegistrationEnabled, RegisterAdapterName, EnableLLMNR, QueryAdapterName;
        public IntPtr ProfileNameServer;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint SetInterfaceDnsSettings(Guid id, ref Settings settings);
    [DllImport("dnsapi.dll")]
    internal static extern bool DnsFlushResolverCache();

    // NameServer is the static override. Do not copy the current DHCP lease
    // into the static configuration on disconnect.
    public string? Read(Binding binding)
    {
        string stack = binding.V6 ? "Tcpip6" : "Tcpip";
        using var key = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Services\{stack}\Parameters\Interfaces\{binding.Id:B}");
        if (key == null) return null;
        object? value = key.GetValue("NameServer");
        if (value is not (null or string)) throw new InvalidDataException();
        var ips = (value as string ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        return string.Join(",", ips.Select(ip => IPAddress.Parse(ip).ToString()));
    }

    public void Write(Binding binding, string servers)
    {
        var settings = new Settings
        {
            Version = 1, Flags = binding.V6 ? 3UL : 2UL,
            NameServer = Marshal.StringToHGlobalUni(servers)
        };
        try
        {
            uint result = SetInterfaceDnsSettings(binding.Id, ref settings);
            if (result != 0) throw new Win32Exception((int)result);
            DnsFlushResolverCache();
        }
        finally { Marshal.FreeHGlobal(settings.NameServer); }
    }

    record Entry(Binding Adapter, string Original);
    public Dictionary<Binding,string> Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey(JournalPath);
        var json = key?.GetValue("Snapshot") as string;
        return json == null ? [] : JsonSerializer.Deserialize<Entry[]>(json)!.ToDictionary(x => x.Adapter,x => x.Original);
    }

    public void Save(Dictionary<Binding,string> values)
    {
        using var key = Registry.LocalMachine.CreateSubKey(JournalPath);
        if (values.Count == 0) key.DeleteValue("Snapshot",false);
        else key.SetValue("Snapshot", JsonSerializer.Serialize(values.Select(x => new Entry(x.Key,x.Value))));
        key.Flush();
    }
}
