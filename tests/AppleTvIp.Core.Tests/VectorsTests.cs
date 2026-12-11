using System.Globalization;

namespace AppleTvIp.Core.Tests;

public class VectorsTests
{
    [Theory]
    [InlineData("aead")] [InlineData("hkdf")] [InlineData("ed25519")] [InlineData("srp")]
    [InlineData("tlv8")] [InlineData("opack")] [InlineData("bplist")] [InlineData("protobuf")]
    [InlineData("mdns")] [InlineData("datastream")] [InlineData("mrp_capture")]
    public void Every_vector_file_loads_and_is_not_empty(string name) =>
        Assert.NotEmpty(Vectors.Load(name));

    [Fact]
    public void Opack_first_vector_keeps_packed_bytes() =>
        Assert.Equal("e4425f69455f68696443425f740a425f78307b425f63e2455f6842745309a10e",
            Vectors.Load("opack")[0].GetProperty("packed").GetString());

    [Fact]
    public void Opack_value_is_in_tagged_form_with_key_order_kept()
    {
        var first = Vectors.Load("opack")[0].GetProperty("value").GetProperty("dict")[0];
        Assert.Equal("_i", first[0].GetProperty("str").GetString());
        Assert.Equal("_hidC", first[1].GetProperty("str").GetString());
    }

    [Fact]
    public void Seqno_above_2_pow_63_survives_as_hex()
    {
        var v = Vectors.Load("datastream").Single(x => x.GetProperty("kind").GetString() == "sync2");
        string s = v.GetProperty("seqno").GetString()!;
        Assert.StartsWith("0x", s);
        Assert.Equal(0xAE5FA15BDB55C7AEUL, ulong.Parse(s.Substring(2), NumberStyles.HexNumber));
    }
}
