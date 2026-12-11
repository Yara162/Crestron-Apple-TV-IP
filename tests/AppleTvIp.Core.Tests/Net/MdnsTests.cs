using AppleTvIp.Core.Net;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Net;

public class MdnsTests
{
    private static readonly JsonElementArrayHolder V = new JsonElementArrayHolder();

    private sealed class JsonElementArrayHolder
    {
        public System.Text.Json.JsonElement[] All = Vectors.Load("mdns");
    }

    [Fact]
    public void Query_matches_dnslib()
    {
        var v = V.All[0];
        Assert.Equal(Vectors.Bytes(v, "packed"),
            Mdns.Query((ushort)v.GetProperty("id").GetInt32(), new[] { Mdns.Service }));
    }

    [Fact]
    public void Responses_give_the_expected_services()
    {
        foreach (var v in V.All.Where(x => x.GetProperty("kind").GetString() == "response"))
        {
            var got = Mdns.Services(Mdns.Parse(Vectors.Bytes(v, "packed")));
            var want = v.GetProperty("services").EnumerateArray().ToArray();
            Assert.Equal(want.Length, got.Count);
            for (int i = 0; i < want.Length; i++)
            {
                var w = want[i];
                Assert.Equal(w.GetProperty("name").GetString(), got[i].Name);
                Assert.Equal(w.TryGetProperty("port", out var p) ? p.GetInt32() : (int?)null, got[i].Port);
                Assert.Equal(w.TryGetProperty("host", out var h) ? h.GetString() : null, got[i].Host);
                Assert.Equal(w.TryGetProperty("ip", out var ip) ? ip.GetString() : null, got[i].Ip);
                if (w.TryGetProperty("txt", out var txt))
                    foreach (var kv in txt.EnumerateObject())
                        Assert.Equal(kv.Value.GetString(), got[i].Txt[kv.Name]);
            }
        }
    }

    [Fact]
    public void Record_fields_of_a_response()
    {
        var msg = Mdns.Parse(Vectors.Bytes(V.All[1], "packed"));
        var byType = msg.Records.ToDictionary(r => r.Type);
        Assert.Equal("Living Room._companion-link._tcp.local", byType[Mdns.Type.Ptr].Data);
        var srv = (SrvData)byType[Mdns.Type.Srv].Data;
        Assert.Equal(49153, srv.Port);
        Assert.Equal("Living-Room.local", srv.Target);
        Assert.Equal("10.0.5.118", byType[Mdns.Type.A].Data);
        Assert.Equal("AppleTV14,1", ((Dictionary<string, string>)byType[Mdns.Type.Txt].Data)["rpmd"]);
        Assert.Equal("Living Room._companion-link._tcp.local", Mdns.Services(msg)[0].FullName);
    }

    [Fact]
    public void Missing_srv_leaves_fields_null()
    {
        var s = Mdns.Services(Mdns.Parse(Vectors.Bytes(V.All[3], "packed")))[0];
        Assert.Null(s.Port); Assert.Null(s.Host); Assert.Null(s.Ip);
        Assert.Empty(s.Txt);
    }

    [Fact]
    public void Utf8_labels_and_mixed_case_txt_keys()
    {
        string inst = "Wohnzimmer ä";
        var full = inst + "._companion-link._tcp.local";
        var b = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 2, 0, 0, 0, 0 };
        void Name(string n)
        {
            foreach (var l in n.Split('.')) { var e = System.Text.Encoding.UTF8.GetBytes(l); b.Add((byte)e.Length); b.AddRange(e); }
            b.Add(0);
        }
        void Rec(string n, ushort t, byte[] rd)
        {
            Name(n); b.AddRange(new byte[] { 0, (byte)t, 0, 1, 0, 0, 0, 10, 0, (byte)rd.Length }); b.AddRange(rd);
        }
        var ptr = new List<byte>();
        foreach (var l in full.Split('.')) { var e = System.Text.Encoding.UTF8.GetBytes(l); ptr.Add((byte)e.Length); ptr.AddRange(e); }
        ptr.Add(0);
        Rec(Mdns.Service, 12, ptr.ToArray());
        var kv = System.Text.Encoding.UTF8.GetBytes("rpMd=AppleTV14,1");
        Rec(full, 16, new[] { (byte)kv.Length }.Concat(kv).ToArray());
        var s = Mdns.Services(Mdns.Parse(b.ToArray()))[0];
        Assert.Equal(inst, s.Name);
        Assert.Equal("AppleTV14,1", s.Txt["rpMd"]);
    }

    [Theory]
    [InlineData("truncated header", "000084000000")]

    [InlineData("pointer loop 2", "000084000000000100000000c00c000c0001000000000000")]
    [InlineData("pointer past the end", "000084000000000100000000c0fa000c0001000000000000")]
    public void Parse_rejects(string _, string hex)
    {
        Assert.Throws<FormatException>(() => Mdns.Parse(Hex.Decode(hex)));
    }

    [Fact]
    public void Truncated_record_throws()
    {
        var d = Vectors.Bytes(V.All[1], "packed");
        Assert.Throws<FormatException>(() => Mdns.Parse(d.Take(60).ToArray()));
    }

    [Fact]
    public void Every_truncation_throws_FormatException()
    {
        foreach (var v in V.All.Where(x => x.GetProperty("kind").GetString() == "response"))
        {
            var d = Vectors.Bytes(v, "packed");
            for (int n = 0; n < d.Length; n++)
                Assert.Throws<FormatException>(() => Mdns.Parse(d.Take(n).ToArray()));
        }
    }

    [Fact]
    public void Compression_pointer_loop_throws()
    {
        // header with 1 question whose name is a pointer to itself (offset 12)
        var d = Hex.Decode("000084000001000000000000" + "c00c" + "000c0001");
        Assert.Throws<FormatException>(() => Mdns.Parse(d));
    }

    [Fact]
    public void Query_can_ask_for_other_record_types()
    {
        var q = Mdns.Query(1, new[] { "Den._companion-link._tcp.local" }, Mdns.Type.Srv);
        Assert.Equal(new byte[] { 0, 33, 0, 1 }, q.Skip(q.Length - 4).ToArray());
    }
}
