using System.Text.Json;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Codec;

public class Tlv8Tests
{
    public static IEnumerable<object[]> PyatvCases => Vectors.Load("tlv8").Select(v => new object[] { v });

    private static List<KeyValuePair<byte, byte[]>> Items(JsonElement v) =>
        v.GetProperty("items").EnumerateArray()
            .Select(it => new KeyValuePair<byte, byte[]>((byte)it[0].GetInt32(), Hex.Decode(it[1].GetString()!)))
            .ToList();

    [Theory, MemberData(nameof(PyatvCases))]
    public void Encode_matches_pyatv_write_tlv(JsonElement v) =>
        Assert.Equal(Vectors.Bytes(v, "encoded"), Tlv8.Encode(Items(v)));

    [Theory, MemberData(nameof(PyatvCases))]
    public void Decode_joins_split_values(JsonElement v)
    {
        var d = Tlv8.Decode(Vectors.Bytes(v, "encoded"));
        foreach (var it in Items(v)) Assert.Equal(it.Value, d[it.Key]);
    }

    [Fact]
    public void Zero_length_value_encodes_as_tag_then_zero()
    {
        Assert.Equal(new byte[] { 7, 0 }, Tlv8.Encode(new[] { new KeyValuePair<byte, byte[]>(7, Array.Empty<byte>()) }));
        Assert.Empty(Tlv8.Decode(new byte[] { 7, 0 })[7]);
    }

    [Fact] public void Decode_of_truncated_header_throws() => Assert.Throws<FormatException>(() => Tlv8.Decode(new byte[] { 6 }));
    [Fact] public void Decode_of_truncated_value_throws() => Assert.Throws<FormatException>(() => Tlv8.Decode(new byte[] { 6, 5, (byte)'a', (byte)'b' }));
    [Fact] public void Decode_of_empty_input_is_empty() => Assert.Empty(Tlv8.Decode(Array.Empty<byte>()));

    [Fact]
    public void Type_constants()
    {
        Assert.Equal(6, Tlv8Type.State); Assert.Equal(10, Tlv8Type.Signature); Assert.Equal(5, Tlv8Type.EncryptedData);
        Assert.Equal(0x11, Tlv8Type.Name); Assert.Equal(0x13, Tlv8Type.Flags);
    }

    [Theory, MemberData(nameof(PyatvCases))]
    public void Every_truncation_inside_an_item_throws(JsonElement v)
    {
        var data = Vectors.Bytes(v, "encoded");
        var boundaries = new HashSet<int> { 0 };
        for (int pos = 0; pos < data.Length; pos += 2 + data[pos + 1]) boundaries.Add(pos + 2 + data[pos + 1]);
        for (int p = 1; p < data.Length; p++)
        {
            var prefix = data.Take(p).ToArray();
            if (boundaries.Contains(p)) Tlv8.Decode(prefix);
            else Assert.Throws<FormatException>(() => Tlv8.Decode(prefix));
        }
    }
}
