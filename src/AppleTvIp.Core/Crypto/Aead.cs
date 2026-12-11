using System;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace AppleTvIp.Core.Crypto
{
    /// <summary>
    /// ChaCha20-Poly1305 AEAD (RFC 8439) and the nonce layouts Companion and AirPlay use
    /// (ported from src/crypto/aead.lua).
    /// </summary>
    public static class Aead
    {
        private const int TagLength = 16;

        /// <summary>Ciphertext followed by the 16-byte tag.</summary>
        public static byte[] Seal(byte[] key, byte[] nonce12, byte[] plaintext, byte[] aad) =>
            Run(true, key, nonce12, plaintext ?? new byte[0], aad);

        /// <summary>The plaintext, or null if the tag does not verify.</summary>
        public static byte[] Open(byte[] key, byte[] nonce12, byte[] sealedData, byte[] aad)
        {
            if (sealedData == null || sealedData.Length < TagLength) return null;
            try { return Run(false, key, nonce12, sealedData, aad); }
            catch (InvalidCipherTextException) { return null; }
        }

        /// <summary>4 zero bytes, then the label (pairing messages, e.g. "PS-Msg05").</summary>
        public static byte[] LabelNonce(string label)
        {
            byte[] l = Encoding.ASCII.GetBytes(label);
            var nonce = new byte[4 + l.Length];
            Buffer.BlockCopy(l, 0, nonce, 4, l.Length);
            return nonce;
        }

        /// <summary>8-byte little-endian counter, then 4 zero bytes (encrypted session frames).</summary>
        public static byte[] CounterNonce(ulong n)
        {
            var nonce = new byte[12];
            WriteLittleEndian(n, nonce, 0);
            return nonce;
        }

        /// <summary>4 zero bytes, then the 8-byte little-endian counter (AirPlay 2 HAP blocks).</summary>
        public static byte[] HapNonce(ulong n)
        {
            var nonce = new byte[12];
            WriteLittleEndian(n, nonce, 4);
            return nonce;
        }

        private static void WriteLittleEndian(ulong n, byte[] dest, int offset)
        {
            for (int i = 0; i < 8; i++) dest[offset + i] = (byte)(n >> (8 * i));
        }

        private static byte[] Run(bool encrypt, byte[] key, byte[] nonce, byte[] input, byte[] aad)
        {
            var cipher = new ChaCha20Poly1305();
            cipher.Init(encrypt, new AeadParameters(new KeyParameter(key), TagLength * 8, nonce, aad ?? new byte[0]));
            var output = new byte[cipher.GetOutputSize(input.Length)];
            int len = cipher.ProcessBytes(input, 0, input.Length, output, 0);
            cipher.DoFinal(output, len);
            return output;
        }
    }
}
