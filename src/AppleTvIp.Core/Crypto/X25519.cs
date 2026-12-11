namespace AppleTvIp.Core.Crypto
{
    /// <summary>X25519 Diffie-Hellman (RFC 7748) on BouncyCastle.</summary>
    public static class X25519
    {
        public static byte[] PublicKey(byte[] privateKey32)
        {
            var pub = new byte[32];
            Org.BouncyCastle.Math.EC.Rfc7748.X25519.ScalarMultBase(privateKey32, 0, pub, 0);
            return pub;
        }

        public static byte[] SharedSecret(byte[] privateKey32, byte[] peerPublicKey32)
        {
            var shared = new byte[32];
            Org.BouncyCastle.Math.EC.Rfc7748.X25519.ScalarMult(privateKey32, 0, peerPublicKey32, 0, shared, 0);
            return shared;
        }
    }
}
