using System.Text;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Companion;

public class CredentialsTests
{
    // Made-up values in pyatv's format (ltpk:ltsk:atv_id:client_id, all hex).
    private const string AtvIdText = "5D797FD3-3538-427E-A47B-A32FC6CF3A6A";
    private const string ClientIdText = "0a0b0c0d-1111-2222-3333-444455556666";
    private static readonly string LtpkHex = string.Concat(Enumerable.Repeat("11", 32));
    private static readonly string LtskHex = string.Concat(Enumerable.Repeat("22", 32));
    private static readonly string AtvIdHex = Hex.Encode(Encoding.ASCII.GetBytes(AtvIdText));
    private static readonly string ClientIdHex = Hex.Encode(Encoding.ASCII.GetBytes(ClientIdText));
    private static readonly string Text = LtpkHex + ":" + LtskHex + ":" + AtvIdHex + ":" + ClientIdHex;

    [Fact]
    public void Parse_and_Format_round_trip_a_pyatv_credential_string()
    {
        var c = Credentials.Parse(Text);

        Assert.Equal(Hex.Decode(LtpkHex), c.Ltpk);
        Assert.Equal(Hex.Decode(LtskHex), c.Ltsk);
        Assert.Equal(AtvIdText, Encoding.ASCII.GetString(c.AtvId));
        Assert.Equal(ClientIdText, Encoding.ASCII.GetString(c.ClientId));
        Assert.Equal(Text, c.Format());
    }

    [Fact]
    public void Surrounding_whitespace_is_ignored() =>
        Assert.NotNull(Credentials.Parse("  " + Text + "\n"));

    [Fact]
    public void Format_writes_lowercase_hex()
    {
        var c = Credentials.Parse(Text.ToUpperInvariant());

        Assert.Equal(Text, c.Format());
    }

    public static IEnumerable<object[]> BadInputs()
    {
        string ltpk31 = string.Concat(Enumerable.Repeat("11", 31));
        yield return new object[] { "three fields", LtpkHex + ":" + LtskHex + ":" + AtvIdHex };
        yield return new object[] { "odd hex", LtpkHex + ":" + LtskHex + "a:" + AtvIdHex + ":" + ClientIdHex };
        yield return new object[] { "non-hex", LtpkHex + ":" + LtskHex + ":zz:" + ClientIdHex };
        yield return new object[] { "31-byte ltpk", ltpk31 + ":" + LtskHex + ":" + AtvIdHex + ":" + ClientIdHex };
        yield return new object[] { "empty", "" };
    }

    [Theory]
    [MemberData(nameof(BadInputs))]
    public void Parse_rejects_bad_input(string name, string s) =>
        Assert.Throws<FormatException>(() => Credentials.Parse(s));

    [Fact]
    public void Three_fields_report_the_field_count_message() =>
        Assert.Equal(
            "credentials need 4 fields separated by ':'",
            Assert.Throws<FormatException>(() => Credentials.Parse(LtpkHex + ":" + LtskHex + ":" + AtvIdHex)).Message);

    [Fact]
    public void Empty_string_reports_the_field_count_message() =>
        Assert.Equal(
            "credentials need 4 fields separated by ':'",
            Assert.Throws<FormatException>(() => Credentials.Parse("")).Message);

    [Fact]
    public void Odd_length_field_reports_which_field_is_not_hex() =>
        Assert.Equal(
            "credentials field 2 is not hex",
            Assert.Throws<FormatException>(() => Credentials.Parse(LtpkHex + ":" + LtskHex + "a:" + AtvIdHex + ":" + ClientIdHex)).Message);

    [Fact]
    public void Non_hex_field_reports_which_field_is_not_hex() =>
        Assert.Equal(
            "credentials field 3 is not hex",
            Assert.Throws<FormatException>(() => Credentials.Parse(LtpkHex + ":" + LtskHex + ":zz:" + ClientIdHex)).Message);

    [Fact]
    public void Empty_field_reports_which_field_is_not_hex() =>
        Assert.Equal(
            "credentials field 4 is not hex",
            Assert.Throws<FormatException>(() => Credentials.Parse(LtpkHex + ":" + LtskHex + ":" + AtvIdHex + ":")).Message);

    [Fact]
    public void Short_ltpk_reports_the_key_length_message() =>
        Assert.Equal(
            "credentials keys must be 32 bytes",
            Assert.Throws<FormatException>(() => Credentials.Parse(string.Concat(Enumerable.Repeat("11", 31)) + ":" + LtskHex + ":" + AtvIdHex + ":" + ClientIdHex)).Message);

    [Fact]
    public void Null_reports_credentials_missing() =>
        Assert.Equal("credentials missing", Assert.Throws<FormatException>(() => Credentials.Parse(null)).Message);
}
