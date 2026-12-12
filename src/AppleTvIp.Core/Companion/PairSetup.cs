using System;
using System.Globalization;
using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Platform;
using static AppleTvIp.Core.Companion.PairingMessages;

namespace AppleTvIp.Core.Companion
{
    /// <summary>
    /// Companion pair-setup (PIN, once per Apple TV), following pyatv 0.18.0 as ported in
    /// companion/pairing.lua. Messages are built and checked here; sending and receiving is the
    /// caller's job. Unlike pyatv this checks the Apple TV's SRP proof (M4) and its signature (M6).
    /// M5 carries our display name (TLV 0x11, an OPACK {name = ...}), which the Apple TV shows
    /// under Settings > Remotes and Devices. Every method throws <see cref="PairingException"/>
    /// on a protocol error.
    /// </summary>
    public sealed class PairSetup
    {
        public const string DisplayName = "Apple TV to Crestron IP Plugin";

        private readonly IRandomSource _random;
        private byte[] _salt, _serverKey, _ltsk, _sessionKey, _pairingId;
        private SrpClient _client;

        private readonly bool _airplay;

        public PairSetup(IRandomSource random) : this(random, false) { }

        /// <summary>
        /// With <paramref name="airplay"/> the M1, M3 and M5 results are raw TLV8 bodies for HTTP
        /// (not Companion frames) and the OnM2/OnM4/OnM6 byte[] overloads take the raw TLV8 reply.
        /// </summary>
        public PairSetup(IRandomSource random, bool airplay)
        {
            _random = random;
            _airplay = airplay;
        }

        /// <summary>The PS_Start frame (AirPlay: the raw TLV8 body).</summary>
        public byte[] M1() => Wrap(_airplay, FrameType.PsStart,
            new[] { Item(Tlv8Type.Method, new byte[] { 0 }), Item(Tlv8Type.State, new byte[] { 1 }) }, "_pwTy", 1);

        public void OnM2(OpackDict msg) => HandleM2(PairingData(msg));

        public void OnM2(byte[] tlv) => HandleM2(TlvData(tlv));

        private void HandleM2(System.Collections.Generic.Dictionary<byte, byte[]> items)
        {
            int code = ErrorCode(items);
            if (code >= 0)
                throw new PairingException(code == 6
                    ? "Apple TV is busy or pairing is not available"
                    : "Apple TV refused pairing (error " + code.ToString(CultureInfo.InvariantCulture) + ")");
            items.TryGetValue(Tlv8Type.Salt, out _salt);
            items.TryGetValue(Tlv8Type.PublicKey, out _serverKey);
            if (_salt == null || _serverKey == null) throw new PairingException("pairing M2 missing salt or key");
        }

        /// <summary>The PS_Next frame with A and M1. This is the slow step (SRP).</summary>
        public byte[] M3(string pin)
        {
            if (_salt == null) throw new InvalidOperationException("M3 before OnM2");
            // Like pyatv, the long-term Ed25519 seed doubles as the SRP secret a.
            _ltsk = _random.Bytes(32);
            _client = new SrpClient("Pair-Setup", pin ?? "", _ltsk);
            byte[] m1 = _client.Process(_serverKey, _salt);
            if (m1 == null) throw new PairingException("SRP failed");
            return Wrap(_airplay, FrameType.PsNext, new[]
            {
                Item(Tlv8Type.State, new byte[] { 3 }),
                Item(Tlv8Type.PublicKey, _client.PublicKey()),
                Item(Tlv8Type.Proof, m1),
            }, "_pwTy", 1);
        }

        public void OnM4(OpackDict msg) => HandleM4(PairingData(msg));

        public void OnM4(byte[] tlv) => HandleM4(TlvData(tlv));

        private void HandleM4(System.Collections.Generic.Dictionary<byte, byte[]> items)
        {
            if (_client == null) throw new InvalidOperationException("OnM4 before M3");
            if (ErrorCode(items) >= 0) throw new PairingException("Wrong PIN");
            if (!items.TryGetValue(Tlv8Type.Proof, out var proof) || !_client.VerifyServer(proof))
                throw new PairingException("Wrong PIN");
        }

