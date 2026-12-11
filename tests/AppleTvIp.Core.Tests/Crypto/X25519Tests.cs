using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Crypto;

public class X25519Tests
{
    private static byte[] H(string s) => Hex.Decode(s);

    [Fact]
    public void Rfc7748_5_2_vector_1() =>
        Assert.Equal(H("c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552"),
            X25519.SharedSecret(H("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4"),
                H("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c")));

    [Fact]
    public void Rfc7748_5_2_vector_2() =>
        Assert.Equal(H("95cbde9476e8907d7aade45cb4b873f88b595a68799fa152e6f8f7647aac7957"),
            X25519.SharedSecret(H("4b66e9d4d1b4673c5ad22691957d6af5c11b6421e0ea01d42ca4169e7918ba0d"),
                H("e5210f12786811d3f4b7959d0538ae2c31dbe7106fc03c3efc4cd549c715a493")));

    private static byte[] Iterate(int n)
    {
        var k = new byte[32]; k[0] = 9;
        var u = k;
        for (int i = 0; i < n; i++) { var next = X25519.SharedSecret(k, u); u = k; k = next; }
        return k;
    }

    [Fact]
    public void Rfc7748_5_2_iteration_x1() =>
        Assert.Equal(H("422c8e7a6227d7bca1350b3e2bb7279f7897b87bb6854b783c60e80311ae3079"), Iterate(1));

    [Fact]
    public void Rfc7748_5_2_iteration_x1000() =>
        Assert.Equal(H("684cf59ba83309552800ef566f2f4d3c1c3887c49360e3875f2eb94d99532c51"), Iterate(1000));

    private static readonly byte[] AlicePriv = H("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
    private static readonly byte[] AlicePub = H("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
    private static readonly byte[] BobPriv = H("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
    private static readonly byte[] BobPub = H("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
    private static readonly byte[] Shared = H("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");

    [Fact]
    public void Rfc7748_6_1_public_keys()
    {
        Assert.Equal(AlicePub, X25519.PublicKey(AlicePriv));
        Assert.Equal(BobPub, X25519.PublicKey(BobPriv));
    }

    [Fact]
    public void Rfc7748_6_1_shared_secret_both_sides()
    {
        Assert.Equal(Shared, X25519.SharedSecret(AlicePriv, BobPub));
        Assert.Equal(Shared, X25519.SharedSecret(BobPriv, AlicePub));
    }
}
