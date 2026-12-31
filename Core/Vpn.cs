using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace UniDNS;

// Store only the identifier of an encrypted WireGuard profile and a display label.
public sealed record VpnProfile(string Id, string Label)
{
    public static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\AUniDNS-[0-9a-f]{12}\z");
    public static string Caption(string name) =>
        new(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.').Take(32).ToArray());
}

public static class VpnConfig
{
    // Reject scripts, split routes, second peers, ambiguous aliases and unexpected
    // directives. Reconstruct the document instead of passing the input file to SYSTEM.
    public const int Limit = 16384;
    public static string Validate(string source)
    {
        if (source.Length > Limit || source.Contains('\0')) throw new FormatException();
        Dictionary<string,string> values = new(StringComparer.OrdinalIgnoreCase);
        string[] fields = ["PrivateKey","Address","DNS","MTU","ListenPort"];
        string[] peer = ["PublicKey","PresharedKey","Endpoint","AllowedIPs","PersistentKeepalive"];
        int section = 0;
        foreach (var raw in source.Split('\n'))
        {
            string line = raw.Split('#',2)[0].Trim();
            if (line.Length == 0) continue;
            if (section == 0 && line.Equals("[Interface]",StringComparison.OrdinalIgnoreCase)) { section++; continue; }
            if (section == 1 && line.Equals("[Peer]",StringComparison.OrdinalIgnoreCase)) { section++; continue; }
            string[] pair = line.Split('=',2,StringSplitOptions.TrimEntries);
            if (section == 0 || pair.Length != 2 || pair[1].Length == 0 ||
                !(section == 1 ? fields : peer).Contains(pair[0],StringComparer.OrdinalIgnoreCase) ||
                pair[1].Any(c => c < 32 || c > 126) || !values.TryAdd(pair[0],pair[1])) throw new FormatException();
        }
        foreach (string k in new[]{"PrivateKey","Address","DNS","PublicKey","Endpoint","AllowedIPs"})
            if (!values.ContainsKey(k)) throw new FormatException();
        foreach (string k in new[]{"PrivateKey","PublicKey","PresharedKey"})
            if (values.TryGetValue(k,out var v) &&
                (!Regex.IsMatch(v,@"\A[A-Za-z0-9+/]{43}=\z") || Convert.FromBase64String(v).All(b=>b==0)))
                throw new FormatException();
        static int Number(string s,int min,int max) =>
            int.TryParse(s,System.Globalization.NumberStyles.None,null,out int n) && n>=min && n<=max ? n : throw new FormatException();
        foreach (var key in new[]{"MTU","ListenPort","PersistentKeepalive"})
            if (values.TryGetValue(key,out var v)) Number(v,key=="MTU"?576:0,65535);
        static IPAddress Ip(string value)
        {
            if (!IPAddress.TryParse(value,out var ip) || ip.ToString()!=value.ToLowerInvariant() || value.Contains('%') ||
                IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv4MappedToIPv6)
                throw new FormatException();
            return ip;
        }
        bool v4=false;
        foreach (string a in values["Address"].Split(',',StringSplitOptions.TrimEntries))
        {
            var parts=a.Split('/');
            if (parts.Length!=2) throw new FormatException();
            bool four=Ip(parts[0]).AddressFamily==AddressFamily.InterNetwork;
            Number(parts[1],1,four?32:128);
            v4 |= four;
        }
        foreach (string dns in values["DNS"].Split(',',StringSplitOptions.TrimEntries)) Ip(dns);
        var routes=values["AllowedIPs"].Split(',',StringSplitOptions.TrimEntries);
        if (!v4 || !routes.Contains("0.0.0.0/0") || routes.Any(r=>r is not ("0.0.0.0/0" or "::/0")) ||
            routes.Distinct().Count()!=routes.Length) throw new FormatException();
        string endpoint=values["Endpoint"];
        int sep=endpoint.LastIndexOf(':');
        if (sep<=0) throw new FormatException();
        Number(endpoint[(sep+1)..],1,65535);
        string host=endpoint[..sep];
        if (host.StartsWith('[') && host.EndsWith(']')) Ip(host[1..^1]);
        else if (IPAddress.TryParse(host,out _)) Ip(host);
        else if (Preferences.Normalize(host)!=host.ToLowerInvariant()) throw new FormatException();
        string Lines(string[] keys) => string.Concat(keys.Where(values.ContainsKey).Select(k=>$"{k} = {values[k]}\n"));
        return "[Interface]\n"+Lines(fields)+"\n[Peer]\n"+Lines(peer);
    }

    public static bool Fresh(string reply,long now)
    {
        var fields=reply.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return fields.Length==2 && long.TryParse(fields[1],out var stamp) && stamp>0 && stamp<=now && stamp>=now-180;
    }

    public static bool FullRoute(string reply)
    {
        var fields=reply.Split([' ','\t','\n','\r',','],StringSplitOptions.RemoveEmptyEntries);
        return fields.Length is 2 or 3 && fields.Skip(1).Contains("0.0.0.0/0") &&
            fields.Skip(1).All(r=>r is "0.0.0.0/0" or "::/0");
    }
}
