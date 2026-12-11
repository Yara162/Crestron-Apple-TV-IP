using System.Text;
using System.Text.Json;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Crypto;

public class AeadTests
{
    // RFC 8439 section 2.8.2
    private static readonly byte[] Key = Hex.Decode("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f");
    private static readonly byte[] Nonce = Hex.Decode("070000004041424344454647");
    private static readonly byte[] Aad = Hex.Decode("50515253c0c1c2c3c4c5c6c7");
    private static readonly byte[] Plain = Encoding.ASCII.GetBytes(
        "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.");
    private static readonly byte[] Sealed = Hex.Decode(
        "d31a8d34648e60db7b86afbc53ef7ec2a4aded51296e08fea9e2b5a736ee62d6" +
        "3dbea45e8ca9671282fafb69da92728b1a71de0a9e060b2905d6a5b67ecd3b36" +
        "92ddbd7f2d778b8c9803aee328091b58fab324e4fad675945585808b4831d7bc" +
        "3ff4def08e4b7a9de576d26586cec64b6116" +
        "1ae10b594f09e26a7e902ecbd0600691");

    private static byte[] Flip(byte[] b, int i) { var c = (byte[])b.Clone(); c[i] ^= 1; return c; }

    [Fact] public void Rfc8439_seal() => Assert.Equal(Sealed, Aead.Seal(Key, Nonce, Plain, Aad));
    [Fact] public void Rfc8439_open() => Assert.Equal(Plain, Aead.Open(Key, Nonce, Sealed, Aad));

    [Fact]
    public void CounterNonce_is_counter_first_little_endian()
    {
        Assert.Equal(new byte[12], Aead.CounterNonce(0));
        Assert.Equal(Hex.Decode("010000000000000000000000"), Aead.CounterNonce(1));
        Assert.Equal(Hex.Decode("020100000000000000000000"), Aead.CounterNonce(0x0102));
    }

    [Fact]
    public void LabelNonce_is_four_zero_bytes_then_label() =>
        Assert.Equal(Hex.Decode("00000000") .Concat(Encoding.ASCII.GetBytes("PV-Msg02")).ToArray(), Aead.LabelNonce("PV-Msg02"));

    [Fact]
    public void HapNonce_is_four_zero_bytes_then_counter_little_endian() =>
        Assert.Equal(Hex.Decode("000000000100000000000000"), Aead.HapNonce(1));

    public static IEnumerable<object[]> PyatvCases => Vectors.Load("aead").Select(v => new object[] { v });

    private static byte[] NonceFor(JsonElement v) =>
        v.GetProperty("kind").GetString() == "counter"
            ? Aead.CounterNonce(v.GetProperty("counter").GetUInt64())
            : Aead.LabelNonce(Encoding.ASCII.GetString(Vectors.Bytes(v, "label")));

    [Theory, MemberData(nameof(PyatvCases))]
    public void Pyatv_seal(JsonElement v) =>
        Assert.Equal(Vectors.Bytes(v, "sealed"), Aead.Seal(Vectors.Bytes(v, "key"), NonceFor(v), Vectors.Bytes(v, "plain"), Vectors.Bytes(v, "aad")));

    [Theory, MemberData(nameof(PyatvCases))]
    public void Pyatv_open(JsonElement v) =>
        Assert.Equal(Vectors.Bytes(v, "plain"), Aead.Open(Vectors.Bytes(v, "key"), NonceFor(v), Vectors.Bytes(v, "sealed"), Vectors.Bytes(v, "aad")));

    [Fact] public void Open_rejects_flipped_ciphertext_bit() => Assert.Null(Aead.Open(Key, Nonce, Flip(Sealed, 0), Aad));
    [Fact] public void Open_rejects_flipped_tag_bit() => Assert.Null(Aead.Open(Key, Nonce, Flip(Sealed, Sealed.Length - 1), Aad));
    [Fact] public void Open_rejects_changed_aad() => Assert.Null(Aead.Open(Key, Nonce, Sealed, Flip(Aad, 0)));
    [Fact] public void Open_rejects_wrong_nonce() => Assert.Null(Aead.Open(Key, Aead.CounterNonce(5), Sealed, Aad));
    [Fact] public void Open_rejects_input_shorter_than_tag() => Assert.Null(Aead.Open(Key, Nonce, new byte[15], Aad));

    [Fact]
    public void Null_aad_equals_empty_and_empty_plaintext_round_trips()
    {
        var s = Aead.Seal(Key, Nonce, Array.Empty<byte>(), null);
        Assert.Equal(16, s.Length);
        Assert.Equal(Array.Empty<byte>(), Aead.Open(Key, Nonce, s, Array.Empty<byte>()));
    }

    [Theory]
    [InlineData(1023)] [InlineData(1024)] [InlineData(1025)] [InlineData(3506)] [InlineData(5000)]
    public void Large_messages_round_trip(int n)
    {
        var key = Encoding.ASCII.GetBytes(new string('k', 32));
        var plain = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("abcdefg", 1000)).Substring(0, n));
        var aad = new byte[] { 8, 0, 0, 0 };
        var s = Aead.Seal(key, Aead.CounterNonce(7), plain, aad);
        Assert.Equal(n + 16, s.Length);
        Assert.Equal(plain, Aead.Open(key, Aead.CounterNonce(7), s, aad));
    }
}
