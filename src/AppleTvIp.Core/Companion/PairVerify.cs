using System;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Platform;
using static AppleTvIp.Core.Companion.PairingMessages;

namespace AppleTvIp.Core.Companion
{
    /// <summary>
    /// Companion pair-verify (every connect), ported from companion/pairing.lua. Gives the session
    /// keys <see cref="OutKey"/> and <see cref="InKey"/> for the encrypted channel. Every method
    /// throws <see cref="PairingException"/> on a protocol error.
    /// </summary>
    public sealed class PairVerify
    {
        private readonly Credentials _creds;
        private readonly IRandomSource _random;
        private readonly bool _airplay;
        private byte[] _secret, _public, _shared;

        public PairVerify(Credentials creds, IRandomSource random) : this(creds, random, false) { }

        /// <summary>
        /// With <paramref name="airplay"/> M1 and the result of OnM2 are raw TLV8 bodies for HTTP,
        /// the byte[] overloads take the raw TLV8 reply, and the channel keys come from
        /// <see cref="Derive"/> (OutKey and InKey are not set).
        /// </summary>
        public PairVerify(Credentials creds, IRandomSource random, bool airplay)
        {
            _creds = creds;
            _random = random;
            _airplay = airplay;
        }

        /// <summary>Key for frames we send (set by <see cref="OnM2"/>, final after <see cref="OnM4"/>).</summary>
        public byte[] OutKey { get; private set; }
        /// <summary>Key for frames we receive.</summary>
        public byte[] InKey { get; private set; }

        /// <summary>The PV_Start frame (AirPlay: the raw TLV8 body).</summary>
        public byte[] M1()
        {
            _secret = _random.Bytes(32);
            _public = X25519.PublicKey(_secret);
            return Wrap(_airplay, FrameType.PvStart,
                new[] { Item(Tlv8Type.State, new byte[] { 1 }), Item(Tlv8Type.PublicKey, _public) }, "_auTy", 4);
        }

        /// <summary>Checks the Apple TV's M2 and returns our M3 frame.</summary>
        public byte[] OnM2(OpackDict msg) => HandleM2(PairingData(msg));

        public byte[] OnM2(byte[] tlv) => HandleM2(TlvData(tlv));

        private byte[] HandleM2(System.Collections.Generic.Dictionary<byte, byte[]> items)
        {
            if (_secret == null) throw new InvalidOperationException("OnM2 before M1");
            if (ErrorCode(items) >= 0) throw new PairingException("Pair required");
            items.TryGetValue(Tlv8Type.PublicKey, out var atvPublic);
            items.TryGetValue(Tlv8Type.EncryptedData, out var encrypted);
            if (atvPublic == null || atvPublic.Length != 32 || encrypted == null)
                throw new PairingException("pair-verify M2 incomplete");

            byte[] shared = X25519.SharedSecret(_secret, atvPublic);
            byte[] key = Hkdf.Key(Ascii("Pair-Verify-Encrypt-Salt"), Ascii("Pair-Verify-Encrypt-Info"), shared);

            byte[] plain = Aead.Open(key, Aead.LabelNonce("PV-Msg02"), encrypted, new byte[0]);
            System.Collections.Generic.Dictionary<byte, byte[]> sub = null;
            if (plain != null)
            {
                try { sub = Tlv8.Decode(plain); }
                catch (FormatException) { sub = null; }
            }
            if (sub == null || !sub.TryGetValue(Tlv8Type.Identifier, out var id) || !sub.TryGetValue(Tlv8Type.Signature, out var signature))
                throw new PairingException("Pair required");
            if (!SameBytes(id, _creds.AtvId)) throw new PairingException("Pair required (different Apple TV)");
            if (!Ed25519.Verify(_creds.Ltpk, Concat(atvPublic, id, _public), signature))
                throw new PairingException("Apple TV signature invalid");

            byte[] ourSignature = Ed25519.Sign(_creds.Ltsk, Concat(_public, _creds.ClientId, atvPublic));
            byte[] inner = Tlv8.Encode(new[] { Item(Tlv8Type.Identifier, _creds.ClientId), Item(Tlv8Type.Signature, ourSignature) });
            byte[] m3 = Aead.Seal(key, Aead.LabelNonce("PV-Msg03"), inner, new byte[0]);

            _shared = shared;
            if (!_airplay)
            {
                OutKey = Hkdf.Key(new byte[0], Ascii("ClientEncrypt-main"), shared);
                InKey = Hkdf.Key(new byte[0], Ascii("ServerEncrypt-main"), shared);
            }
            return Wrap(_airplay, FrameType.PvNext, new[] { Item(Tlv8Type.State, new byte[] { 3 }), Item(Tlv8Type.EncryptedData, m3) }, null, 0);
        }

        public void OnM4(OpackDict msg) => HandleM4(PairingData(msg));

        public void OnM4(byte[] tlv) => HandleM4(TlvData(tlv));

        private static void HandleM4(System.Collections.Generic.Dictionary<byte, byte[]> items)
        {
            if (ErrorCode(items) >= 0) throw new PairingException("Pair required");
        }

        /// <summary>
        /// HKDF-SHA512 channel keys over the verify shared secret (pyatv verify2): { outKey, inKey }.
        /// Valid after OnM2.
        /// </summary>
        public byte[][] Derive(string salt, string outInfo, string inInfo)
        {
            if (_shared == null) throw new InvalidOperationException("Derive before OnM2");
            return new[]
            {
                Hkdf.Key(Ascii(salt), Ascii(outInfo), _shared),
                Hkdf.Key(Ascii(salt), Ascii(inInfo), _shared),
            };
        }
    }
}
