using System;
using System.Collections.Generic;
using System.Threading;
using AppleTvIp.Core.Codec;

namespace AppleTvIp.Core.Companion
{
    /// <summary>A pairing protocol error. The message is the text the Lua plugin reports (for example "Wrong PIN").</summary>
    public sealed class PairingException : Exception
    {
        public PairingException(string message) : base(message) { }
    }

    /// <summary>Message building and parsing shared by <see cref="PairSetup"/> and <see cref="PairVerify"/>.</summary>
    internal static class PairingMessages
    {
        // pyatv starts the transaction id at a random 16-bit value; it needs no cryptographic quality.
        private static int _nextX = (int)((uint)Guid.NewGuid().GetHashCode() & 0xFFFF);

        /// <summary>Frame bytes for an auth message: OPACK dict {_pd = tlv, extraKey, _x}.</summary>
        public static byte[] AuthFrame(byte frameType, IEnumerable<KeyValuePair<byte, byte[]>> tlvItems, string extraKey, long extraValue)
        {
            var d = new OpackDict();
            d["_pd"] = Tlv8.Encode(tlvItems);
            if (extraKey != null) d[extraKey] = extraValue;
            d["_x"] = (long)Interlocked.Increment(ref _nextX);
            byte[] payload = Opack.Encode(d);
            byte[] header = Frame.Header(frameType, payload.Length);
            var frame = new byte[header.Length + payload.Length];
            Buffer.BlockCopy(header, 0, frame, 0, header.Length);
            Buffer.BlockCopy(payload, 0, frame, header.Length, payload.Length);
            return frame;
        }

        /// <summary>A message to send: a Companion auth frame, or for AirPlay the TLV8 body alone.</summary>
        public static byte[] Wrap(bool airplay, byte frameType, IEnumerable<KeyValuePair<byte, byte[]>> tlvItems, string extraKey, long extraValue) =>
            airplay ? Tlv8.Encode(tlvItems) : AuthFrame(frameType, tlvItems, extraKey, extraValue);

        /// <summary>The TLV8 items in a raw AirPlay body.</summary>
        public static Dictionary<byte, byte[]> TlvData(byte[] tlv)
        {
            if (tlv == null) throw new PairingException("no pairing data in message");
            try { return Tlv8.Decode(tlv); }
            catch (FormatException e) { throw new PairingException(e.Message); }
        }

        /// <summary>The TLV8 items in a received message's _pd.</summary>
        public static Dictionary<byte, byte[]> PairingData(OpackDict msg)
        {
            if (msg == null || !(msg["_pd"] is byte[] pd)) throw new PairingException("no pairing data in message");
            try { return Tlv8.Decode(pd); }
            catch (FormatException e) { throw new PairingException(e.Message); }
        }

        /// <summary>The error code in the TLV items, or -1 if there is none.</summary>
        public static int ErrorCode(Dictionary<byte, byte[]> items) =>
            items.TryGetValue(Tlv8Type.Error, out var e) && e.Length > 0 ? e[0] : -1;

        public static KeyValuePair<byte, byte[]> Item(byte type, byte[] value) => new KeyValuePair<byte, byte[]>(type, value);

        public static byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);

        public static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public static byte[] Concat(params byte[][] parts)
        {
            int n = 0;
            foreach (var p in parts) n += p.Length;
            var r = new byte[n];
            int pos = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, r, pos, p.Length); pos += p.Length; }
            return r;
        }
    }
}
