using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AppleTvIp.Core.Codec
{
    /// <summary>
    /// OPACK, Apple's compact binary serialization used by the Companion protocol, ported from
    /// src/codec/opack.lua (itself following pyatv's opack.py). The encoder never writes
    /// back-references; the decoder resolves them with pyatv's numbering and only accepts tags
    /// OPACK defines.
    /// </summary>
    public static class Opack
    {
        /// <summary>Deeper nesting than this is rejected, so hostile input cannot overflow the stack.</summary>
        public const int MaxDepth = 64;

        public static OpackKind Kind(object v)
        {
            switch (v)
            {
                case OpackNull _: return OpackKind.Null;
                case bool _: return OpackKind.Bool;
                case long _: case int _: case OpackSized _: return OpackKind.Int;
                case double _: case float _: return OpackKind.Float;
                case string _: return OpackKind.String;
                case byte[] _: return OpackKind.Bytes;
                case OpackUuid _: return OpackKind.Uuid;
                case OpackArray _: return OpackKind.Array;
                case OpackDict _: return OpackKind.Dict;
                default: throw new ArgumentException("opack: not an OPACK value: " + (v?.GetType().Name ?? "null"));
            }
        }

        public static long Int(object v)
        {
            switch (v)
            {
                case long l: return l;
                case int i: return i;
                case OpackSized s: return s.Value;
                default: throw new ArgumentException("opack: not an integer");
            }
        }

        // ------------------------------------------------------------------ encode

        public static byte[] Encode(object value)
        {
            var out_ = new MemoryStream();
            Write(value, out_);
            return out_.ToArray();
        }

        private static void Write(object v, MemoryStream o)
        {
            switch (Kind(v))
            {
                case OpackKind.Null: o.WriteByte(0x04); break;
                case OpackKind.Bool: o.WriteByte((bool)v ? (byte)0x01 : (byte)0x02); break;
                case OpackKind.Int:
                    if (v is OpackSized s)
                    {
                        o.WriteByte((byte)(0x30 + Log2(s.Size)));
                        WriteLittleEndian(o, (ulong)s.Value, s.Size);
                    }
                    else WriteInt(Int(v), o);
                    break;
                case OpackKind.Float:
                    o.WriteByte(0x36);
                    WriteLittleEndian(o, (ulong)BitConverter.DoubleToInt64Bits(Convert.ToDouble(v, CultureInfo.InvariantCulture)), 8);
                    break;
                case OpackKind.String:
                    byte[] text = Encoding.UTF8.GetBytes((string)v);
                    WriteLength(o, 0x40, StringSizes, text.Length);
                    o.Write(text, 0, text.Length);
                    break;
                case OpackKind.Bytes:
                    byte[] data = (byte[])v;
                    WriteLength(o, 0x70, BytesSizes, data.Length);
                    o.Write(data, 0, data.Length);
                    break;
                case OpackKind.Uuid:
                    o.WriteByte(0x05);
                    o.Write(((OpackUuid)v).Bytes, 0, 16);
                    break;
                case OpackKind.Array:
                    var a = (OpackArray)v;
                    o.WriteByte((byte)(0xD0 + Math.Min(a.Count, 15)));
                    foreach (var x in a) Write(x, o);
                    if (a.Count >= 15) o.WriteByte(0x03);
                    break;
                case OpackKind.Dict:
                    var d = (OpackDict)v;
                    o.WriteByte((byte)(0xE0 + Math.Min(d.Count, 15)));
                    foreach (var kv in d) { Write(kv.Key, o); Write(kv.Value, o); }
                    if (d.Count >= 15) o.WriteByte(0x03);
                    break;
            }
        }

        private static void WriteInt(long v, MemoryStream o)
        {
            if (v >= 0 && v < 0x28) o.WriteByte((byte)(v + 8));
            else if (v >= 0 && v <= 0xFF) { o.WriteByte(0x30); WriteLittleEndian(o, (ulong)v, 1); }
            else if (v >= 0 && v <= 0xFFFF) { o.WriteByte(0x31); WriteLittleEndian(o, (ulong)v, 2); }
            else if (v >= 0 && v <= 0xFFFFFFFF) { o.WriteByte(0x32); WriteLittleEndian(o, (ulong)v, 4); }
            else { o.WriteByte(0x33); WriteLittleEndian(o, (ulong)v, 8); }
        }

        // (tag, size of the length field) after the inline lengths 0..0x20
        private static readonly int[][] StringSizes = { new[] { 0x61, 1 }, new[] { 0x62, 2 }, new[] { 0x63, 3 }, new[] { 0x64, 4 } };
        private static readonly int[][] BytesSizes = { new[] { 0x91, 1 }, new[] { 0x92, 2 }, new[] { 0x93, 4 }, new[] { 0x94, 8 } };

        private static void WriteLength(MemoryStream o, int smallBase, int[][] sizes, int len)
        {
            if (len <= 0x20) { o.WriteByte((byte)(smallBase + len)); return; }
            foreach (var s in sizes)
            {
                if (s[1] >= 4 || len < (1L << (8 * s[1])))
                {
                    o.WriteByte((byte)s[0]);
                    WriteLittleEndian(o, (ulong)len, s[1]);
                    return;
                }
            }
        }

        private static void WriteLittleEndian(MemoryStream o, ulong v, int size)
        {
            for (int i = 0; i < size; i++) o.WriteByte((byte)(v >> (8 * i)));
        }

        private static int Log2(int size) => size == 1 ? 0 : size == 2 ? 1 : size == 4 ? 2 : 3;

        // ------------------------------------------------------------------ decode

        /// <summary>Decodes one value; <paramref name="rest"/> is whatever follows it.</summary>
        public static object Decode(byte[] data, out byte[] rest)
        {
            if (data == null) throw new FormatException("opack: no input");
            var reader = new Reader(data);
            object value = reader.Read(0);
            rest = new byte[data.Length - reader.Pos];
            Buffer.BlockCopy(data, reader.Pos, rest, 0, rest.Length);
            return value;
        }

        private sealed class Reader
        {
            private readonly byte[] _data;
            private readonly List<object> _refs = new List<object>();
            private readonly HashSet<string> _seen = new HashSet<string>();
            public int Pos;

            public Reader(byte[] data) { _data = data; }

            private void Need(long n)
            {
                if (n < 0 || Pos + n > _data.Length) throw new FormatException("opack: truncated input");
            }

            private ulong ReadLittleEndian(int size)
            {
                Need(size);
                ulong v = 0;
                for (int i = 0; i < size; i++) v |= (ulong)_data[Pos + i] << (8 * i);
                Pos += size;
                return v;
            }

            private byte[] Take(long len)
            {
                Need(len);
                var raw = new byte[len];
                Buffer.BlockCopy(_data, Pos, raw, 0, (int)len);
                Pos += (int)len;
                return raw;
            }

            // pyatv rules: strings, bytes, UUIDs, sized integers and floats are referenceable, once each.
            private void Remember(string kind, string raw, object value)
            {
                if (_seen.Add(kind + ":" + raw)) _refs.Add(value);
            }

            public object Read(int depth)
            {
                if (depth > MaxDepth) throw new FormatException("opack: nested too deeply");
                Need(1);
                int tag = _data[Pos++];

                if (tag == 0x01) return true;
                if (tag == 0x02) return false;
                if (tag == 0x04) return OpackNull.Value;

                if (tag == 0x05)
                {
                    byte[] raw = Take(16);
                    var u = new OpackUuid(raw);
                    Remember("uuid", Convert.ToBase64String(raw), u);
                    return u;
                }

                if (tag == 0x06) // absolute time; pyatv reads it as an integer
                {
                    long t = (long)ReadLittleEndian(8);
                    Remember("int", t.ToString(CultureInfo.InvariantCulture), t);
                    return t;
                }

                if (tag >= 0x08 && tag <= 0x2F) return (long)(tag - 8);

                if (tag >= 0x30 && tag <= 0x33)
                {
                    int size = 1 << (tag - 0x30);
                    long v = (long)ReadLittleEndian(size); // 8 bytes: two's complement, as Lua's "<i8"
                    byte[] minimal = Encode(v);
                    object result = minimal.Length == size + 1 && minimal[0] == tag ? (object)v : new OpackSized(v, size);
                    Remember("int", v.ToString(CultureInfo.InvariantCulture), result);
                    return result;
                }

                if (tag == 0x35 || tag == 0x36)
                {
                    double d = tag == 0x35
                        ? BitConverter.ToSingle(BitConverter.GetBytes((uint)ReadLittleEndian(4)), 0)
                        : BitConverter.Int64BitsToDouble((long)ReadLittleEndian(8));
                    Remember("float", d.ToString("R", CultureInfo.InvariantCulture), d);
                    return d;
                }

                if (tag >= 0x40 && tag <= 0x64)
                {
                    long len = tag <= 0x60 ? tag - 0x40 : (long)ReadLittleEndian(tag - 0x60);
                    byte[] raw = Take(len);
                    string s = Encoding.UTF8.GetString(raw);
                    Remember("string", Convert.ToBase64String(raw), s);
                    return s;
                }

                if (tag >= 0x70 && tag <= 0x94)
                {
                    ulong ulen = tag <= 0x90 ? (ulong)(tag - 0x70) : ReadLittleEndian(1 << (tag - 0x91));
                    if (ulen > int.MaxValue) throw new FormatException("opack: truncated input");
                    byte[] raw = Take((long)ulen);
                    Remember("bytes", Convert.ToBase64String(raw), raw);
                    return raw;
                }

                if (tag >= 0xA0 && tag <= 0xC4)
                {
                    long index = tag <= 0xC0 ? tag - 0xA0 : (long)ReadLittleEndian(tag - 0xC0);
                    if (index < 0 || index >= _refs.Count)
                        throw new FormatException("opack: reference to unknown index " + index);
                    return _refs[(int)index];
                }

                if (tag >= 0xD0 && tag <= 0xDF)
                {
                    var arr = new OpackArray();
                    int count = tag & 0x0F;
                    if (count == 0x0F)
                    {
                        while (true)
                        {
                            Need(1);
                            if (_data[Pos] == 0x03) { Pos++; break; }
                            arr.Add(Read(depth + 1));
                        }
                    }
                    else for (int i = 0; i < count; i++) arr.Add(Read(depth + 1));
                    return arr;
                }

                if (tag >= 0xE0 && tag <= 0xEF)
                {
                    var dict = new OpackDict();
                    int count = tag & 0x0F;
                    if (count == 0x0F)
                    {
                        while (true)
                        {
                            Need(1);
                            if (_data[Pos] == 0x03) { Pos++; break; }
                            object k = Read(depth + 1);
                            dict[k] = Read(depth + 1);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < count; i++)
                        {
                            object k = Read(depth + 1);
                            dict[k] = Read(depth + 1);
                        }
                    }
                    return dict;
                }

                throw new FormatException(string.Format(CultureInfo.InvariantCulture, "opack: unknown tag 0x{0:x2}", tag));
            }
        }
    }
}
