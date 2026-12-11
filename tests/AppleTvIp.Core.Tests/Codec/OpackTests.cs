using System.Text;
using System.Text.Json;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Codec;

public class OpackTests
{
    private static byte[] B(params int[] b) => b.Select(x => (byte)x).ToArray();
    private static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    public static IEnumerable<object[]> PyatvCases => Vectors.Load("opack").Select(v => new object[] { v });

    [Theory, MemberData(nameof(PyatvCases))]
    public void Encode_matches_pyatv_without_back_references(JsonElement v) =>
        Assert.Equal(Hex.Encode(Vectors.Bytes(v, "packed_norefs")), Hex.Encode(Opack.Encode(Vectors.OpackValue(v.GetProperty("value")))));

    [Theory, MemberData(nameof(PyatvCases))]
    public void Decode_pyatv_bytes_then_reencode(JsonElement v)
    {
        var decoded = Opack.Decode(Vectors.Bytes(v, "packed"), out byte[] rest);
        Assert.Empty(rest);
        Assert.Equal(Hex.Encode(Vectors.Bytes(v, "packed_norefs")), Hex.Encode(Opack.Encode(decoded)));
    }

    [Fact]
    public void Decoded_hidC_request_exposes_fields()
    {
        var msg = (OpackDict)Opack.Decode(Vectors.Bytes(Vectors.Load("opack")[0], "packed"), out _);
        Assert.Equal("_hidC", msg["_i"]);
        Assert.Equal(2L, msg["_t"]);
        Assert.Equal(123L, msg["_x"]);
        var c = (OpackDict)msg["_c"];
        Assert.Equal(6L, c["_hidC"]);
        Assert.Equal(1L, c["_hBtS"]);
        Assert.Equal(OpackKind.Dict, Opack.Kind(msg));
        Assert.Null(msg["missing"]);
    }

    [Fact]
    public void Decoded_dict_keeps_key_order()
    {
        var msg = (OpackDict)Opack.Decode(Vectors.Bytes(Vectors.Load("opack")[0], "packed"), out _);
        Assert.Equal(new object[] { "_i", "_t", "_x", "_c" }, msg.Select(kv => kv.Key).ToArray());
    }

    [Fact]
    public void Decode_returns_unconsumed_bytes()
    {
        Assert.Equal(1L, Opack.Decode(B(9, 10, 11), out byte[] rest));
        Assert.Equal(B(10, 11), rest);
    }

    [Fact]
    public void Kinds_of_decoded_values()
    {
        Assert.Equal(OpackKind.Null, Opack.Kind(Opack.Decode(B(4), out _)));
        Assert.Equal(OpackKind.Bool, Opack.Kind(Opack.Decode(B(1), out _)));
        Assert.Equal(OpackKind.Int, Opack.Kind(Opack.Decode(B(9), out _)));
        Assert.Equal(OpackKind.String, Opack.Kind(Opack.Decode(B(0x41, 'a'), out _)));
        Assert.Equal(OpackKind.Bytes, Opack.Kind(Opack.Decode(B(0x71, 0), out _)));
        Assert.Equal(B(0), Opack.Decode(B(0x71, 0), out _));
        Assert.Equal(OpackKind.Array, Opack.Kind(Opack.Decode(B(0xD0), out _)));
        Assert.Equal(OpackKind.Float, Opack.Kind(1.5));
        Assert.Equal(OpackKind.Uuid, Opack.Kind(new OpackUuid(new byte[16])));
        Assert.Equal(OpackKind.Int, Opack.Kind(new OpackSized(5, 2)));
    }

    [Fact]
    public void Non_minimal_integers_round_trip_as_sized()
    {
        var v = Opack.Decode(B(0x31, 5, 0), out _);
        Assert.IsType<OpackSized>(v);
        Assert.Equal(5L, Opack.Int(v));
        Assert.Equal(B(0x31, 5, 0), Opack.Encode(v));
    }

