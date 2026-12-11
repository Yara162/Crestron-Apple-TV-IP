using System;
using System.Text;

namespace AppleTvIp.Core.Util
{
    /// <summary>Hexadecimal text to bytes and back (lowercase output).</summary>
    public static class Hex
    {
        public static byte[] Decode(string hex)
        {
            if (hex == null) throw new FormatException("hex string is null");
            if (hex.Length % 2 != 0) throw new FormatException("hex string has odd length");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)((Nibble(hex[2 * i]) << 4) | Nibble(hex[2 * i + 1]));
            return bytes;
        }

        public static string Encode(byte[] data)
        {
            var sb = new StringBuilder(data.Length * 2);
            foreach (byte b in data) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static int Nibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            throw new FormatException("not a hex digit: '" + c + "'");
        }
    }
}
