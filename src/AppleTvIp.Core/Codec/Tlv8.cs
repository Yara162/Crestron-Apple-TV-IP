using System;
using System.Collections.Generic;
using System.IO;

namespace AppleTvIp.Core.Codec
{
    /// <summary>TLV8 item types used by HomeKit-style pairing.</summary>
    public static class Tlv8Type
    {
        public const byte Method = 0x00, Identifier = 0x01, Salt = 0x02, PublicKey = 0x03,
            Proof = 0x04, EncryptedData = 0x05, State = 0x06, Error = 0x07,
            Backoff = 0x08, Signature = 0x0A, Name = 0x11, Flags = 0x13;
    }

    /// <summary>
    /// TLV8 as used by HomeKit-style pairing: 1-byte type, 1-byte length, value. Values longer
    /// than 255 bytes are split into consecutive items of the same type; decoding joins repeated
    /// types back together, as pyatv does (ported from src/codec/tlv8.lua).
    /// </summary>
    public static class Tlv8
    {
        public static byte[] Encode(IEnumerable<KeyValuePair<byte, byte[]>> items)
        {
            var out_ = new MemoryStream();
            foreach (var item in items)
            {
                byte[] value = item.Value ?? new byte[0];
                if (value.Length == 0)
                {
                    out_.WriteByte(item.Key);
                    out_.WriteByte(0);
                    continue;
                }
                for (int pos = 0; pos < value.Length; pos += 255)
                {
                    int n = Math.Min(255, value.Length - pos);
                    out_.WriteByte(item.Key);
                    out_.WriteByte((byte)n);
                    out_.Write(value, pos, n);
                }
            }
            return out_.ToArray();
        }

        public static Dictionary<byte, byte[]> Decode(byte[] data)
        {
            var parts = new Dictionary<byte, MemoryStream>();
            int pos = 0;
            while (pos < data.Length)
            {
                if (pos + 1 >= data.Length) throw new FormatException("tlv8: truncated header");
                byte tag = data[pos];
                int len = data[pos + 1];
                if (pos + 2 + len > data.Length) throw new FormatException("tlv8: truncated value");
                if (!parts.TryGetValue(tag, out var ms)) parts[tag] = ms = new MemoryStream();
                ms.Write(data, pos + 2, len);
                pos += 2 + len;
            }
            var result = new Dictionary<byte, byte[]>();
            foreach (var kv in parts) result[kv.Key] = kv.Value.ToArray();
            return result;
        }
    }
}