    [Fact]
    public void Float32_decodes() =>
        Assert.Equal(1.5, Opack.Decode(Cat(B(0x35), BitConverter.GetBytes(1.5f)), out _));

    [Fact]
    public void Negative_integers_encode_as_8_byte_twos_complement()
    {
        Assert.Equal(Cat(B(0x33), Enumerable.Repeat((byte)0xFF, 8).ToArray()), Opack.Encode(-1L));
        Assert.Equal(-1L, Opack.Decode(Opack.Encode(-1L), out _));
    }

    [Fact]
    public void Encode_accepts_int_bool_string_and_bytes()
    {
        Assert.Equal(B(9), Opack.Encode(1));
        Assert.Equal(B(1), Opack.Encode(true));
        Assert.Equal(B(0x41, 'a'), Opack.Encode("a"));
        Assert.Equal(B(0x71, 0), Opack.Encode(new byte[] { 0 }));
        Assert.Equal(B(0xD0), Opack.Encode(new OpackArray()));
        Assert.Equal(B(0xE0), Opack.Encode(new OpackDict()));
    }

    [Fact]
    public void Back_references_resolve_to_earlier_values()
    {
        var v = (OpackArray)Opack.Decode(B(0xD2, 0x43, 'a', 'b', 'c', 0xA0), out _);
        Assert.Equal("abc", v[0]); Assert.Equal("abc", v[1]);
        v = (OpackArray)Opack.Decode(B(0xD2, 0x43, 'a', 'b', 'c', 0xC1, 0), out _);
        Assert.Equal("abc", v[1]);
    }

    public static readonly object[][] Bad =
    {
        new object[] { "truncated string length", new byte[] { 0x61 } },
        new object[] { "truncated string body", new byte[] { 0x45, (byte)'a', (byte)'b' } },
        new object[] { "unknown tag 0x99", new byte[] { 0x99 } },
        new object[] { "unknown tag 0xF0", new byte[] { 0xF0 } },
        new object[] { "dict missing value", new byte[] { 0xE1, 0x41, (byte)'a' } },
        new object[] { "endless list without terminator", new byte[] { 0xDF, 9, 9 } },
        new object[] { "reference to unknown index", new byte[] { 0xA5 } },
        new object[] { "truncated uuid", new byte[] { 5, 1, 2 } },
        new object[] { "empty input", new byte[0] },
        new object[] { "string length near 4 GB", new byte[] { 0x64, 0xFF, 0xFF, 0xFF, 0xFF, (byte)'a' } },
        new object[] { "bytes length near 2^64", new byte[] { 0x94, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 } },
    };

    [Theory, MemberData(nameof(Bad))]
    public void Decode_rejects(string name, byte[] data) =>
        Assert.Throws<FormatException>(() => Opack.Decode(data, out _));

    [Fact]
    public void Deeply_nested_input_throws_instead_of_overflowing_the_stack() =>
        Assert.Throws<FormatException>(() => Opack.Decode(Enumerable.Repeat((byte)0xD1, 100000).ToArray(), out _));

    [Theory, MemberData(nameof(PyatvCases))]
    public void Every_truncation_throws(JsonElement v)
    {
        var data = Vectors.Bytes(v, "packed");
        for (int p = 0; p < data.Length; p++)
            Assert.Throws<FormatException>(() => Opack.Decode(data.Take(p).ToArray(), out _));
    }

    [Fact]
    public void Non_ascii_text_round_trips_as_utf8()
    {
        const string text = "Beyoncé – Café ✓";
        var d = new OpackDict { { "title", text } };
        var packed = Opack.Encode(d);
        Assert.Contains(Encoding.UTF8.GetBytes(text).Length + 0x40, packed.Select(b => (int)b));
        Assert.Equal(text, ((OpackDict)Opack.Decode(packed, out _))["title"]);
    }
}