        /// <summary>The PS_Next frame with our identity, signature and display name, encrypted.</summary>
        public byte[] M5()
        {
            if (_client?.SessionKey == null) throw new InvalidOperationException("M5 before M3");
            byte[] k = _client.SessionKey;
            _pairingId = Ascii(NewUuid());
            _sessionKey = Hkdf.Key(Ascii("Pair-Setup-Encrypt-Salt"), Ascii("Pair-Setup-Encrypt-Info"), k);
            byte[] controllerX = Hkdf.Key(Ascii("Pair-Setup-Controller-Sign-Salt"), Ascii("Pair-Setup-Controller-Sign-Info"), k);
            byte[] publicKey = Ed25519.PublicKey(_ltsk);
            byte[] signature = Ed25519.Sign(_ltsk, Concat(controllerX, _pairingId, publicKey));

            var name = new OpackDict();
            name["name"] = DisplayName;
            byte[] inner = Tlv8.Encode(new[]
            {
                Item(Tlv8Type.Identifier, _pairingId),
                Item(Tlv8Type.PublicKey, publicKey),
                Item(Tlv8Type.Signature, signature),
                Item(Tlv8Type.Name, Opack.Encode(name)),
            });
            byte[] encrypted = Aead.Seal(_sessionKey, Aead.LabelNonce("PS-Msg05"), inner, new byte[0]);
            return Wrap(_airplay, FrameType.PsNext,
                new[] { Item(Tlv8Type.State, new byte[] { 5 }), Item(Tlv8Type.EncryptedData, encrypted) }, "_pwTy", 1);
        }

        /// <summary>Checks the Apple TV's identity and signature and returns the new credentials.</summary>
        public Credentials OnM6(OpackDict msg) => HandleM6(PairingData(msg));

        public Credentials OnM6(byte[] tlv) => HandleM6(TlvData(tlv));

        private Credentials HandleM6(System.Collections.Generic.Dictionary<byte, byte[]> items)
        {
            int code = ErrorCode(items);
            if (code >= 0)
                throw new PairingException("Apple TV refused pairing (error " + code.ToString(CultureInfo.InvariantCulture) + ")");
            if (_sessionKey == null) throw new InvalidOperationException("OnM6 before M5");

            items.TryGetValue(Tlv8Type.EncryptedData, out var encrypted);
            byte[] plain = Aead.Open(_sessionKey, Aead.LabelNonce("PS-Msg06"), encrypted ?? new byte[0], new byte[0]);
            if (plain == null) throw new PairingException("pairing M6 did not decrypt");

            System.Collections.Generic.Dictionary<byte, byte[]> sub;
            try { sub = Tlv8.Decode(plain); }
            catch (FormatException) { throw new PairingException("pairing M6 incomplete"); }
            sub.TryGetValue(Tlv8Type.Identifier, out var atvId);
            sub.TryGetValue(Tlv8Type.PublicKey, out var atvLtpk);
            sub.TryGetValue(Tlv8Type.Signature, out var signature);
            if (atvId == null || atvLtpk == null || atvLtpk.Length != 32 || signature == null)
                throw new PairingException("pairing M6 incomplete");

            byte[] accessoryX = Hkdf.Key(Ascii("Pair-Setup-Accessory-Sign-Salt"), Ascii("Pair-Setup-Accessory-Sign-Info"), _client.SessionKey);
            if (!Ed25519.Verify(atvLtpk, Concat(accessoryX, atvId, atvLtpk), signature))
                throw new PairingException("Apple TV signature invalid");
            return new Credentials { Ltpk = atvLtpk, Ltsk = _ltsk, AtvId = atvId, ClientId = _pairingId };
        }

        // A UUID-format string from 16 random bytes (version 4 layout).
        private string NewUuid()
        {
            byte[] b = _random.Bytes(16);
            b[6] = (byte)((b[6] & 0x0F) | 0x40);
            b[8] = (byte)((b[8] & 0x3F) | 0x80);
            var sb = new StringBuilder(36);
            for (int i = 0; i < 16; i++)
            {
                if (i == 4 || i == 6 || i == 8 || i == 10) sb.Append('-');
                sb.Append(b[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
