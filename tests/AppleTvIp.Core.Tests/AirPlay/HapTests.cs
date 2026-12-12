using System.Text.Json;
using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.AirPlay;

public class HapTests
{
    // tvOS 27.2.1 capture, data stream channel (keys from the session's HKDF).
    private static readonly byte[] CapInKey = Hex.Decode("34fba58f1bb5de4e300b7a54d158339b128676a8bcc787fc827dd28d784c7fa5");
    private static readonly byte[] CapIn = Hex.Decode("4a006a0e90d77d73e678bbedc2d1250f847b6fde98da0a18c8427a89968467f405af57de3f457ce0"
        + "08277f8c8ec858e29bccbfefa9ba3f02eaa4a0672239433d3164fd1b8c195abe7e9439283b5890b19d1364d1"
        + "00a901c8ea08e85e");
    private static readonly byte[] CapOutKey = Hex.Decode("5bef85a548d242b03e617774509c5eb5b5a1f013a6863ba199958cb872e88efa");
    private static readonly byte[] CapOut = Hex.Decode("200022ad3b31b031e80e8718afc8a05dc06158fb9ff87b068221e9f973af78739862ec9dc58cc2"
        + "b816c0b13c964786163ff9");
    private static readonly byte[] Zero = new byte[32];

    private static JsonElement HapVector() => Vectors.Load("datastream").First(v => v.GetProperty("kind").GetString() == "hap");

    [Fact]
    public void Captured_incoming_block_decrypts_to_a_rply_frame()
    {
        var h = new Hap(Zero, CapInKey);
        byte[] plain = h.Receive(CapIn);
        Assert.Equal(74, plain.Length);
        var r = new DataStreamReader();
        r.Push(plain);
        Assert.True(r.TryNext(out var f));
        Assert.Equal("rply", f.Type);
        Assert.Equal(0x19fb99e48UL, f.Seqno);
        Assert.Equal(42, f.Payload.Length);
        Assert.Empty(DataStream.Protobufs(f.Payload));
        Assert.False(r.TryNext(out _));
    }

    [Fact]
    public void Captured_outgoing_reply_seals_byte_identical_at_counter_1()
    {
        var h = new Hap(CapOutKey, Zero);
        // The capture sealed its reply at counter 1: burn counter 0 on a throwaway block.
        h.Seal(new byte[] { 0 });
        Assert.Equal(Hex.Encode(CapOut), Hex.Encode(h.Seal(DataStream.EncodeReply(0xae5fa15bdb55c7aeUL))));
    }

    [Fact]
    public void Seal_splits_into_1024_byte_blocks_like_pyatv()
    {
        var v = HapVector();
        var h = new Hap(Vectors.Bytes(v, "key"), Zero);
        Assert.Equal(Hex.Encode(Vectors.Bytes(v, "packed")), Hex.Encode(h.Seal(Vectors.Bytes(v, "plain"))));
    }

    [Fact]
    public void Receive_buffers_partial_blocks_and_keeps_counters_in_order()
    {
        var v = HapVector();
        var h = new Hap(Zero, Vectors.Bytes(v, "key"));
        byte[] sealedBytes = Vectors.Bytes(v, "packed");
        var got = new List<byte>();
        int prev = 0;
        foreach (int cut in new[] { 1, 700, 1043, 1044, 2000, sealedBytes.Length })
        {
            got.AddRange(h.Receive(sealedBytes.Skip(prev).Take(cut - prev).ToArray()));
            prev = cut;
        }
        Assert.Equal(Hex.Encode(Vectors.Bytes(v, "plain")), Hex.Encode(got.ToArray()));
        Assert.Equal(0, h.Buffered);
    }

    [Fact]
    public void Receive_returns_empty_while_a_block_is_incomplete_and_counts_buffered()
    {
        var v = HapVector();
        var h = new Hap(Zero, Vectors.Bytes(v, "key"));
        Assert.Empty(h.Receive(Vectors.Bytes(v, "packed").Take(10).ToArray()));
        Assert.Equal(10, h.Buffered);
    }

    [Fact]
    public void Receive_of_a_tampered_block_throws()
    {
        var v = HapVector();
        var h = new Hap(Zero, Vectors.Bytes(v, "key"));
        byte[] bad = Vectors.Bytes(v, "packed");
        bad[10] ^= 1;
        var ex = Assert.Throws<FormatException>(() => h.Receive(bad));
        Assert.Equal("hap: block failed authentication", ex.Message);
    }
}
