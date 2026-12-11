using System;
using System.Collections;
using System.Collections.Generic;

namespace AppleTvIp.Core.Codec
{
    /// <summary>OPACK null.</summary>
    public sealed class OpackNull
    {
        public static readonly OpackNull Value = new OpackNull();
        private OpackNull() { }
        public override string ToString() => "null";
    }

    /// <summary>An integer that arrived in a wider encoding than needed; re-encodes the same way.</summary>
    public sealed class OpackSized
    {
        public OpackSized(long value, int size)
        {
            if (size != 1 && size != 2 && size != 4 && size != 8)
                throw new ArgumentOutOfRangeException(nameof(size), "opack: size must be 1, 2, 4 or 8");
            Value = value;
            Size = size;
        }

        public long Value { get; }
        public int Size { get; }
    }

    /// <summary>A 16-byte UUID.</summary>
    public sealed class OpackUuid
    {
        public OpackUuid(byte[] bytes16)
        {
            if (bytes16 == null || bytes16.Length != 16) throw new ArgumentException("opack: uuid must be 16 bytes");
            Bytes = bytes16;
        }

        public byte[] Bytes { get; }
    }

    public sealed class OpackArray : List<object> { }

    /// <summary>
    /// Dictionary that keeps insertion order (as Apple's messages do). String keys compare
    /// ordinally, integer keys by value; the indexer returns null for a missing key.
    /// </summary>
    public sealed class OpackDict : IEnumerable<KeyValuePair<object, object>>
    {
        private readonly List<object> _keys = new List<object>();
        private readonly Dictionary<object, object> _values = new Dictionary<object, object>(KeyComparer.Instance);

        public int Count => _keys.Count;

        public void Add(object key, object value) => this[key] = value;

        public bool ContainsKey(object key) => _values.ContainsKey(Normalize(key));

        public object this[object key]
        {
            get => _values.TryGetValue(Normalize(key), out var v) ? v : null;
            set
            {
                key = Normalize(key);
                if (!_values.ContainsKey(key)) _keys.Add(key);
                _values[key] = value;
            }
        }

        public IEnumerator<KeyValuePair<object, object>> GetEnumerator()
        {
            foreach (var k in _keys) yield return new KeyValuePair<object, object>(k, _values[k]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private static object Normalize(object key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key is int i) return (long)i;
            if (key is OpackSized s) return s.Value;
            return key;
        }

        private sealed class KeyComparer : IEqualityComparer<object>
        {
            public static readonly KeyComparer Instance = new KeyComparer();
            public new bool Equals(object a, object b) =>
                a is string sa && b is string sb ? string.Equals(sa, sb, StringComparison.Ordinal) : object.Equals(a, b);
            public int GetHashCode(object o) => o is string s ? StringComparer.Ordinal.GetHashCode(s) : o.GetHashCode();
        }
    }

    public enum OpackKind { Null, Bool, Int, Float, String, Bytes, Uuid, Array, Dict }
}
