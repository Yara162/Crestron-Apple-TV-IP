using System.Globalization;
using System.Text.Json;
using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.AirPlay;

public class DataStreamTests
{
    private static JsonElement V(string kind) => Vectors.Load("datastream").First(v => v.GetProperty("kind").GetString() == kind);

    private static byte[] Pb(string name) =>
        Vectors.Bytes(Vectors.Load("protobuf").First(v => v.GetProperty("kind").GetString() == name), "packed");

    private static ulong Seqno(JsonElement v)
    {
        var s = v.GetProperty("seqno");
        if (s.ValueKind == JsonValueKind.String)
            return ulong.Parse(s.GetString()!.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return s.GetUInt64();
    }

    [Fact]
    public void EncodeSync_and_EncodeReply_match_pyatv()
    {
        var sync = V("sync");
        Assert.Equal(sync.GetProperty("packed").GetString(),
            Hex.Encode(DataStream.EncodeSync(Seqno(sync), new List<byte[]> { Pb("seek") })));
        var reply = V("reply");
        Assert.Equal(reply.GetProperty("packed").GetString(), Hex.Encode(DataStream.EncodeReply(Seqno(reply))));
    }

    [Theory]
    [InlineData("sync")] [InlineData("sync2")] [InlineData("bare")]
    public void Reader_splits_pyatv_frame_into_its_protobufs(string kind)
    {
        var v = V(kind);
        byte[] bytes = Vectors.Bytes(v, "packed");
        var r = new DataStreamReader();
        r.Push(bytes.Take(20).ToArray());
        Assert.False(r.TryNext(out _));
        r.Push(bytes.Skip(20).Concat(Vectors.Bytes(V("reply"), "packed")).ToArray());
        Assert.True(r.TryNext(out var f));
        Assert.Equal("sync", f.Type);
        Assert.Equal("comm", f.Command);
        Assert.Equal(Seqno(v), f.Seqno);
        var names = v.GetProperty("msgs").EnumerateArray().Select(e => e.GetString()!).ToList();
        var msgs = DataStream.Protobufs(f.Payload);
        Assert.Equal(names.Count, msgs.Count);
        for (int i = 0; i < names.Count; i++) Assert.Equal(Hex.Encode(Pb(names[i])), Hex.Encode(msgs[i]));
        Assert.True(r.TryNext(out var reply));
        Assert.Equal("rply", reply.Type);
        Assert.Equal("", reply.Command);
        Assert.Empty(reply.Payload);
        Assert.False(r.TryNext(out _));
    }

    [Fact]
    public void Reader_rejects_a_frame_size_below_the_header()
    {
        var r = new DataStreamReader();
        r.Push(new byte[32]);
        Assert.Throws<FormatException>(() => r.TryNext(out _));
    }

    [Fact]
    public void Reader_rejects_a_frame_over_16_MB_from_its_header()
    {
        var ok = new DataStreamReader();
        var header = new byte[32];
        header[0] = 0x01; // exactly 16 MB: waits for the rest
        ok.Push(header);
        Assert.False(ok.TryNext(out _));

        var r = new DataStreamReader();
        header[3] = 0x01; // 16 MB + 1
        r.Push(header);
        Assert.Throws<FormatException>(() => r.TryNext(out _));
    }

    [Fact]
    public void Data_frames_split_at_every_offset_decode_in_order()
    {
        var a = V("sync");
        var b = V("sync2");
        byte[] key = new byte[32];
        for (int i = 0; i < 32; i++) key[i] = (byte)(i * 7 + 1);
        byte[] plain = Vectors.Bytes(a, "packed").Concat(Vectors.Bytes(b, "packed")).ToArray();
        byte[] wire = new Hap(key, new byte[32]).Seal(plain);
        Assert.True(wire.Length > 1044); // more than one block

        for (int cut = 0; cut <= wire.Length; cut++)
        {
            var hap = new Hap(new byte[32], key);
            var reader = new DataStreamReader();
            var seqnos = new List<ulong>();
            foreach (var part in new[] { wire.Take(cut).ToArray(), wire.Skip(cut).ToArray() })
            {
                reader.Push(hap.Receive(part));
                while (reader.TryNext(out var f)) seqnos.Add(f.Seqno);
            }
            Assert.Equal(new[] { Seqno(a), Seqno(b) }, seqnos);
        }
    }
}
