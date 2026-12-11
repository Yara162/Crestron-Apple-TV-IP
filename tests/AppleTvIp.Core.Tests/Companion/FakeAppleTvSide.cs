using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Crypto;

namespace AppleTvIp.Core.Tests.Companion;

/// <summary>
/// The Apple TV's half of pair-setup and pair-verify (ported from the helpers at the top of
/// tests/test_pairing.lua, plus an SRP server so a whole setup can be driven end to end).
/// Each method takes our frame and returns the Apple TV's reply as a decoded OPACK message;
/// <see cref="Reply"/> turns that into frame bytes for a fake socket.
/// </summary>
internal sealed class FakeAppleTvSide
{
    public static readonly byte[] AtvSeed = Enumerable.Repeat((byte)5, 32).ToArray();
    public static readonly byte[] AtvLtpk = Ed25519.PublicKey(AtvSeed);
    public static readonly byte[] AtvId = Encoding.ASCII.GetBytes("5D797FD3-3538-427E-A47B-A32FC6CF3A6A");
    public static readonly byte[] OurSeed = Enumerable.Repeat((byte)6, 32).ToArray();
    public static readonly byte[] OurLtpk = Ed25519.PublicKey(OurSeed);
    public static readonly byte[] OurClientId = Encoding.ASCII.GetBytes("0a0b0c0d-1111-2222-3333-444455556666");
    private static readonly byte[] AtvEphemeral = Enumerable.Repeat((byte)7, 32).ToArray();
    private static readonly byte[] SrpPrivate = Enumerable.Repeat((byte)8, 32).ToArray();
    private static readonly byte[] SrpSalt = Enumerable.Repeat((byte)9, 16).ToArray();

    /// <summary>Credentials a client paired with this Apple TV would hold.</summary>
    public static Credentials Creds() => new Credentials
    {
        Ltpk = AtvLtpk, Ltsk = OurSeed, AtvId = AtvId, ClientId = OurClientId,
    };

    private readonly string _pin;
    public FakeAppleTvSide(string pin = "1234") { _pin = pin; }

    // ---------------------------------------------------------------- message helpers

    /// <summary>Splits frame bytes into type and decoded OPACK message (exactly one frame).</summary>
    public static (byte Type, OpackDict Msg) OpenFrame(byte[] bytes)
    {
        var reader = new FrameReader();
        reader.Push(bytes);
        Assert.True(reader.TryNext(out byte type, out _, out byte[] payload), "one frame");
        Assert.Equal(0, reader.Buffered);
        return (type, (OpackDict)Opack.Decode(payload, out _));
    }

    /// <summary>The TLV8 items inside a message's _pd.</summary>
    public static Dictionary<byte, byte[]> Pd(OpackDict msg) => Tlv8.Decode((byte[])msg["_pd"]);

    /// <summary>An OPACK message {_pd = tlv}.</summary>
    public static OpackDict Message(params (byte Type, byte[] Value)[] items)
    {
        var d = new OpackDict();
        d["_pd"] = Tlv8.Encode(items.Select(i => new KeyValuePair<byte, byte[]>(i.Type, i.Value)));
        return d;
    }

    /// <summary>The frame bytes carrying a reply (for a fake socket).</summary>
    public static byte[] Reply(byte frameType, OpackDict msg)
    {
        byte[] payload = Opack.Encode(msg);
        return Frame.Header(frameType, payload.Length).Concat(payload).ToArray();
    }

    private static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    // ---------------------------------------------------------------- pair-verify

    /// <summary>Make the next <see cref="VerifyM2"/> carry a corrupted signature.</summary>
    public bool BadSignature;
    /// <summary>Make the next <see cref="VerifyM2"/> use this identifier instead of <see cref="AtvId"/>.</summary>
    public byte[] IdOverride;
    /// <summary>Set by <see cref="VerifyM4"/>: our M3 signature checked out.</summary>
    public bool ClientSignatureValid;
    /// <summary>Set by <see cref="VerifyM4"/>: the identifier in our M3.</summary>
    public byte[] ClientIdSeen;
    /// <summary>The Apple TV's view of the keys: ClientEncrypt-main (our OutKey) and ServerEncrypt-main (our InKey).</summary>
    public byte[] VerifyClientToServerKey, VerifyServerToClientKey;

    private byte[] _vClientPub, _vAtvPub, _vKey;

