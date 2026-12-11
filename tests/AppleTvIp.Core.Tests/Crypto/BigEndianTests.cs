using System.Numerics;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Crypto;

public class BigEndianTests
{
    [Theory]
    [InlineData("7fff")]
    [InlineData("8000")]
    [InlineData("ffff")]
    [InlineData("01")]
    public void Minimal_bytes_round_trip(string hex)
    {
        var bytes = Hex.Decode(hex);
        Assert.Equal(bytes, BigEndian.ToUnsigned(BigEndian.FromUnsigned(bytes)));
    }

    [Fact]
    public void Leading_zeros_are_dropped_in_minimal_form() =>
        Assert.Equal(new byte[] { 0x01 }, BigEndian.ToUnsigned(BigEndian.FromUnsigned(Hex.Decode("0001"))));

    [Fact]
    public void High_bit_value_reads_as_positive() =>
        Assert.Equal(new BigInteger(0x8000), BigEndian.FromUnsigned(Hex.Decode("8000")));

    [Fact]
    public void A_384_byte_value_with_top_bit_set_round_trips()
    {
        var bytes = Enumerable.Range(0, 384).Select(i => (byte)(i * 7 + 0x80)).ToArray();
        bytes[0] = 0x80;
        Assert.Equal(bytes, BigEndian.ToUnsigned(BigEndian.FromUnsigned(bytes)));
    }

    [Fact]
    public void Zero_is_one_zero_byte() => Assert.Equal(new byte[] { 0x00 }, BigEndian.ToUnsigned(BigInteger.Zero));

    [Fact]
    public void Width_pads_on_the_left()
    {
        var padded = BigEndian.ToUnsigned(new BigInteger(0x0102), 384);
        Assert.Equal(384, padded.Length);
        Assert.Equal(0x01, padded[382]);
        Assert.Equal(0x02, padded[383]);
        Assert.All(padded.Take(382), b => Assert.Equal(0, b));
    }
}
