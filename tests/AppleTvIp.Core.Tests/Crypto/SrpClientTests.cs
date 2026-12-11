using System.Diagnostics;
using System.Text.Json;
using AppleTvIp.Core.Crypto;
using Xunit.Abstractions;

namespace AppleTvIp.Core.Tests.Crypto;

public class SrpClientTests
{
    private readonly ITestOutputHelper _out;
    public SrpClientTests(ITestOutputHelper output) => _out = output;

    public static IEnumerable<object[]> Transcripts => Vectors.Load("srp").Select(v => new object[] { v });

    private static SrpClient Client(JsonElement v, string pin = null) =>
        new SrpClient("Pair-Setup", pin ?? v.GetProperty("pin").GetString(), Vectors.Bytes(v, "a"));

    [Theory, MemberData(nameof(Transcripts))]
    public void Srptools_transcript(JsonElement v)
    {
        var c = Client(v);
        Assert.Equal(Vectors.Bytes(v, "A"), c.PublicKey());
        Assert.Equal(Vectors.Bytes(v, "M1"), c.Process(Vectors.Bytes(v, "B"), Vectors.Bytes(v, "salt")));
        Assert.Equal(Vectors.Bytes(v, "K"), c.SessionKey);
        Assert.True(c.VerifyServer(Vectors.Bytes(v, "M2")));
    }

    [Theory, MemberData(nameof(Transcripts))]
    public void Bouncy_and_system_modpow_agree(JsonElement v)
    {
        foreach (var kind in new[] { ModPowKind.System, ModPowKind.BouncyCastle })
        {
            var c = new SrpClient("Pair-Setup", v.GetProperty("pin").GetString(), Vectors.Bytes(v, "a"), kind);
            Assert.Equal(Vectors.Bytes(v, "A"), c.PublicKey());
            Assert.Equal(Vectors.Bytes(v, "M1"), c.Process(Vectors.Bytes(v, "B"), Vectors.Bytes(v, "salt")));
            Assert.Equal(Vectors.Bytes(v, "K"), c.SessionKey);
            Assert.True(c.VerifyServer(Vectors.Bytes(v, "M2")));
        }
    }

    private static readonly JsonElement First = Vectors.Load("srp")[0];

    [Fact]
    public void VerifyServer_rejects_a_modified_M2()
    {
        var c = Client(First);
        c.Process(Vectors.Bytes(First, "B"), Vectors.Bytes(First, "salt"));
        var m2 = Vectors.Bytes(First, "M2");
        m2[0] ^= 1;
        Assert.False(c.VerifyServer(m2));
    }

    [Fact]
    public void VerifyServer_is_false_before_Process() =>
        Assert.False(Client(First).VerifyServer(Vectors.Bytes(First, "M2")));

    [Fact]
    public void Wrong_pin_gives_a_different_M1() =>
        Assert.NotEqual(Vectors.Bytes(First, "M1"),
            Client(First, "0000").Process(Vectors.Bytes(First, "B"), Vectors.Bytes(First, "salt")));

    [Fact]
    public void Process_rejects_B_zero_and_B_at_or_above_N()
    {
        var c = Client(First);
        var salt = Vectors.Bytes(First, "salt");
        Assert.Null(c.Process(new byte[384], salt));
        Assert.Null(c.Process(SrpClient.N, salt));
        Assert.Null(c.Process(Enumerable.Repeat((byte)0xFF, 384).ToArray(), salt));
    }

    [Fact]
    public void Time_both_modpow_kinds()
    {
        foreach (var kind in new[] { ModPowKind.System, ModPowKind.BouncyCastle })
        {
            var sw = Stopwatch.StartNew();
            var c = new SrpClient("Pair-Setup", First.GetProperty("pin").GetString(), Vectors.Bytes(First, "a"), kind);
            var m1 = c.Process(Vectors.Bytes(First, "B"), Vectors.Bytes(First, "salt"));
            sw.Stop();
            _out.WriteLine($"SRP setup + process, {kind}: {sw.ElapsedMilliseconds} ms");
            Assert.Equal(Vectors.Bytes(First, "M1"), m1);
        }
    }

    [Fact]
    public void Time_one_pairing_step()
    {
        var sw = Stopwatch.StartNew();
        var c = Client(First);
        c.Process(Vectors.Bytes(First, "B"), Vectors.Bytes(First, "salt"));
        sw.Stop();
        _out.WriteLine($"SRP client setup + process on this PC: {sw.ElapsedMilliseconds} ms");
        Assert.Equal(Vectors.Bytes(First, "M1"), c.Process(Vectors.Bytes(First, "B"), Vectors.Bytes(First, "salt")));
    }
}
