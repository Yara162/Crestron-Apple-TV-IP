using System.Text.Json;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Crypto;

public class Ed25519Tests
{
    private static byte[] H(string s) => Hex.Decode(s);

    // RFC 8032 section 7.1, tests 1-3: seed, public, message, signature
    public static readonly object[][] Rfc =
    {
        new object[] { "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60",
            "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b" },
        new object[] { "4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb",
            "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72",
            "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00" },
        new object[] { "c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7",
            "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82",
            "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a" },
    };

    [Theory, MemberData(nameof(Rfc))]
    public void Rfc8032_public_key(string seed, string pub, string msg, string sig) =>
        Assert.Equal(H(pub), Ed25519.PublicKey(H(seed)));

    [Theory, MemberData(nameof(Rfc))]
    public void Rfc8032_sign(string seed, string pub, string msg, string sig) =>
        Assert.Equal(H(sig), Ed25519.Sign(H(seed), H(msg)));

    [Theory, MemberData(nameof(Rfc))]
    public void Rfc8032_verify(string seed, string pub, string msg, string sig) =>
        Assert.True(Ed25519.Verify(H(pub), H(msg), H(sig)));

    public static IEnumerable<object[]> CryptographyCases => Vectors.Load("ed25519").Select(v => new object[] { v });

    [Theory, MemberData(nameof(CryptographyCases))]
    public void Cryptography_vectors(JsonElement v)
    {
        Assert.Equal(Vectors.Bytes(v, "public"), Ed25519.PublicKey(Vectors.Bytes(v, "seed")));
        Assert.Equal(Vectors.Bytes(v, "sig"), Ed25519.Sign(Vectors.Bytes(v, "seed"), Vectors.Bytes(v, "msg")));
        Assert.True(Ed25519.Verify(Vectors.Bytes(v, "public"), Vectors.Bytes(v, "msg"), Vectors.Bytes(v, "sig")));
    }

    private static readonly byte[] Pub = H((string)Rfc[1][1]);
    private static readonly byte[] Msg = H((string)Rfc[1][2]);
    private static readonly byte[] Sig = H((string)Rfc[1][3]);
    private static byte[] Flip(byte[] b, int i) { var c = (byte[])b.Clone(); c[i] ^= 1; return c; }

    [Fact] public void Verify_rejects_flipped_message_bit() => Assert.False(Ed25519.Verify(Pub, Flip(Msg, 0), Sig));
    [Fact] public void Verify_rejects_flipped_bit_in_R() => Assert.False(Ed25519.Verify(Pub, Msg, Flip(Sig, 0)));
    [Fact] public void Verify_rejects_flipped_bit_in_S() => Assert.False(Ed25519.Verify(Pub, Msg, Flip(Sig, 39)));
    [Fact] public void Verify_rejects_wrong_public_key() => Assert.False(Ed25519.Verify(H((string)Rfc[0][1]), Msg, Sig));
    [Fact] public void Verify_rejects_63_byte_signature() => Assert.False(Ed25519.Verify(Pub, Msg, Sig.Take(63).ToArray()));
    [Fact] public void Verify_rejects_31_byte_public_key() => Assert.False(Ed25519.Verify(Pub.Take(31).ToArray(), Msg, Sig));

    [Fact]
    public void Verify_rejects_non_canonical_S_plus_L()
    {
        var l = H("edd3f55c1a631258d69cf7a2def9de1400000000000000000000000000000010");
        var sig = (byte[])Sig.Clone();
        int carry = 0;
        for (int i = 0; i < 32; i++)
        {
            int sum = sig[32 + i] + l[i] + carry;
            sig[32 + i] = (byte)sum;
            carry = sum >> 8;
        }
        Assert.False(Ed25519.Verify(Pub, Msg, sig));
    }
}
