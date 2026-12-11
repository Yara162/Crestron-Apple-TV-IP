using System.Collections.Generic;

namespace AppleTvIp.Core.Codec
{
    /// <summary>A keyed-archive object reference (CF$UID).</summary>
    public sealed class BplistUid
    {
        public BplistUid(long value) { Value = value; }
        public long Value { get; }
    }

    public sealed class BplistArray : List<object> { }

    /// <summary>Ordered dictionary; decoded dictionaries keep the file's key order.</summary>
    public sealed class BplistDict : List<KeyValuePair<string, object>>
    {
        public BplistDict() { }

        /// <summary>The value for <paramref name="key"/>, or null.</summary>
        public object Get(string key)
        {
            foreach (var kv in this) if (kv.Key == key) return kv.Value;
            return null;
        }

        /// <summary>Replaces the value of an existing key, or appends it.</summary>
        public void Set(string key, object value)
        {
            for (int i = 0; i < Count; i++)
            {
                if (this[i].Key == key) { this[i] = new KeyValuePair<string, object>(key, value); return; }
            }
            Add(new KeyValuePair<string, object>(key, value));
        }
    }
}
