using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AppleTvIp.Core.Codec
{
    /// <summary>Decoded raw values per field number, in order: varint → long; fixed64, fixed32 and length-delimited → byte[].</summary>
    public sealed class ProtoFields : Dictionary<int, List<object>> { }

    public enum ProtoKind { Varint, String, Bytes, Double, Float, Msg }

    /// <summary>
    /// One field to encode: Varint takes a long or bool; String a string (UTF-8); Bytes a byte[];
    /// Double/Float a number; Msg a list of items or already-encoded bytes.
    /// </summary>
    public sealed class ProtoItem
    {
        public ProtoItem(int field, ProtoKind kind, object value) { Field = field; Kind = kind; Value = value; }
        public int Field { get; }
        public ProtoKind Kind { get; }
        public object Value { get; }
    }

    /// <summary>
    /// Protocol Buffers wire format, schemaless, for the MRP messages carried over AirPlay 2
    /// (ported from src/codec/protobuf.lua). Field helpers return the last value for a field
    /// (protobuf's rule for a singular field), or null.
    /// </summary>
    public static class Protobuf
    {
        public static long ReadVarint(byte[] data, int pos, out int next)
        {
            ulong result = 0;
            int shift = 0;
            for (int i = pos; i < pos + 10; i++)
            {
                if (i >= data.Length) throw new FormatException("protobuf: truncated varint");
                byte b = data[i];
                if (shift < 64) result |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) { next = i + 1; return (long)result; }
                shift += 7;
            }
            throw new FormatException("protobuf: varint too long");
        }

        public static ProtoFields Decode(byte[] data)
        {
            var fields = new ProtoFields();
            int pos = 0;
            while (pos < data.Length)
            {
                long key = ReadVarint(data, pos, out pos);
                long n = (long)((ulong)key >> 3);
                int wire = (int)(key & 7);
                if (n == 0) throw new FormatException("protobuf: field number 0");
                if (n > int.MaxValue) throw new FormatException("protobuf: field number too large");
                object value;
                if (wire == 0) value = ReadVarint(data, pos, out pos);
                else if (wire == 2)
                {
                    long size = ReadVarint(data, pos, out pos);
                    if (size < 0 || size > data.Length - pos) throw new FormatException("protobuf: truncated field " + n);
                    value = Slice(data, pos, (int)size);
                    pos += (int)size;
                }
                else if (wire == 1 || wire == 5)
                {
                    int size = wire == 1 ? 8 : 4;
                    if (size > data.Length - pos) throw new FormatException("protobuf: truncated field " + n);
                    value = Slice(data, pos, size);
                    pos += size;
                }
                else throw new FormatException("protobuf: unsupported wire type " + wire);

                if (!fields.TryGetValue((int)n, out var list)) fields[(int)n] = list = new List<object>();
                list.Add(value);
            }
            return fields;
        }

        private static byte[] Slice(byte[] data, int pos, int size)
        {
            var b = new byte[size];
            Buffer.BlockCopy(data, pos, b, 0, size);
            return b;
        }

        private static object Last(ProtoFields f, int n) =>
            f != null && f.TryGetValue(n, out var list) && list.Count > 0 ? list[list.Count - 1] : null;

        public static string Str(ProtoFields f, int n) => Last(f, n) is byte[] b ? Encoding.UTF8.GetString(b) : null;

        public static long? Int(ProtoFields f, int n) => Last(f, n) is long v ? v : (long?)null;

        public static bool? Bool(ProtoFields f, int n)
        {
            long? v = Int(f, n);
            return v.HasValue ? v.Value != 0 : (bool?)null;
        }

        public static double? Double(ProtoFields f, int n) =>
            Last(f, n) is byte[] b && b.Length == 8 ? BitConverter.Int64BitsToDouble(ReadLittle(b)) : (double?)null;

        public static float? Float(ProtoFields f, int n) =>
            Last(f, n) is byte[] b && b.Length == 4 ? BitConverter.ToSingle(BitConverter.GetBytes((uint)ReadLittle(b)), 0) : (float?)null;

        /// <summary>The last occurrence of submessage n, decoded; null if absent or malformed.</summary>
        public static ProtoFields Msg(ProtoFields f, int n)
        {
            if (!(Last(f, n) is byte[] b)) return null;
            try { return Decode(b); }
            catch (FormatException) { return null; }
        }

        public static List<object> All(ProtoFields f, int n) =>
            f != null && f.TryGetValue(n, out var list) ? list : new List<object>();

        private static long ReadLittle(byte[] b)
        {
            ulong v = 0;
            for (int i = 0; i < b.Length; i++) v |= (ulong)b[i] << (8 * i);
            return (long)v;
        }

        // ------------------------------------------------------------------ encode

        /// <summary>Varint; negative values take 10 bytes, as protobuf writes them.</summary>
        public static byte[] Varint(long value)
        {
            var o = new MemoryStream();
            ulong v = (ulong)value;
            do
            {
                byte b = (byte)(v & 0x7F);
                v >>= 7;
                o.WriteByte(v != 0 ? (byte)(b | 0x80) : b);
            } while (v != 0);
            return o.ToArray();
        }

        public static byte[] Encode(IEnumerable<ProtoItem> items)
        {
            var o = new MemoryStream();
            foreach (var item in items)
            {
                long n = item.Field;
                switch (item.Kind)
                {
                    case ProtoKind.Varint:
                        long v = item.Value is bool flag ? (flag ? 1 : 0) : Convert.ToInt64(item.Value);
                        Write(o, Varint(n << 3));
                        Write(o, Varint(v));
                        break;
                    case ProtoKind.Double:
                        Write(o, Varint((n << 3) | 1));
                        Write(o, LittleEndian((ulong)BitConverter.DoubleToInt64Bits(Convert.ToDouble(item.Value)), 8));
                        break;
                    case ProtoKind.Float:
                        Write(o, Varint((n << 3) | 5));
                        Write(o, BitConverter.IsLittleEndian
                            ? BitConverter.GetBytes(Convert.ToSingle(item.Value))
                            : Reverse(BitConverter.GetBytes(Convert.ToSingle(item.Value))));
                        break;
                    case ProtoKind.String:
                    case ProtoKind.Bytes:
                    case ProtoKind.Msg:
                        byte[] payload;
                        if (item.Value is string s) payload = Encoding.UTF8.GetBytes(s);
                        else if (item.Value is IEnumerable<ProtoItem> sub) payload = Encode(sub);
                        else payload = (byte[])item.Value;
                        Write(o, Varint((n << 3) | 2));
                        Write(o, Varint(payload.Length));
                        Write(o, payload);
                        break;
                    default:
                        throw new ArgumentException("protobuf: unknown kind " + item.Kind);
                }
            }
            return o.ToArray();
        }

        private static void Write(MemoryStream o, byte[] b) => o.Write(b, 0, b.Length);

        private static byte[] LittleEndian(ulong v, int size)
        {
            var b = new byte[size];
            for (int i = 0; i < size; i++) b[i] = (byte)(v >> (8 * i));
            return b;
        }

        private static byte[] Reverse(byte[] b) { Array.Reverse(b); return b; }
    }
}
