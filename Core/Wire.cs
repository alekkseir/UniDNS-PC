using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace UniDNS;

public readonly record struct Question(string Name, ushort Type, int End, bool Simple, int UdpSize);
public record Reply(List<IPAddress> Addresses, bool Alias, int Rcode, List<(int Offset, uint Value)> Ttls);

public static class Wire
{
    static ushort Read(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    public static void Write(byte[] data, int at, ushort n) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), n);

    public static byte[] Query(string host, ushort type = 1)
    {
        var b = new byte[host.Length + 18];
        Write(b, 0, (ushort)Random.Shared.Next(65536));
        b[2] = 1;
        b[5] = 1;
        int pos = 12;
        foreach (var label in host.Split('.'))
        {
            if (label.Length is < 1 or > 63) throw new InvalidDataException();
            b[pos++] = (byte)label.Length;
            pos += Encoding.ASCII.GetBytes(label, b.AsSpan(pos));
        }
        Write(b, pos + 1, type);
        b[^1] = 1;
        return b;
    }

    static string Name(byte[] data, ref int pos, bool pointers)
    {
        var s = new StringBuilder();
        int at = pos, resume = -1;
        for (int i = 0; i < 128; i++)
        {
            int length = data[at++];
            if (length == 0)
            {
                pos = resume < 0 ? at : resume;
                return s.ToString().ToLowerInvariant();
            }
            if (length >= 192 && pointers)
            {
                int target = (length & 63) * 256 + data[at++];
                if (target >= at - 2 || target < 12) throw new InvalidDataException();
                if (resume < 0) resume = at;
                at = target;
                continue;
            }
            if (length > 63 || s.Length + length > 253) throw new InvalidDataException();
            if (s.Length != 0) s.Append('.');
            for (int j = 0; j < length; j++)
            {
                var c = (char)data[at++];
                if (c is < '!' or > '~' or '.') throw new InvalidDataException();
                s.Append(c);
            }
        }
        throw new InvalidDataException();
    }

    static Question Parse(byte[] b, bool reply)
    {
        if (b.Length < 17 || Read(b, 4) != 1 || (b[2] & 0xF8) != (reply ? 128 : 0))
            throw new InvalidDataException();
        int at = 12;
        var name = Name(b, ref at, false);
        var type = Read(b, at);
        if (Read(b, at + 2) != 1) throw new InvalidDataException();
        at += 4;
        bool simple = at == b.Length && Read(b, 10) == 0;
        int size = 512;
        if (!reply)
        {
            if (Read(b, 6) != 0 || Read(b, 8) != 0) throw new InvalidDataException();
            if (!simple)
            {
                if (Read(b, 10) != 1 || b[at] != 0 || Read(b, at + 1) != 41 ||
                    b.Length != at + 11 + Read(b, at + 9)) throw new InvalidDataException();
                size = Math.Clamp((int)Read(b, at + 3), 512, 4096);
                simple = b.Length == at + 11;
            }
        }
        return new(name, type, at, simple, size);
    }

    public static Question Request(byte[] b) => Parse(b, false);
    public static byte[] Error(byte[] b, Question q, bool truncated = false)
    {
        var data = b[..q.End];
        data[2] = (byte)(0x80 | (b[2] & 1) | (truncated ? 2 : 0));
        data[3] = (byte)(truncated ? 128 : 130);
        Array.Clear(data, 6, 6);
        return data;
    }

    public static Reply Validate(byte[] query, Question q, byte[] b)
    {
        var answer = Parse(b, true);
        int code = b[3] & 15;
        if (Read(b, 0) != Read(query, 0) || answer.Name != q.Name || answer.Type != q.Type ||
            (b[2] & 2) != 0 || code is not (0 or 3)) throw new InvalidDataException();
        int at = answer.End;
        bool cacheable = q.Simple && code == 0 && q.Type is 1 or 28 && Read(b, 8) == 0;
        var ttls = new List<(int, uint)>();
        var aliases = new Dictionary<string, string>();
        var addresses = new List<(string, IPAddress)>();
        for (int section = 6; section <= 10; section += 2)
        {
            int count = Read(b, section);
            for (int n = 0; n < count; n++)
            {
                string name = Name(b, ref at, true);
                int type = Read(b, at);
                int len = Read(b, at + 8);
                uint ttl = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at + 4));
                if (at + 10 + len > b.Length) throw new InvalidDataException();
                if (section == 6 && Read(b, at + 2) == 1)
                {
                    if (type == q.Type && (type == 1 && len == 4 || type == 28 && len == 16))
                        addresses.Add((name, new IPAddress(b.AsSpan(at + 10, len))));
                    else if (type == 5)
                    {
                        int start = at + 10;
                        aliases[name] = Name(b, ref start, true);
                        if (start != at + 10 + len) throw new InvalidDataException();
                    }
                    else cacheable = false;
                    ttls.Add((at + 4, ttl));
                }
                else if (type != 41 || len != 0 || ttl >> 24 != 0) cacheable = false;
                at += 10 + len;
            }
        }
        if (at != b.Length) throw new InvalidDataException();
        var valid = new HashSet<string>();
        var current = q.Name;
        while (valid.Add(current) && aliases.TryGetValue(current, out var next)) current = next;
        var ips = addresses.Where(a => valid.Contains(a.Item1)).Select(a => a.Item2).ToList();
        return new(ips, aliases.ContainsKey(q.Name), code, cacheable && ips.Count > 0 ? ttls : []);
    }

    public static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (b.Length == 16) return (b[0] & 0xe0) == 0x20 && !(b[0] == 32 && b[1] == 1 && b[2] == 13 && b[3] == 184);
        return b[0] is not (0 or 10 or 127 or >= 224) &&
            !(b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and <= 31 ||
              b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127 ||
              b[0] == 198 && b[1] is 18 or 19);
    }
}
