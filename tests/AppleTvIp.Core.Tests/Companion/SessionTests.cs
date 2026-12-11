using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Companion;

public class SessionTests
{
    // Session keys and frames captured from an Apple TV 4K on tvOS 27.2.1 with pyatv 0.18.0
    // (Dec 6, 2026). The keys belonged to that one connection only.
    private static readonly byte[] OutKey = Hex.Decode("bdff5e6573b96c8b549c515a1a14b923b522abb8144472733ca5317a8d54b810");
    private static readonly byte[] InKey = Hex.Decode("e4374cbadb09a775ba06b76c46feaf0939af68a5bebb1774e5c37d72127f94d3");

    public static IEnumerable<object[]> CapturedOut() => new[]
    {
        new object[] { 1, "_touchStart",
            "e4425f694b5f746f7563685374617274425f740a425f63e3475f686569676874360000000000408f40445f74466c08465f7769647468a5425f7831248b",
            "0800004dbf0c9fa55229ce330515d471c9e50f3feadc538e80b69ecfd86075ae56c758427318125bc21c0e2bf052fdec7a481fe3981f95fcfc312aa4427fe532d838b26b83ef41e2f64f436c63be1fa35c" },
        new object[] { 2, "_sessionStart",
            "e4425f694d5f73657373696f6e5374617274425f740a425f63e2455f737276545a636f6d2e6170706c652e747672656d6f74657365727669636573445f73696432f117d4c0425f7831258b",
            "0800005b3008cca58d2bd54ae52272d30076aa41b9c5ace3bf243d9f85abbc8ac5b30c569076e8a23ade3e7585882f889187ba4ff935481cfd665327c3f98d9b25b7563f48f70420b91e030f41e4d7f60e74cf85cb9afd798f38be64c80d73" },
        new object[] { 10, "_hidC Up press",
            "e4425f69455f68696443425f740a425f63e2455f6842745309a109425f78312d8b",
            "08000031eae7db0001d3bbe2361b5d0a6e18b4003aa35d3e41c9e9684cb46de0bd5b61d627ae5e5c51a665ed5ed1fa2c8748ed7b77" },
    };

    [Theory]
    [MemberData(nameof(CapturedOut))]
    public void Outgoing_seals_to_the_captured_frame(int n, string name, string plain, string frame)
    {
        var s = new Session(OutKey, InKey, _ => { });
        s.OutCounter = (ulong)n;
        Assert.Equal(Hex.Decode(frame), s.SealFrame(Hex.Decode(plain)));
        Assert.Equal((ulong)n + 1, s.OutCounter);
    }

    private static (byte, byte[], byte[]) Split(byte[] bytes)
    {
        var r = new FrameReader();
        r.Push(bytes);
        Assert.True(r.TryNext(out var type, out var header, out var payload));
        return (type, header, payload);
    }

    private static bool Feed(Session s, byte[] frame)
    {
        var (t, h, p) = Split(frame);
        return s.Receive(t, h, p);
    }

    public static IEnumerable<object[]> CapturedIn() => new[]
    {
        new object[] { 1, "080000285b4ced2c91c93944d5a3a12d793273e5866ef85ed9ff3dd0469b229f2661844b151383fe29801820" },
        new object[] { 2, "0800002e757853c3016e1fb7320f2ae94e549e2df860b579fcea9a1487f3f7badbe22f3f44dba5dca2e088fc9baa4e6de715" },
        new object[] { 5, "08000031710b977d05054c590a668abde067cbd9bb7c050960b05b4d7c5daeb6d4092455250ce89446c06ec150ee193b935ebeab19" },
        new object[] { 6, "0800002b6887cc7ac3e48cbb1de485ddc78fda161bd423bf4da3c70082a19fcf441637c4eefae20471d981d2553da5" },
    };

    [Theory]
    [MemberData(nameof(CapturedIn))]
    public void Incoming_frame_decrypts_and_decodes(int n, string frame)
    {
        var s = new Session(OutKey, InKey, _ => { });
        s.InCounter = (ulong)n;
        OpackDict got = null;
        s.OnMessage = m => got = m;
        Assert.True(Feed(s, Hex.Decode(frame)));
        Assert.NotNull(got);
        switch (n)
        {
            case 1:
                Assert.Equal(35620L, got["_x"]); Assert.Equal(3L, got["_t"]); Assert.Equal(0L, got["_rT"]);
                Assert.Equal(1L, ((OpackDict)got["_c"])["_i"]);
                break;
            case 2:
                Assert.Equal(35621L, got["_x"]);
                Assert.Equal(1924543923L, ((OpackDict)got["_c"])["_sid"]);
                break;
            case 5:
                Assert.Equal("_iMC", got["_i"]); Assert.Equal(1L, got["_t"]);
                Assert.Equal(1807L, ((OpackDict)got["_c"])["_mcF"]);
                break;
            case 6:
                Assert.Equal(35625L, got["_x"]);
                Assert.Equal(3L, ((OpackDict)got["_c"])["state"]);
                break;
        }
    }

