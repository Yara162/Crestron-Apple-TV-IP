using System;

namespace AppleTvIp.Core.Codec
{
    /// <summary>Companion frame types (pyatv FrameType).</summary>
    public static class FrameType
    {
        public const byte Noop = 1, PsStart = 3, PsNext = 4, PvStart = 5, PvNext = 6,
            UOpack = 7, EOpack = 8, POpack = 9;
    }

    /// <summary>
    /// Companion framing: 1-byte type, 3-byte big-endian payload length, then the payload. For
    /// encrypted frames the length includes the 16-byte tag and the 4-byte header is the AEAD's
    /// associated data, so the reader hands the header back with each frame (src/codec/frame.lua).
    /// </summary>
    public static class Frame
    {
        public const int HeaderLength = 4;

        public static byte[] Header(byte frameType, int length)
        {
            if (length < 0 || length > 0xFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(length), "frame: length out of range");
            return new[] { frameType, (byte)(length >> 16), (byte)(length >> 8), (byte)length };
        }
    }

    /// <summary>Buffers bytes as they arrive from the socket and yields whole frames.</summary>
    public sealed class FrameReader
    {
        private byte[] _buf = new byte[1024];
        private int _start; // first unread byte
        private int _end;   // one past the last buffered byte

        public int Buffered => _end - _start;

        public void Push(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            if (_end + data.Length > _buf.Length)
            {
                int pending = Buffered;
                byte[] target = pending + data.Length > _buf.Length
                    ? new byte[Math.Max(_buf.Length * 2, pending + data.Length)]
                    : _buf;
                Buffer.BlockCopy(_buf, _start, target, 0, pending);
                _buf = target;
                _start = 0;
                _end = pending;
            }
            Buffer.BlockCopy(data, 0, _buf, _end, data.Length);
            _end += data.Length;
        }

        public bool TryNext(out byte frameType, out byte[] header, out byte[] payload)
        {
            frameType = 0; header = null; payload = null;
            if (Buffered < Frame.HeaderLength) return false;
            int length = (_buf[_start + 1] << 16) | (_buf[_start + 2] << 8) | _buf[_start + 3];
            if (Buffered < Frame.HeaderLength + length) return false;

            header = new byte[Frame.HeaderLength];
            Buffer.BlockCopy(_buf, _start, header, 0, Frame.HeaderLength);
            payload = new byte[length];
            Buffer.BlockCopy(_buf, _start + Frame.HeaderLength, payload, 0, length);
            frameType = header[0];
            _start += Frame.HeaderLength + length;
            if (_start == _end) _start = _end = 0;
            return true;
        }
    }
}
