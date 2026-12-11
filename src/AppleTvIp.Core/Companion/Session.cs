using System;
using System.Collections.Generic;
using System.Globalization;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Crypto;

namespace AppleTvIp.Core.Companion
{
    /// <summary>
    /// The encrypted Companion session after pair-verify: E_OPACK frames sealed with
    /// ChaCha20-Poly1305, one nonce counter per direction (the 4-byte frame header is the AAD),
    /// carrying OPACK messages {_i = name, _t = type, _c = content, _x = transaction id}.
    /// _t is 1 for an event, 2 for a request and 3 for a response (ported from
    /// src/companion/session.lua). Not thread-safe: call it on the scheduler only.
    /// </summary>
    public sealed class Session
    {
        private readonly byte[] _outKey;
        private readonly byte[] _inKey;
        private readonly Action<byte[]> _write;
        private readonly Dictionary<long, Action<OpackDict, string>> _replies = new Dictionary<long, Action<OpackDict, string>>();
        private readonly Dictionary<string, Action<object, OpackDict>> _handlers = new Dictionary<string, Action<object, OpackDict>>();
        private long _xid;

        public Session(byte[] outKey, byte[] inKey, Action<byte[]> write)
        {
            _outKey = outKey;
            _inKey = inKey;
            _write = write;
            _xid = new Random().Next(0, 65536);
        }

        /// <summary>Optional: called with every incoming message.</summary>
        public Action<OpackDict> OnMessage { get; set; }

        /// <summary>Why the last <see cref="Receive"/> returned false.</summary>
        public string Error { get; private set; }

        /// <summary>Requests awaiting a reply.</summary>
        public int Pending => _replies.Count;

        internal ulong OutCounter { get; set; }
        internal ulong InCounter { get; set; }

        /// <summary>Seals an OPACK payload into an E_OPACK frame and advances the counter.</summary>
        internal byte[] SealFrame(byte[] plain)
        {
            byte[] header = Frame.Header(FrameType.EOpack, plain.Length + 16);
            byte[] sealedData = Aead.Seal(_outKey, Aead.CounterNonce(OutCounter), plain, header);
            OutCounter++;
            var frame = new byte[header.Length + sealedData.Length];
            Buffer.BlockCopy(header, 0, frame, 0, header.Length);
            Buffer.BlockCopy(sealedData, 0, frame, header.Length, sealedData.Length);
            return frame;
        }

        internal void Send(OpackDict msg) => _write(SealFrame(Opack.Encode(msg)));

        private static OpackDict Message(string name, long type, OpackDict content, long x)
        {
            var d = new OpackDict();
            d["_i"] = name;
            d["_t"] = type;
            d["_c"] = content ?? new OpackDict();
            d["_x"] = x;
            return d;
        }

        /// <summary>
        /// Sends a request; <paramref name="onReply"/> gets the reply, or (null, error) where the
        /// error is the response's _em. Null means fire and forget.
        /// </summary>
        public void Request(string name, OpackDict content, Action<OpackDict, string> onReply)
        {
            long x = ++_xid;
            if (onReply != null) _replies[x] = onReply;
            Send(Message(name, 2, content, x));
        }

        public void Event(string name, OpackDict content) => Send(Message(name, 1, content, ++_xid));

        /// <summary>A _hidC press (pressed) or release.</summary>
        public void Hid(int code, bool pressed)
        {
            var c = new OpackDict();
            c["_hBtS"] = pressed ? 1L : 2L;
            c["_hidC"] = (long)code;
            Request("_hidC", c, null);
        }

        public void OnEvent(string name, Action<object, OpackDict> handler) => _handlers[name] = handler;

        /// <summary>
        /// Decrypts and dispatches one incoming frame; frames must arrive in order. False sets
        /// <see cref="Error"/>.
        /// </summary>
        public bool Receive(byte frameType, byte[] header, byte[] payload)
        {
            if (frameType != FrameType.EOpack)
            {
                Error = "unexpected frame type " + frameType.ToString(CultureInfo.InvariantCulture);
                return false;
            }
            ulong n = InCounter++;
            byte[] plain = Aead.Open(_inKey, Aead.CounterNonce(n), payload, header);
            if (plain == null)
            {
                Error = "frame failed authentication";
                return false;
            }
            object msg;
            try { msg = Opack.Decode(plain, out _); }
            catch (Exception e) when (e is FormatException || e is ArgumentException)
            {
                Error = e.Message;
                return false;
            }
            Dispatch(msg);
            return true;
        }

        private void Dispatch(object value)
        {
            if (!(value is OpackDict msg)) return;
            OnMessage?.Invoke(msg);
            long type = msg["_t"] is object t && IsInt(t) ? Opack.Int(t) : 0;
            if (type == 3)
            {
                if (msg["_x"] == null || !IsInt(msg["_x"])) return;
                long x = Opack.Int(msg["_x"]);
                if (_replies.TryGetValue(x, out var cb))
                {
                    _replies.Remove(x);
                    object em = msg["_em"];
                    if (em != null) cb(null, em.ToString());
                    else cb(msg, null);
                }
            }
            else if (type == 1)
            {
                if (msg["_i"] is string name && _handlers.TryGetValue(name, out var h)) h(msg["_c"], msg);
            }
        }

        private static bool IsInt(object v) => v is long || v is int || v is OpackSized;
    }
}
