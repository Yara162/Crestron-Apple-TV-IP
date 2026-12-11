using Bc = Org.BouncyCastle.Math.EC.Rfc8032.Ed25519;

namespace AppleTvIp.Core.Crypto
{
    /// <summary>Ed25519 signatures (RFC 8032) on BouncyCastle.</summary>
    public static class Ed25519
    {
        public static byte[] PublicKey(byte[] seed32)
        {
            var pub = new byte[Bc.PublicKeySize];
            Bc.GeneratePublicKey(seed32, 0, pub, 0);
            return pub;
        }

        public static byte[] Sign(byte[] seed32, byte[] message)
        {
            var sig = new byte[Bc.SignatureSize];
            Bc.Sign(seed32, 0, message, 0, message.Length, sig, 0);
            return sig;
        }

        /// <summary>False (never an exception) for a bad signature or wrong-sized inputs.</summary>
        public static bool Verify(byte[] publicKey32, byte[] message, byte[] signature)
        {
            if (publicKey32 == null || publicKey32.Length != Bc.PublicKeySize) return false;
            if (signature == null || signature.Length != Bc.SignatureSize) return false;
            try { return Bc.Verify(signature, 0, publicKey32, 0, message, 0, message.Length); }
            catch (System.Exception) { return false; }
        }
    }
}
