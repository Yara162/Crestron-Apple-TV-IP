using System.Text.Json;
using AppleTvIp.Core.Crypto;

namespace AppleTvIp.Core.Tests.Crypto;

public class HkdfTests
{
    public static IEnumerable<object[]> Cases(string kind) =>
        Vectors.Load("hkdf").Where(v => v.GetProperty("kind").GetString() == kind).Select(v => new object[] { v });

    public static IEnumerable<object[]> KeyCases => Cases("key");
    public static IEnumerable<object[]> DeriveCases => Cases("derive");

    [Theory, MemberData(nameof(KeyCases))]
    public void Key_matches_pyatv_hkdf_expand(JsonElement v) =>
        Assert.Equal(Vectors.Bytes(v, "out"),
            Hkdf.Key(Vectors.Bytes(v, "salt"), Vectors.Bytes(v, "info"), Vectors.Bytes(v, "ikm")));

    [Theory, MemberData(nameof(DeriveCases))]
    public void Derive_matches_cryptography_hkdf_sha512(JsonElement v) =>
        Assert.Equal(Vectors.Bytes(v, "out"),
            Hkdf.Derive(Vectors.Bytes(v, "ikm"), Vectors.Bytes(v, "salt"), Vectors.Bytes(v, "info"),
                v.GetProperty("length").GetInt32()));

    [Fact]
    public void Derive_rejects_length_over_255_times_64() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Hkdf.Derive(new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 }, 255 * 64 + 1));
}
