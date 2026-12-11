using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests;

public class HexTests
{
    [Fact]
    public void Decode_reads_lowercase_hex() =>
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x10 }, Hex.Decode("00ff10"));

    [Fact]
    public void Encode_writes_lowercase_hex() =>
        Assert.Equal("00ff10", Hex.Encode(new byte[] { 0x00, 0xFF, 0x10 }));

    [Fact]
    public void Decode_accepts_mixed_case() =>
        Assert.Equal(new byte[] { 0xAB, 0xCD }, Hex.Decode("ABcd"));

    [Theory]
    [InlineData("abc")]
    [InlineData("zz")]
    public void Decode_rejects_odd_length_and_non_hex(string bad) =>
        Assert.Throws<FormatException>(() => Hex.Decode(bad));

    [Fact]
    public void Decode_of_empty_is_empty() => Assert.Empty(Hex.Decode(""));
}