    /// <summary>Verify M1 (our PV_Start frame) to the Apple TV's M2 message.</summary>
    public OpackDict VerifyM2(byte[] m1Frame)
    {
        var (type, msg) = OpenFrame(m1Frame);
        Assert.Equal(FrameType.PvStart, type);
        _vClientPub = Pd(msg)[Tlv8Type.PublicKey];
        _vAtvPub = X25519.PublicKey(AtvEphemeral);
        byte[] shared = X25519.SharedSecret(AtvEphemeral, _vClientPub);
        _vKey = Hkdf.Key(Encoding.ASCII.GetBytes("Pair-Verify-Encrypt-Salt"), Encoding.ASCII.GetBytes("Pair-Verify-Encrypt-Info"), shared);
        VerifyClientToServerKey = Hkdf.Key(new byte[0], Encoding.ASCII.GetBytes("ClientEncrypt-main"), shared);
        VerifyServerToClientKey = Hkdf.Key(new byte[0], Encoding.ASCII.GetBytes("ServerEncrypt-main"), shared);

        byte[] id = IdOverride ?? AtvId;
        byte[] sig = Ed25519.Sign(AtvSeed, Cat(_vAtvPub, id, _vClientPub));
        if (BadSignature) sig[0] ^= 1;
        byte[] enc = Aead.Seal(_vKey, Aead.LabelNonce("PV-Msg02"),
            Tlv8.Encode(new[] { Kv(Tlv8Type.Identifier, id), Kv(Tlv8Type.Signature, sig) }), new byte[0]);
        return Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.PublicKey, _vAtvPub), (Tlv8Type.EncryptedData, enc));
    }

    /// <summary>Verify M3 (our PV_Next frame) to the Apple TV's M4 message; records whether our signature verified.</summary>
    public OpackDict VerifyM4(byte[] m3Frame)
    {
        var (type, msg) = OpenFrame(m3Frame);
        Assert.Equal(FrameType.PvNext, type);
        var items = Pd(msg);
        Assert.Equal(new byte[] { 3 }, items[Tlv8Type.State]);
        byte[] plain = Aead.Open(_vKey, Aead.LabelNonce("PV-Msg03"), items[Tlv8Type.EncryptedData], new byte[0]);
        Assert.NotNull(plain);
        var inner = Tlv8.Decode(plain);
        ClientIdSeen = inner[Tlv8Type.Identifier];
        ClientSignatureValid = Ed25519.Verify(OurLtpk, Cat(_vClientPub, ClientIdSeen, _vAtvPub), inner[Tlv8Type.Signature]);
        return Message((Tlv8Type.State, new byte[] { 4 }));
    }

    // ---------------------------------------------------------------- pair-setup

    /// <summary>Set by <see cref="SetupM4"/>: our SRP proof matched the PIN the Apple TV expects.</summary>
    public bool PinAccepted;
    /// <summary>The SRP session key K (64 bytes) after <see cref="SetupM4"/>.</summary>
    public byte[] SetupSrpKey;
    /// <summary>Set by <see cref="SetupM6"/>: what the Apple TV learned from our M5.</summary>
    public byte[] ClientPairingId, ClientLtpk;
    public string ClientName;
    public bool ClientSetupSignatureValid;

    private byte[] _sSessionKey, _sA, _sB;
    private const string User = "Pair-Setup";

    /// <summary>Setup M1 (our PS_Start frame) to M2: salt and the server's SRP public value B.</summary>
    public OpackDict SetupM2(byte[] m1Frame)
    {
        var (type, msg) = OpenFrame(m1Frame);
        Assert.Equal(FrameType.PsStart, type);
        var items = Pd(msg);
        Assert.Equal(new byte[] { 0 }, items[Tlv8Type.Method]);
        Assert.Equal(new byte[] { 1 }, items[Tlv8Type.State]);

        BigInteger n = BigEndian.FromUnsigned(SrpClient.N), g = 5;
        BigInteger x = BigEndian.FromUnsigned(Sha(SrpSalt, Sha(Encoding.UTF8.GetBytes(User + ":" + _pin))));
        BigInteger k = BigEndian.FromUnsigned(Sha(SrpClient.N, BigEndian.ToUnsigned(g, 384)));
        BigInteger v = BigInteger.ModPow(g, x, n);
        BigInteger b = BigEndian.FromUnsigned(SrpPrivate);
        BigInteger big = (k * v + BigInteger.ModPow(g, b, n)) % n;
        _sB = BigEndian.ToUnsigned(big);
        _verifier = v;
        return Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Salt, SrpSalt), (Tlv8Type.PublicKey, _sB));
    }

    private BigInteger _verifier;

    /// <summary>Setup M3 (our PS_Next frame with A and M1) to M4: the server proof, or an error TLV for a wrong PIN.</summary>
    public OpackDict SetupM4(byte[] m3Frame)
    {
        var (type, msg) = OpenFrame(m3Frame);
        Assert.Equal(FrameType.PsNext, type);
        var items = Pd(msg);
        _sA = items[Tlv8Type.PublicKey];
        byte[] m1 = items[Tlv8Type.Proof];

        BigInteger n = BigEndian.FromUnsigned(SrpClient.N);
        BigInteger a = BigEndian.FromUnsigned(_sA);
        BigInteger u = BigEndian.FromUnsigned(Sha(BigEndian.ToUnsigned(a, 384), BigEndian.ToUnsigned(BigEndian.FromUnsigned(_sB), 384)));
        BigInteger s = BigInteger.ModPow(a * BigInteger.ModPow(_verifier, u, n) % n, BigEndian.FromUnsigned(SrpPrivate), n);
        SetupSrpKey = Sha(BigEndian.ToUnsigned(s));

        byte[] hN = Sha(SrpClient.N), hG = Sha(new byte[] { 5 });
        var xor = new byte[hN.Length];
        for (int i = 0; i < xor.Length; i++) xor[i] = (byte)(hN[i] ^ hG[i]);
        byte[] expected = Sha(Strip(xor), Strip(Sha(Encoding.UTF8.GetBytes(User))), SrpSalt, _sA, _sB, SetupSrpKey);

        PinAccepted = expected.SequenceEqual(m1);
        if (!PinAccepted)
            return Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Error, new byte[] { 2 }));
        _sSessionKey = Hkdf.Key(Encoding.ASCII.GetBytes("Pair-Setup-Encrypt-Salt"), Encoding.ASCII.GetBytes("Pair-Setup-Encrypt-Info"), SetupSrpKey);
        return Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, Sha(_sA, m1, SetupSrpKey)));
    }

    /// <summary>Setup M5 (our encrypted identity) to M6 (the Apple TV's identity and signature).</summary>
    public OpackDict SetupM6(byte[] m5Frame, bool badSignature = false)
    {
        var (type, msg) = OpenFrame(m5Frame);
        Assert.Equal(FrameType.PsNext, type);
        var items = Pd(msg);
        Assert.Equal(new byte[] { 5 }, items[Tlv8Type.State]);
        byte[] plain = Aead.Open(_sSessionKey, Aead.LabelNonce("PS-Msg05"), items[Tlv8Type.EncryptedData], new byte[0]);
        Assert.NotNull(plain);
        var inner = Tlv8.Decode(plain);
        ClientPairingId = inner[Tlv8Type.Identifier];
        ClientLtpk = inner[Tlv8Type.PublicKey];
        ClientName = (string)((OpackDict)Opack.Decode(inner[Tlv8Type.Name], out _))["name"];
        byte[] controllerX = Hkdf.Key(Encoding.ASCII.GetBytes("Pair-Setup-Controller-Sign-Salt"),
            Encoding.ASCII.GetBytes("Pair-Setup-Controller-Sign-Info"), SetupSrpKey);
        ClientSetupSignatureValid = Ed25519.Verify(ClientLtpk, Cat(controllerX, ClientPairingId, ClientLtpk), inner[Tlv8Type.Signature]);

        byte[] accessoryX = Hkdf.Key(Encoding.ASCII.GetBytes("Pair-Setup-Accessory-Sign-Salt"),
            Encoding.ASCII.GetBytes("Pair-Setup-Accessory-Sign-Info"), SetupSrpKey);
        byte[] sig = badSignature ? new byte[64] : Ed25519.Sign(AtvSeed, Cat(accessoryX, AtvId, AtvLtpk));
        return SetupM6Message(_sSessionKey, sig);
    }

    /// <summary>An M6 message encrypted under the given session key (for hand-built cases).</summary>
    public static OpackDict SetupM6Message(byte[] sessionKey, byte[] signature)
    {
        byte[] enc = Aead.Seal(sessionKey, Aead.LabelNonce("PS-Msg06"),
            Tlv8.Encode(new[] { Kv(Tlv8Type.Identifier, AtvId), Kv(Tlv8Type.PublicKey, AtvLtpk), Kv(Tlv8Type.Signature, signature) }),
            new byte[0]);
        return Message((Tlv8Type.State, new byte[] { 6 }), (Tlv8Type.EncryptedData, enc));
    }

    private static KeyValuePair<byte, byte[]> Kv(byte t, byte[] v) => new KeyValuePair<byte, byte[]>(t, v);

    private static byte[] Strip(byte[] s)
    {
        int i = 0;
        while (i < s.Length - 1 && s[i] == 0) i++;
        return s.Skip(i).ToArray();
    }

    private static byte[] Sha(params byte[][] parts)
    {
        using var sha = SHA512.Create();
        return sha.ComputeHash(Cat(parts));
    }
}
