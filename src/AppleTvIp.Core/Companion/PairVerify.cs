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
        private byte[] _secret, _public;

        public PairVerify(Credentials creds, IRandomSource random)
        {
            _creds = creds;
            _random = random;
        }

        /// <summary>Key for frames we send (set by <see cref="OnM2"/>, final after <see cref="OnM4"/>).</summary>
        public byte[] OutKey { get; private set; }
        /// <summary>Key for frames we receive.</summary>
        public byte[] InKey { get; private set; }

        /// <summary>The PV_Start frame.</summary>
        public byte[] M1()
        {
            _secret = _random.Bytes(32);
            _public = X25519.PublicKey(_secret);
            return AuthFrame(FrameType.PvStart,
                new[] { Item(Tlv8Type.State, new byte[] { 1 }), Item(Tlv8Type.PublicKey, _public) }, "_auTy", 4);
        }

        /// <summary>Checks the Apple TV's M2 and returns our M3 frame.</summary>
        public byte[] OnM2(OpackDict msg)
        {
            if (_secret == null) throw new InvalidOperationException("OnM2 before M1");
            var items = PairingData(msg);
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

            OutKey = Hkdf.Key(new byte[0], Ascii("ClientEncrypt-main"), shared);
            InKey = Hkdf.Key(new byte[0], Ascii("ServerEncrypt-main"), shared);
            return AuthFrame(FrameType.PvNext, new[] { Item(Tlv8Type.State, new byte[] { 3 }), Item(Tlv8Type.EncryptedData, m3) }, null, 0);
        }

        public void OnM4(OpackDict msg)
        {
            var items = PairingData(msg);
            if (ErrorCode(items) >= 0) throw new PairingException("Pair required");
        }
    }
}
