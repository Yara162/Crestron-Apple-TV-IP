using System;
using System.Numerics;

namespace AppleTvIp.Core.Crypto
{
    /// <summary>
    /// Unsigned big-endian bytes to BigInteger and back. netstandard2.0's BigInteger only reads
    /// and writes little-endian two's complement, so bytes are reversed and a sign byte handled.
    /// </summary>
    internal static class BigEndian
    {
        public static BigInteger FromUnsigned(byte[] bigEndian)
        {
            var little = new byte[bigEndian.Length + 1]; // trailing 0x00 keeps it positive
            for (int i = 0; i < bigEndian.Length; i++) little[i] = bigEndian[bigEndian.Length - 1 - i];
            return new BigInteger(little);
        }

        /// <summary>Minimal bytes, no leading zeros; zero is a single 0x00 (as srptools writes it).</summary>
        public static byte[] ToUnsigned(BigInteger value)
        {
            if (value.Sign < 0) throw new ArgumentOutOfRangeException(nameof(value), "negative");
            byte[] little = value.ToByteArray();
            int len = little.Length;
            while (len > 1 && little[len - 1] == 0) len--;
            var big = new byte[len];
            for (int i = 0; i < len; i++) big[i] = little[len - 1 - i];
            return big;
        }

        /// <summary>Left-padded with zeros to <paramref name="width"/> bytes.</summary>
        public static byte[] ToUnsigned(BigInteger value, int width)
        {
            byte[] minimal = ToUnsigned(value);
            if (minimal.Length > width) throw new ArgumentOutOfRangeException(nameof(width), "value too wide");
            var padded = new byte[width];
            Buffer.BlockCopy(minimal, 0, padded, width - minimal.Length, minimal.Length);
            return padded;
        }
    }
}
