using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AppleTvIp.Core.Net
{
    public sealed class SrvData
    {
        public ushort Priority, Weight, Port;
        public string Target;
    }

    public sealed class MdnsRecord
    {
        public string Name;
        public ushort Type;
        public uint Ttl;
        /// <summary>PTR: string; SRV: SrvData; A: string; TXT: Dictionary; other: byte[].</summary>
        public object Data;
    }

    public sealed class MdnsMessage
    {
        public ushort Id;
        public List<MdnsRecord> Records = new List<MdnsRecord>();
    }

    public sealed class CompanionService
    {
        public string Name, FullName, Host, Ip;
        public int? Port;
        public Dictionary<string, string> Txt;
    }

    /// <summary>
    /// Minimal DNS / mDNS for finding Apple TVs' Companion service (legacy unicast
    /// queries, RFC 6762 section 6.7). Port of src/net/mdns.lua.
    /// </summary>
    public static class Mdns
    {
        public const string Service = "_companion-link._tcp.local";

        public static class Type
        {
            public const ushort A = 1, Ptr = 12, Txt = 16, Srv = 33;
        }

        private const int MaxJumps = 32;

        public static byte[] Query(ushort id, IEnumerable<string> names, ushort qtype = Type.Ptr)
        {
            var list = new List<string>(names);
            var o = new List<byte>();
            U16(o, id); U16(o, 0); U16(o, (ushort)list.Count); U16(o, 0); U16(o, 0); U16(o, 0);
            foreach (var name in list)
            {
                foreach (var label in name.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var e = Encoding.UTF8.GetBytes(label);
                    if (e.Length > 63) throw new ArgumentException("dns: label too long", nameof(names));
                    o.Add((byte)e.Length);
                    o.AddRange(e);
                }
                o.Add(0);
                U16(o, qtype); U16(o, 1);
            }
            return o.ToArray();
        }

        private static void U16(List<byte> o, ushort v) { o.Add((byte)(v >> 8)); o.Add((byte)v); }

        private static FormatException Bad(string m) => new FormatException("dns: " + m);

        private static void Need(byte[] d, int pos, int n)
        {
            if (pos < 0 || n < 0 || pos + n > d.Length) throw Bad("truncated message");
        }

        private static int U16At(byte[] d, int p) => (d[p] << 8) | d[p + 1];

        // Reads a possibly compressed name at pos (0-based); returns the name and the position after it.
        private static string ReadName(byte[] d, int pos, out int next)
        {
            var labels = new List<string>();
            int jumps = 0, nextPos = -1;
            while (true)
            {
                if (pos >= d.Length) throw Bad("truncated name");
                int len = d[pos];
                if (len == 0) { pos++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= d.Length) throw Bad("truncated pointer");
                    int target = ((len & 0x3F) << 8) | d[pos + 1];
                    if (target >= d.Length) throw Bad("pointer past the end");
                    if (++jumps > MaxJumps) throw Bad("pointer loop");
                    if (nextPos < 0) nextPos = pos + 2;
                    pos = target;
                }
                else
                {
                    if (pos + 1 + len > d.Length) throw Bad("truncated label");
                    labels.Add(Encoding.UTF8.GetString(d, pos + 1, len));
                    pos += 1 + len;
                }
            }
            next = nextPos >= 0 ? nextPos : pos;
            return string.Join(".", labels);
        }

        private static Dictionary<string, string> ParseTxt(byte[] d, int pos, int len)
        {
            var txt = new Dictionary<string, string>();
            int stop = pos + len;
            while (pos < stop)
            {
                int n = d[pos];
                if (pos + 1 + n > stop) throw Bad("truncated txt item");
                string item = Encoding.UTF8.GetString(d, pos + 1, n);
                int eq = item.IndexOf('=');
                if (eq >= 0) txt[item.Substring(0, eq)] = item.Substring(eq + 1);
                else if (item.Length > 0) txt[item] = ""; // Lua stored true for a key without a value
                pos += 1 + n;
            }
            return txt;
        }

        public static MdnsMessage Parse(byte[] data)
        {
            Need(data, 0, 12);
            var msg = new MdnsMessage { Id = (ushort)U16At(data, 0) };
            int qd = U16At(data, 4), an = U16At(data, 6), ns = U16At(data, 8), ar = U16At(data, 10);
            int pos = 12;
            for (int i = 0; i < qd; i++)
            {
                ReadName(data, pos, out int p);
                Need(data, p, 4);
                pos = p + 4;
            }
            int total = an + ns + ar;
            for (int i = 0; i < total; i++)
            {
                string name = ReadName(data, pos, out int p);
                Need(data, p, 10);
                ushort rtype = (ushort)U16At(data, p);
                uint ttl = ((uint)U16At(data, p + 4) << 16) | (uint)U16At(data, p + 6);
                int rdlen = U16At(data, p + 8);
                p += 10;
                Need(data, p, rdlen);
                object rdata;
                if (rtype == Type.Ptr)
                {
                    rdata = ReadName(data, p, out _);
                }
                else if (rtype == Type.Srv)
                {
                    if (rdlen < 6) throw Bad("truncated srv");
                    rdata = new SrvData
                    {
                        Priority = (ushort)U16At(data, p),
                        Weight = (ushort)U16At(data, p + 2),
                        Port = (ushort)U16At(data, p + 4),
                        Target = ReadName(data, p + 6, out _),
                    };
                }
                else if (rtype == Type.A && rdlen == 4)
                {
                    rdata = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                        data[p], data[p + 1], data[p + 2], data[p + 3]);
                }
                else if (rtype == Type.Txt)
                {
                    rdata = ParseTxt(data, p, rdlen);
                }
                else
                {
                    var raw = new byte[rdlen];
                    Array.Copy(data, p, raw, 0, rdlen);
                    rdata = raw;
                }
                msg.Records.Add(new MdnsRecord { Name = name, Type = rtype, Ttl = ttl, Data = rdata });
                pos = p + rdlen;
            }
            return msg;
        }

        private static string Lower(string s) => s?.ToLowerInvariant();

        public static List<CompanionService> Services(MdnsMessage msg)
        {
            var srv = new Dictionary<string, SrvData>();
            var txt = new Dictionary<string, Dictionary<string, string>>();
            var a = new Dictionary<string, string>();
            foreach (var r in msg.Records)
            {
                string k = Lower(r.Name);
                if (r.Type == Type.Srv && r.Data is SrvData sd) srv[k] = sd;
                else if (r.Type == Type.Txt && r.Data is Dictionary<string, string> td) txt[k] = td;
                else if (r.Type == Type.A && r.Data is string ip) a[k] = ip;
            }
            var output = new List<CompanionService>();
            string suffix = "." + Service;
            foreach (var r in msg.Records)
            {
                if (r.Type != Type.Ptr || Lower(r.Name) != Lower(Service)) continue;
                string full = (string)r.Data;
                bool hasSuffix = full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
                var entry = new CompanionService
                {
                    Name = hasSuffix ? full.Substring(0, full.Length - suffix.Length) : full,
                    FullName = full,
                    Txt = txt.TryGetValue(Lower(full), out var t) ? t : new Dictionary<string, string>(),
                };
                if (srv.TryGetValue(Lower(full), out var s))
                {
                    entry.Port = s.Port;
                    entry.Host = s.Target;
                    entry.Ip = a.TryGetValue(Lower(s.Target), out var ip) ? ip : null;
                }
                output.Add(entry);
            }
            return output;
        }
    }
}
