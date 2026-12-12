using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AppleTvIp.Core.Codec;

namespace AppleTvIp.Core.AirPlay
{
    public sealed class DataFrame
    {
        public string Type;
        public string Command;
        public ulong Seqno;
        public byte[] Payload;
    }

    /// <summary>
    /// AirPlay 2 data stream channel frames, which carry MRP protobuf messages (pyatv
    /// protocols/airplay/channels.py; ported from src/airplay/datastream.lua). Each frame is a
    /// 32-byte big-endian header (size including the header, a 12-byte type "sync" or "rply" padded
    /// with zeros, a 4-byte command "comm" or zeros, seqno, padding) and a payload: a binary plist
    /// {params = {data = protobuf messages}}. Each message is prefixed with its varint length,
    /// except that a message starting with 0x08 (field 1, the type) takes the rest unprefixed.
    /// </summary>
    public static class DataStream
    {
        public const int HeaderSize = 32;

        private static byte[] Frame(string type, string command, ulong seqno, byte[] payload)
        {
            var f = new byte[HeaderSize + payload.Length];
            uint size = (uint)f.Length;
            for (int i = 0; i < 4; i++) f[i] = (byte)(size >> (24 - 8 * i));
            byte[] t = Encoding.ASCII.GetBytes(type);
            Buffer.BlockCopy(t, 0, f, 4, t.Length);
            byte[] c = Encoding.ASCII.GetBytes(command);
            Buffer.BlockCopy(c, 0, f, 16, c.Length);
            for (int i = 0; i < 8; i++) f[20 + i] = (byte)(seqno >> (56 - 8 * i));
            Buffer.BlockCopy(payload, 0, f, HeaderSize, payload.Length);
            return f;
        }

        public static byte[] EncodeSync(ulong seqno, IList<byte[]> protobufs)
        {
            var data = new MemoryStream();
            foreach (byte[] m in protobufs)
            {
                byte[] v = Protobuf.Varint(m.Length);
                data.Write(v, 0, v.Length);
                data.Write(m, 0, m.Length);
            }
            var inner = new BplistDict();
            inner.Set("data", data.ToArray());
            var root = new BplistDict();
            root.Set("params", inner);
            return Frame("sync", "comm", seqno, Bplist.Encode(root));
        }

        public static byte[] EncodeReply(ulong seqno) => Frame("rply", "", seqno, new byte[0]);

        /// <summary>The encoded messages in a frame payload (empty when it has no params.data).</summary>
        public static List<byte[]> Protobufs(byte[] payload)
        {
            var result = new List<byte[]>();
            if (payload.Length == 0) return result;
            var root = Bplist.Decode(payload) as BplistDict;
            var prms = root?.Get("params") as BplistDict;
            var data = prms?.Get("data") as byte[];
            if (data == null) return result;
            int pos = 0;
            while (pos < data.Length)
            {
                if (data[pos] == 0x08)
                {
                    result.Add(Slice(data, pos, data.Length - pos));
                    break;
                }
                long len;
                int start;
                try { len = Protobuf.ReadVarint(data, pos, out start); }
                catch (FormatException) { break; }
                if (len < 0 || len > data.Length - start) break;
                result.Add(Slice(data, start, (int)len));
                pos = start + (int)len;
            }
            return result;
        }

        internal static byte[] Slice(byte[] a, int pos, int len)
        {
            var r = new byte[len];
            Buffer.BlockCopy(a, pos, r, 0, len);
            return r;
        }
    }

    public sealed class DataStreamReader
    {
        /// <summary>The largest frame accepted, so a peer cannot stall the channel with a huge size.</summary>
        public const long MaxFrameSize = 16 * 1024 * 1024;

        private byte[] _buf = new byte[0];

        public void Push(byte[] plain)
        {
            var all = new byte[_buf.Length + plain.Length];
            Buffer.BlockCopy(_buf, 0, all, 0, _buf.Length);
            Buffer.BlockCopy(plain, 0, all, _buf.Length, plain.Length);
            _buf = all;
        }

        /// <summary>The next complete frame, or false. Throws FormatException on a bad size.</summary>
        public bool TryNext(out DataFrame frame)
        {
            frame = null;
            if (_buf.Length < DataStream.HeaderSize) return false;
            long size = ((long)_buf[0] << 24) | ((long)_buf[1] << 16) | ((long)_buf[2] << 8) | _buf[3];
            if (size < DataStream.HeaderSize || size > MaxFrameSize)
                throw new FormatException("datastream: bad frame size " + size);
            if (_buf.Length < size) return false;
            ulong seqno = 0;
            for (int i = 0; i < 8; i++) seqno = (seqno << 8) | _buf[20 + i];
            frame = new DataFrame
            {
                Type = Trim(_buf, 4, 12),
                Command = Trim(_buf, 16, 4),
                Seqno = seqno,
                Payload = DataStream.Slice(_buf, DataStream.HeaderSize, (int)size - DataStream.HeaderSize),
            };
            _buf = DataStream.Slice(_buf, (int)size, _buf.Length - (int)size);
            return true;
        }

        private static string Trim(byte[] b, int pos, int len)
        {
            int n = len;
            while (n > 0 && b[pos + n - 1] == 0) n--;
            return Encoding.ASCII.GetString(b, pos, n);
        }
    }
}
