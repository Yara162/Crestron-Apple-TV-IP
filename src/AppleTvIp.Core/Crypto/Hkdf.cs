using System;
using System.Security.Cryptography;

namespace AppleTvIp.Core.Crypto
{
    /// <summary>HKDF with HMAC-SHA-512 (RFC 5869).</summary>
    public static class Hkdf
    {
        private const int HashLength = 64;

        public static byte[] Derive(byte[] ikm, byte[] salt, byte[] info, int length)
        {
            if (length < 0 || length > 255 * HashLength)
                throw new ArgumentOutOfRangeException(nameof(length), "HKDF output is at most 255 * 64 bytes");
            salt = salt == null || salt.Length == 0 ? new byte[HashLength] : salt;
            info = info ?? new byte[0];

            byte[] prk;
            using (var extract = new HMACSHA512(salt)) prk = extract.ComputeHash(ikm ?? new byte[0]);

            var output = new byte[length];
            var previous = new byte[0];
            using (var expand = new HMACSHA512(prk))
            {
                for (int done = 0, counter = 1; done < length; counter++)
                {
                    var input = new byte[previous.Length + info.Length + 1];
                    Buffer.BlockCopy(previous, 0, input, 0, previous.Length);
                    Buffer.BlockCopy(info, 0, input, previous.Length, info.Length);
                    input[input.Length - 1] = (byte)counter;
                    previous = expand.ComputeHash(input);
                    int n = Math.Min(HashLength, length - done);
                    Buffer.BlockCopy(previous, 0, output, done, n);
                    done += n;
                }
            }
            return output;
        }

        /// <summary>pyatv's hkdf_expand(salt, info, secret): 32 bytes.</summary>
        public static byte[] Key(byte[] salt, byte[] info, byte[] secret) => Derive(secret, salt, info, 32);
    }
}
