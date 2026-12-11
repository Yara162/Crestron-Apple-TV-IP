using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace AppleTvIp.Core.Codec
{
    /// <summary>
    /// Apple binary property lists ("bplist00"), as used inside the Companion text-input (RTI)
    /// messages. The encoder follows Python plistlib's binary writer step by step, so its output is
    /// byte-identical to plistlib's (ported from src/codec/bplist.lua). Values: string, long, double,
    /// bool, byte[] (data), <see cref="BplistUid"/>, <see cref="BplistArray"/>, <see cref="BplistDict"/>.
    /// </summary>
    public static class Bplist
    {
        private const int MaxDepth = 64;

        // ------------------------------------------------------------------ encode

        private enum Kind { String, Int, Real, Bool, Data, Uid, Array, Dict }

        private static Kind KindOf(object v)
        {
            switch (v)
            {
                case string _: return Kind.String;
                case long _: case int _: return Kind.Int;
                case double _: case float _: return Kind.Real;
                case bool _: return Kind.Bool;
                case byte[] _: return Kind.Data;
                case BplistUid _: return Kind.Uid;
                case BplistArray _: return Kind.Array;
                case BplistDict _: return Kind.Dict;
                default: throw new ArgumentException("bplist: cannot encode " + (v?.GetType().Name ?? "null"));
            }
        }

        // plistlib shares equal scalars (str, int, float, bytes, bool); containers and UIDs are
        // shared only when they are the same object.
        private static string ScalarKey(object v, Kind k)
        {
            switch (k)
            {
                case Kind.String: return "s" + (string)v;
                case Kind.Int: return "i" + Convert.ToInt64(v).ToString(CultureInfo.InvariantCulture);
                case Kind.Real: return "r" + BitConverter.DoubleToInt64Bits(Convert.ToDouble(v)).ToString(CultureInfo.InvariantCulture);
                case Kind.Bool: return (bool)v ? "bt" : "bf";
                case Kind.Data: return "d" + Convert.ToBase64String((byte[])v);
                default: return null;
            }
        }

        private sealed class Ids
        {
            private readonly Dictionary<string, int> _scalars = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<object, int> _objects = new Dictionary<object, int>(new ReferenceComparer());

            public bool TryGet(object v, out int id)
            {
                string key = ScalarKey(v, KindOf(v));
                return key != null ? _scalars.TryGetValue(key, out id) : _objects.TryGetValue(v, out id);
            }

            public void Add(object v, int id)
            {
                string key = ScalarKey(v, KindOf(v));
                if (key != null) _scalars[key] = id; else _objects[v] = id;
            }

            public int Of(object v) => TryGet(v, out int id) ? id : throw new InvalidOperationException("bplist: unflattened object");
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }

        public static byte[] Encode(object root)
        {
            var objs = new List<object>();
            var ids = new Ids();
            Flatten(root, objs, ids);

            int refSize = CountToSize((ulong)objs.Count);
            var o = new MemoryStream();
            o.Write(Encoding.ASCII.GetBytes("bplist00"), 0, 8);
            var offsets = new long[objs.Count];

            for (int i = 0; i < objs.Count; i++)
            {
                offsets[i] = o.Position;
                object v = objs[i];
                switch (KindOf(v))
                {
                    case Kind.Bool: o.WriteByte((bool)v ? (byte)0x09 : (byte)0x08); break;
                    case Kind.Int:
                        long n = Convert.ToInt64(v);
                        if (n < 0) { o.WriteByte(0x13); WriteBig(o, (ulong)n, 8); }
                        else if (n < 1L << 8) { o.WriteByte(0x10); WriteBig(o, (ulong)n, 1); }
                        else if (n < 1L << 16) { o.WriteByte(0x11); WriteBig(o, (ulong)n, 2); }
                        else if (n < 1L << 32) { o.WriteByte(0x12); WriteBig(o, (ulong)n, 4); }
                        else { o.WriteByte(0x13); WriteBig(o, (ulong)n, 8); }
                        break;
                    case Kind.Real:
                        o.WriteByte(0x23);
                        WriteBig(o, (ulong)BitConverter.DoubleToInt64Bits(Convert.ToDouble(v)), 8);
                        break;
                    case Kind.Data:
                        var data = (byte[])v;
                        SizeHeader(o, 0x40, (ulong)data.Length);
                        o.Write(data, 0, data.Length);
                        break;
                    case Kind.String:
                        var s = (string)v;
                        if (IsAscii(s))
                        {
                            SizeHeader(o, 0x50, (ulong)s.Length);
                            o.Write(Encoding.ASCII.GetBytes(s), 0, s.Length);
                        }
                        else
                        {
                            byte[] u = Encoding.BigEndianUnicode.GetBytes(s);
                            SizeHeader(o, 0x60, (ulong)(u.Length / 2));
                            o.Write(u, 0, u.Length);
                        }
                        break;
                    case Kind.Uid:
                        long uid = ((BplistUid)v).Value;
                        if (uid < 1L << 8) { o.WriteByte(0x80); WriteBig(o, (ulong)uid, 1); }
                        else if (uid < 1L << 16) { o.WriteByte(0x81); WriteBig(o, (ulong)uid, 2); }
                        else if (uid < 1L << 32) { o.WriteByte(0x83); WriteBig(o, (ulong)uid, 4); }
                        else { o.WriteByte(0x87); WriteBig(o, (ulong)uid, 8); }
                        break;
                    case Kind.Array:
                        var a = (BplistArray)v;
                        SizeHeader(o, 0xA0, (ulong)a.Count);
                        foreach (var item in a) WriteBig(o, (ulong)ids.Of(item), refSize);
                        break;
                    case Kind.Dict:
                        var d = (BplistDict)v;
                        SizeHeader(o, 0xD0, (ulong)d.Count);
                        foreach (var kv in d) WriteBig(o, (ulong)ids.Of(kv.Key), refSize);
                        foreach (var kv in d) WriteBig(o, (ulong)ids.Of(kv.Value), refSize);
                        break;
                }
            }

            long tableOffset = o.Position;
            int offsetSize = CountToSize((ulong)tableOffset);
            foreach (long off in offsets) WriteBig(o, (ulong)off, offsetSize);
            o.Write(new byte[6], 0, 6);
            o.WriteByte((byte)offsetSize);
            o.WriteByte((byte)refSize);
            WriteBig(o, (ulong)objs.Count, 8);
            WriteBig(o, (ulong)ids.Of(root), 8);
            WriteBig(o, (ulong)tableOffset, 8);
            return o.ToArray();
        }

        private static void Flatten(object v, List<object> objs, Ids ids)
        {
            if (ids.TryGet(v, out _)) return;
            ids.Add(v, objs.Count);
            objs.Add(v);
            if (v is BplistDict d)
            {
                foreach (var kv in d) Flatten(kv.Key, objs, ids);
                foreach (var kv in d) Flatten(kv.Value, objs, ids);
            }
            else if (v is BplistArray a)
            {
                foreach (var item in a) Flatten(item, objs, ids);
            }
        }

        private static int CountToSize(ulong n) => n < 1UL << 8 ? 1 : n < 1UL << 16 ? 2 : n < 1UL << 32 ? 4 : 8;

        private static void SizeHeader(MemoryStream o, int token, ulong n)
        {
            if (n < 15) { o.WriteByte((byte)(token | (int)n)); return; }
            o.WriteByte((byte)(token | 0x0F));
            if (n < 1UL << 8) { o.WriteByte(0x10); WriteBig(o, n, 1); }
            else if (n < 1UL << 16) { o.WriteByte(0x11); WriteBig(o, n, 2); }
            else if (n < 1UL << 32) { o.WriteByte(0x12); WriteBig(o, n, 4); }
            else { o.WriteByte(0x13); WriteBig(o, n, 8); }
        }

        private static void WriteBig(MemoryStream o, ulong v, int size)
        {
            for (int i = size - 1; i >= 0; i--) o.WriteByte((byte)(v >> (8 * i)));
        }

        private static bool IsAscii(string s)
        {
            foreach (char c in s) if (c >= 0x80) return false;
            return true;
        }

        // ------------------------------------------------------------------ decode

        public static object Decode(byte[] data)
        {
            if (data == null || data.Length < 40 || Encoding.ASCII.GetString(data, 0, 8) != "bplist00")
                throw new FormatException("bplist: not a binary plist");
            return new Reader(data).ReadTop();
        }

        private sealed class Reader
        {
            private readonly byte[] _data;
            private readonly int _offsetSize, _refSize;
            private readonly ulong _count, _top, _tableOffset;
            private int _depth;
            // Decoded objects by reference, as plistlib caches them: shared references decode once,
            // so a hostile file cannot make the work grow exponentially.
            private readonly Dictionary<ulong, object> _decoded = new Dictionary<ulong, object>();
            private readonly HashSet<ulong> _inProgress = new HashSet<ulong>();

            public Reader(byte[] data)
            {
                _data = data;
                int t = data.Length - 26;
                _offsetSize = data[t];
                _refSize = data[t + 1];
                _count = Uint(t + 2, 8);
                _top = Uint(t + 10, 8);
                _tableOffset = Uint(t + 18, 8);
                if (_offsetSize < 1 || _offsetSize > 8 || _refSize < 1 || _refSize > 8)
                    throw new FormatException("bplist: bad trailer");
                ulong limit = (ulong)(data.Length - 32);
                if (_count > limit || _tableOffset > limit || _tableOffset + _count * (ulong)_offsetSize > limit)
                    throw new FormatException("bplist: offset table out of range");
            }

            public object ReadTop() => Read(_top);

            private ulong Uint(long pos, int n)
            {
                if (pos < 0 || n < 0 || pos + n > _data.Length) throw new FormatException("bplist: truncated");
                ulong v = 0;
                for (int i = 0; i < n; i++) v = (v << 8) | _data[pos + i];
                return v;
            }

            private long OffsetOf(ulong reference)
            {
                if (reference >= _count) throw new FormatException("bplist: reference out of range");
                ulong off = Uint((long)(_tableOffset + reference * (ulong)_offsetSize), _offsetSize);
                if (off >= (ulong)_data.Length) throw new FormatException("bplist: object offset out of range");
                return (long)off;
            }

            private long Length(ref long pos, int low)
            {
                if (low != 0x0F) return low;
                if (pos >= _data.Length || (_data[pos] & 0xF0) != 0x10) throw new FormatException("bplist: bad length");
                int n = 1 << (_data[pos] & 0x0F);
                if (n > 8) throw new FormatException("bplist: bad length");
                ulong len = Uint(pos + 1, n);
                pos += 1 + n;
                if (len > (ulong)_data.Length) throw new FormatException("bplist: truncated");
                return (long)len;
            }

            private byte[] Slice(long pos, long len)
            {
                if (pos + len > _data.Length) throw new FormatException("bplist: truncated");
                var b = new byte[len];
                Buffer.BlockCopy(_data, (int)pos, b, 0, (int)len);
                return b;
            }

            private object Read(ulong reference)
            {
                if (_decoded.TryGetValue(reference, out object cached)) return cached;
                if (!_inProgress.Add(reference)) throw new FormatException("bplist: reference cycle");
                object value = ReadUncached(reference);
                _inProgress.Remove(reference);
                _decoded[reference] = value;
                return value;
            }

            private object ReadUncached(ulong reference)
            {
                if (++_depth > MaxDepth) throw new FormatException("bplist: nested too deeply");
                long pos = OffsetOf(reference);
                int marker = _data[pos];
                int hi = marker >> 4, lo = marker & 0x0F;
                object v;
                if (marker == 0x08) v = false;
                else if (marker == 0x09) v = true;
                else if (hi == 0x1)
                {
                    if (lo > 3) throw new FormatException("bplist: unsupported integer size");
                    int n = 1 << lo;
                    ulong raw = Uint(pos + 1, n);
                    v = (long)raw; // 8 bytes: two's complement
                }
                else if (hi == 0x2)
                {
                    if (lo == 2) v = (double)BitConverter.ToSingle(BitConverter.GetBytes((uint)Uint(pos + 1, 4)), 0);
                    else if (lo == 3) v = BitConverter.Int64BitsToDouble((long)Uint(pos + 1, 8));
                    else throw new FormatException("bplist: unsupported real size");
                }
                else if (hi == 0x4)
                {
                    long p = pos + 1;
                    long n = Length(ref p, lo);
                    v = Slice(p, n);
                }
                else if (hi == 0x5)
                {
                    long p = pos + 1;
                    long n = Length(ref p, lo);
                    byte[] raw = Slice(p, n);
                    var chars = new char[raw.Length];
                    for (int i = 0; i < raw.Length; i++) chars[i] = (char)raw[i];
                    v = new string(chars);
                }
                else if (hi == 0x6)
                {
                    long p = pos + 1;
                    long n = Length(ref p, lo);
                    v = Encoding.BigEndianUnicode.GetString(Slice(p, 2 * n));
                }
                else if (hi == 0x8) v = new BplistUid((long)Uint(pos + 1, lo + 1));
                else if (hi == 0xA)
                {
                    long p = pos + 1;
                    long n = Length(ref p, lo);
                    var a = new BplistArray();
                    for (long i = 0; i < n; i++) a.Add(Read(Uint(p + i * _refSize, _refSize)));
                    v = a;
                }
                else if (hi == 0xD)
                {
                    long p = pos + 1;
                    long n = Length(ref p, lo);
                    var d = new BplistDict();
                    for (long i = 0; i < n; i++)
                    {
                        object key = Read(Uint(p + i * _refSize, _refSize));
                        if (!(key is string k)) throw new FormatException("bplist: dictionary key is not a string");
                        d.Set(k, Read(Uint(p + (n + i) * _refSize, _refSize)));
                    }
                    v = d;
                }
                else throw new FormatException(string.Format(CultureInfo.InvariantCulture, "bplist: unsupported marker 0x{0:x2}", marker));
                _depth--;
                return v;
            }
        }

        /// <summary>
        /// Follows keys from the keyed archive's $top through UID references (pyatv's
        /// read_archive_properties); null if any step is missing.
        /// </summary>
        public static object ArchiveGet(object archive, params string[] path)
        {
            if (!(archive is BplistDict root) || !(root.Get("$objects") is BplistArray objects)) return null;
            object element = root.Get("$top");
            foreach (string key in path)
            {
                if (!(element is BplistDict d)) return null;
                element = d.Get(key);
                if (element is BplistUid uid)
                    element = uid.Value >= 0 && uid.Value < objects.Count ? objects[(int)uid.Value] : null;
                if (element == null) return null;
            }
            return element;
        }
    }
}