    [Fact]
    public void Frame_with_the_wrong_counter_is_rejected()
    {
        var s = new Session(OutKey, InKey, _ => { });
        s.InCounter = 2;
        Assert.False(Feed(s, Hex.Decode((string)CapturedIn().First()[1])));
        Assert.Equal("frame failed authentication", s.Error);
    }

    [Fact]
    public void Unexpected_frame_type_is_rejected()
    {
        var s = new Session(OutKey, InKey, _ => { });
        Assert.False(s.Receive(FrameType.UOpack, new byte[4], new byte[20]));
        Assert.Equal("unexpected frame type 7", s.Error);
    }

    // A loopback pair: two sessions with swapped keys talking to each other.
    private static (Session A, Session B, Action Pump) Pair()
    {
        var aOut = new List<byte[]>();
        var bOut = new List<byte[]>();
        byte[] Key(char c) { var k = new byte[32]; k[0] = (byte)c; return k; }
        var a = new Session(Key('A'), Key('B'), b => aOut.Add(b));
        var b = new Session(Key('B'), Key('A'), x => bOut.Add(x));
        void Deliver(List<byte[]> list, Session to)
        {
            while (list.Count > 0)
            {
                var f = list[0]; list.RemoveAt(0);
                Assert.True(Feed(to, f));
            }
        }
        return (a, b, () => { Deliver(aOut, b); Deliver(bOut, a); });
    }

    [Fact]
    public void Request_gets_its_reply_once_and_em_becomes_an_error()
    {
        var (a, b, pump) = Pair();
        b.OnMessage = m =>
        {
            if (Equals(m["_t"], 2L))
            {
                var reply = new OpackDict();
                reply["_x"] = m["_x"]; reply["_t"] = 3L;
                if ((string)m["_i"] == "bad") reply["_em"] = "Session not found";
                else { var c = new OpackDict(); c["ok"] = true; reply["_c"] = c; }
                b.Send(reply);
            }
        };
        var replies = new List<(OpackDict, string)>();
        a.Request("good", new OpackDict(), (m, err) => replies.Add((m, err)));
        a.Request("bad", new OpackDict(), (m, err) => replies.Add((m, err)));
        Assert.Equal(2, a.Pending);
        pump();
        Assert.Equal(2, replies.Count);
        Assert.Equal(true, ((OpackDict)replies[0].Item1["_c"])["ok"]);
        Assert.Null(replies[1].Item1); Assert.Equal("Session not found", replies[1].Item2);
        Assert.Equal(0, a.Pending);
    }

    [Fact]
    public void Events_reach_handlers()
    {
        var (a, b, pump) = Pair();
        object got = null;
        a.OnEvent("_iMC", (content, msg) => got = content);
        var c = new OpackDict(); c["_mcF"] = 1807L;
        b.Event("_iMC", c);
        pump();
        Assert.Equal(1807L, ((OpackDict)got)["_mcF"]);
    }

    [Fact]
    public void Hid_builds_the_hidC_request_pyatv_sends()
    {
        var sent = new List<byte[]>();
        var s = new Session(OutKey, InKey, sent.Add);
        OpackDict Decrypt(int i)
        {
            var (t, h, p) = Split(sent[i]);
            var plain = Aead.Open(OutKey, Aead.CounterNonce((ulong)i), p, h);
            return (OpackDict)Opack.Decode(plain, out _);
        }
        s.Hid(1, true);
        s.Hid(1, false);
        var m = Decrypt(0);
        Assert.Equal("_hidC", m["_i"]); Assert.Equal(2L, m["_t"]);
        var c = (OpackDict)m["_c"];
        Assert.Equal(1L, c["_hidC"]); Assert.Equal(1L, c["_hBtS"]);
        Assert.Equal(2L, ((OpackDict)Decrypt(1)["_c"])["_hBtS"]);
        Assert.Equal(0, s.Pending);
    }
}
