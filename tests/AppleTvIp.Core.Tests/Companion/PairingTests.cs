using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Tests.Fakes;
using static AppleTvIp.Core.Tests.Companion.FakeAppleTvSide;

namespace AppleTvIp.Core.Tests.Companion;

public class PairingTests
{
    private static readonly System.Text.Json.JsonElement SrpV = Vectors.Load("srp")[0];
    private static byte[] B(string label) => Vectors.Bytes(SrpV, label);
    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private static QueueRandom NoRandom => new QueueRandom();

    // ---------------------------------------------------------------- pair-verify

    private static (PairVerify Verify, byte[] M1) NewVerify()
    {
        var v = new PairVerify(Creds(), NoRandom_Secret());
        return (v, v.M1());
    }

    private static QueueRandom NoRandom_Secret() => new QueueRandom(Enumerable.Repeat((byte)0x0B, 32).ToArray());

    [Fact]
    public void Verify_M1_M2_to_M3_is_accepted_by_the_Apple_TV_side_with_matching_keys()
    {
        var (v, m1Frame) = NewVerify();
        var (type, m1) = OpenFrame(m1Frame);
        Assert.Equal(FrameType.PvStart, type);
        Assert.Equal(4L, m1["_auTy"]);
        Assert.IsType<long>(m1["_x"]);
        var items = Pd(m1);
        Assert.Equal(new byte[] { 1 }, items[Tlv8Type.State]);
        Assert.Equal(32, items[Tlv8Type.PublicKey].Length);

        var atv = new FakeAppleTvSide();
        byte[] m3Frame = v.OnM2(atv.VerifyM2(m1Frame));
        var (type3, _) = OpenFrame(m3Frame);
        Assert.Equal(FrameType.PvNext, type3);

        v.OnM4(atv.VerifyM4(m3Frame));
        Assert.True(atv.ClientSignatureValid, "Apple TV side accepts our signature");
        Assert.Equal(OurClientId, atv.ClientIdSeen);
        Assert.Equal(atv.VerifyClientToServerKey, v.OutKey);
        Assert.Equal(atv.VerifyServerToClientKey, v.InKey);
    }

    [Fact]
    public void Verify_rejects_a_bad_Apple_TV_signature()
    {
        var (v, m1) = NewVerify();
        var atv = new FakeAppleTvSide { BadSignature = true };
        var e = Assert.Throws<PairingException>(() => v.OnM2(atv.VerifyM2(m1)));
        Assert.Equal("Apple TV signature invalid", e.Message);
    }

    [Fact]
    public void Verify_rejects_a_different_Apple_TV()
    {
        var (v, m1) = NewVerify();
        var atv = new FakeAppleTvSide { IdOverride = Ascii("OTHER") };
        var e = Assert.Throws<PairingException>(() => v.OnM2(atv.VerifyM2(m1)));
        Assert.Equal("Pair required (different Apple TV)", e.Message);
    }

    [Fact]
    public void Verify_maps_error_TLVs_to_Pair_required()
    {
        var (v, _) = NewVerify();
        var e = Assert.Throws<PairingException>(() =>
            v.OnM2(Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Error, new byte[] { 2 }))));
        Assert.Equal("Pair required", e.Message);
        e = Assert.Throws<PairingException>(() =>
            v.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Error, new byte[] { 2 }))));
        Assert.Equal("Pair required", e.Message);
    }

    [Fact]
    public void Verify_M2_without_pairing_data_or_with_missing_items_is_rejected()
    {
        var (v, _) = NewVerify();
        Assert.Equal("no pairing data in message", Assert.Throws<PairingException>(() => v.OnM2(new OpackDict())).Message);
        Assert.Equal("pair-verify M2 incomplete",
            Assert.Throws<PairingException>(() => v.OnM2(Message((Tlv8Type.State, new byte[] { 2 })))).Message);
    }

    // ---------------------------------------------------------------- pair-setup

    [Fact]
    public void Setup_M1_is_PS_Start_with_method_0_state_1_pwTy_1()
    {
        var (type, m1) = OpenFrame(new PairSetup(NoRandom).M1());
        Assert.Equal(FrameType.PsStart, type);
        Assert.Equal(1L, m1["_pwTy"]);
        var items = Pd(m1);
        Assert.Equal(new byte[] { 0 }, items[Tlv8Type.Method]);
        Assert.Equal(new byte[] { 1 }, items[Tlv8Type.State]);
    }

    [Fact]
    public void Setup_M2_errors_are_reported()
    {
        var e = Assert.Throws<PairingException>(() =>
            new PairSetup(NoRandom).OnM2(Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Error, new byte[] { 6 }))));
        Assert.Equal("Apple TV is busy or pairing is not available", e.Message);
        e = Assert.Throws<PairingException>(() =>
            new PairSetup(NoRandom).OnM2(Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Error, new byte[] { 2 }))));
        Assert.Equal("Apple TV refused pairing (error 2)", e.Message);
        e = Assert.Throws<PairingException>(() => new PairSetup(NoRandom).OnM2(Message((Tlv8Type.State, new byte[] { 2 }))));
        Assert.Equal("pairing M2 missing salt or key", e.Message);
    }

    // A setup through M3 using the srptools transcript for M2.
    private static (PairSetup Setup, byte[] M3) SetupThroughM3(QueueRandom random)
    {
        var s = new PairSetup(random);
        s.OnM2(Message((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Salt, B("salt")), (Tlv8Type.PublicKey, B("B"))));
        return (s, s.M3(SrpV.GetProperty("pin").GetString()!));
    }

    private static QueueRandom VectorRandom(params byte[][] more)
    {
        var q = new QueueRandom(B("a"));
        foreach (var m in more) q.Enqueue(m);
        return q;
    }

    [Fact]
    public void Setup_M3_carries_srptools_A_and_M1()
    {
        var (_, m3Frame) = SetupThroughM3(VectorRandom());
        var (type, m3) = OpenFrame(m3Frame);
        Assert.Equal(FrameType.PsNext, type);
        Assert.Equal(1L, m3["_pwTy"]);
        var items = Pd(m3);
        Assert.Equal(new byte[] { 3 }, items[Tlv8Type.State]);
        Assert.Equal(B("A"), items[Tlv8Type.PublicKey]);
        Assert.Equal(B("M1"), items[Tlv8Type.Proof]);
    }

    [Fact]
    public void Setup_M4_right_proof_accepted_wrong_proof_or_error_is_Wrong_PIN()
    {
        var (s, _) = SetupThroughM3(VectorRandom());
        byte[] m2 = B("M2");
        byte[] bad = (byte[])m2.Clone();
        bad[0] ^= 1;
        Assert.Equal("Wrong PIN", Assert.Throws<PairingException>(() =>
            s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, bad)))).Message);
        Assert.Equal("Wrong PIN", Assert.Throws<PairingException>(() =>
            s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Error, new byte[] { 2 })))).Message);
        s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, m2)));
    }

    private static readonly byte[] PairingIdBytes = Enumerable.Repeat((byte)0x11, 16).ToArray();

    [Fact]
    public void Setup_M5_and_M6_produce_credentials_the_Apple_TV_side_agrees_with()
    {
        var (s, _) = SetupThroughM3(VectorRandom(PairingIdBytes));
        s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, B("M2"))));
        byte[] k = B("K");
        byte[] sessionKey = Hkdf.Key(Ascii("Pair-Setup-Encrypt-Salt"), Ascii("Pair-Setup-Encrypt-Info"), k);

        byte[] m5Frame = s.M5();
        var (type, m5) = OpenFrame(m5Frame);
        Assert.Equal(FrameType.PsNext, type);
        var items = Pd(m5);
        Assert.Equal(new byte[] { 5 }, items[Tlv8Type.State]);
        var inner = Tlv8.Decode(Aead.Open(sessionKey, Aead.LabelNonce("PS-Msg05"), items[Tlv8Type.EncryptedData], new byte[0]));
        byte[] pairingId = inner[Tlv8Type.Identifier];
        Assert.Equal(36, pairingId.Length);
        Assert.Equal(Ed25519.PublicKey(B("a")), inner[Tlv8Type.PublicKey]);
        byte[] controllerX = Hkdf.Key(Ascii("Pair-Setup-Controller-Sign-Salt"), Ascii("Pair-Setup-Controller-Sign-Info"), k);
        Assert.True(Ed25519.Verify(inner[Tlv8Type.PublicKey],
            controllerX.Concat(pairingId).Concat(inner[Tlv8Type.PublicKey]).ToArray(), inner[Tlv8Type.Signature]));

        byte[] accessoryX = Hkdf.Key(Ascii("Pair-Setup-Accessory-Sign-Salt"), Ascii("Pair-Setup-Accessory-Sign-Info"), k);
        byte[] sig = Ed25519.Sign(AtvSeed, accessoryX.Concat(AtvId).Concat(AtvLtpk).ToArray());
        Credentials creds = s.OnM6(SetupM6Message(sessionKey, sig));
        Assert.Equal(AtvLtpk, creds.Ltpk);
        Assert.Equal(AtvId, creds.AtvId);
        Assert.Equal(B("a"), creds.Ltsk);
        Assert.Equal(pairingId, creds.ClientId);
    }

    [Fact]
    public void Setup_M6_with_a_bad_signature_is_rejected()
    {
        var (s, _) = SetupThroughM3(VectorRandom(PairingIdBytes));
        s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, B("M2"))));
        s.M5();
        byte[] sessionKey = Hkdf.Key(Ascii("Pair-Setup-Encrypt-Salt"), Ascii("Pair-Setup-Encrypt-Info"), B("K"));
        var e = Assert.Throws<PairingException>(() => s.OnM6(SetupM6Message(sessionKey, new byte[64])));
        Assert.Equal("Apple TV signature invalid", e.Message);
    }

    [Fact]
    public void Setup_M6_that_does_not_decrypt_or_is_an_error_is_rejected()
    {
        var (s, _) = SetupThroughM3(VectorRandom(PairingIdBytes));
        s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, B("M2"))));
        s.M5();
        Assert.Equal("pairing M6 did not decrypt", Assert.Throws<PairingException>(() =>
            s.OnM6(SetupM6Message(new byte[32], new byte[64]))).Message);
        Assert.Equal("Apple TV refused pairing (error 2)", Assert.Throws<PairingException>(() =>
            s.OnM6(Message((Tlv8Type.State, new byte[] { 6 }), (Tlv8Type.Error, new byte[] { 2 })))).Message);
    }

    [Fact]
    public void M5_names_the_plugin_Apple_TV_to_Crestron_IP_Plugin()
    {
        var (s, _) = SetupThroughM3(VectorRandom(PairingIdBytes));
        s.OnM4(Message((Tlv8Type.State, new byte[] { 4 }), (Tlv8Type.Proof, B("M2"))));
        byte[] sessionKey = Hkdf.Key(Ascii("Pair-Setup-Encrypt-Salt"), Ascii("Pair-Setup-Encrypt-Info"), B("K"));
        var items = Pd(OpenFrame(s.M5()).Msg);
        var inner = Tlv8.Decode(Aead.Open(sessionKey, Aead.LabelNonce("PS-Msg05"), items[Tlv8Type.EncryptedData], new byte[0]));
        var name = (OpackDict)Opack.Decode(inner[Tlv8Type.Name], out _);
        Assert.Equal("Apple TV to Crestron IP Plugin", name["name"]);
        Assert.Equal("Apple TV to Crestron IP Plugin", PairSetup.DisplayName);
    }

    [Fact]
    public void Full_setup_then_verify_against_the_fake_Apple_TV()
    {
        var atv = new FakeAppleTvSide("4321");
        var random = new QueueRandom(Enumerable.Repeat((byte)0x0C, 32).ToArray(), PairingIdBytes);
        var s = new PairSetup(random);
        s.OnM2(atv.SetupM2(s.M1()));
        byte[] m3 = s.M3("4321");
        s.OnM4(atv.SetupM4(m3));
        Assert.True(atv.PinAccepted);
        Credentials creds = s.OnM6(atv.SetupM6(s.M5()));
        Assert.True(atv.ClientSetupSignatureValid);
        Assert.Equal("Apple TV to Crestron IP Plugin", atv.ClientName);
        Assert.Equal(creds.ClientId, atv.ClientPairingId);
        Assert.Equal(creds.AtvId, AtvId);

        var v = new PairVerify(creds, NoRandom_Secret());
        var atv2 = new FakeAppleTvSide();
        byte[] m1 = v.M1();
        byte[] m3v = v.OnM2(atv2.VerifyM2(m1));
        v.OnM4(atv2.VerifyM4(m3v));
        Assert.Equal(atv2.VerifyClientToServerKey, v.OutKey);
    }

    [Fact]
    public void Full_setup_with_the_wrong_PIN_is_Wrong_PIN()
    {
        var atv = new FakeAppleTvSide("4321");
        var s = new PairSetup(new QueueRandom(Enumerable.Repeat((byte)0x0C, 32).ToArray()));
        s.OnM2(atv.SetupM2(s.M1()));
        var reply = atv.SetupM4(s.M3("0000"));
        Assert.False(atv.PinAccepted);
        Assert.Equal("Wrong PIN", Assert.Throws<PairingException>(() => s.OnM4(reply)).Message);
    }

    // ---------------------------------------------------------------- AirPlay mode

    private static byte[] AsFrame(byte type, byte[] tlv)
    {
        var d = new OpackDict();
        d["_pd"] = tlv;
        return Reply(type, d);
    }

    [Fact]
    public void Airplay_setup_M1_is_a_raw_TLV_body_method_0_state_1()
    {
        byte[] body = new PairSetup(NoRandom, airplay: true).M1();
        Assert.Equal(Tlv8.Encode(new[]
        {
            new KeyValuePair<byte, byte[]>(Tlv8Type.Method, new byte[] { 0 }),
            new KeyValuePair<byte, byte[]>(Tlv8Type.State, new byte[] { 1 }),
        }), body);
    }

    [Fact]
    public void Airplay_verify_sends_raw_TLV_and_derives_the_channel_keys()
    {
        var v = new PairVerify(Creds(), NoRandom_Secret(), airplay: true);
        byte[] m1 = v.M1();
        var m1Items = Tlv8.Decode(m1);
        Assert.Equal(new byte[] { 1 }, m1Items[Tlv8Type.State]);

        var atv = new FakeAppleTvSide();
        byte[] m2 = (byte[])atv.VerifyM2(AsFrame(FrameType.PvStart, m1))["_pd"];
        byte[] m3 = v.OnM2(m2);
        var items = Tlv8.Decode(m3);
        Assert.Equal(new byte[] { 3 }, items[Tlv8Type.State]);
        byte[] m4 = (byte[])atv.VerifyM4(AsFrame(FrameType.PvNext, m3))["_pd"];
        Assert.True(atv.ClientSignatureValid);
        v.OnM4(m4);

        byte[][] keys = v.Derive("Control-Salt", "Control-Write-Encryption-Key", "Control-Read-Encryption-Key");
        byte[] shared = X25519.SharedSecret(Enumerable.Repeat((byte)7, 32).ToArray(), X25519.PublicKey(Enumerable.Repeat((byte)0x0B, 32).ToArray()));
        Assert.Equal(Hkdf.Key(Ascii("Control-Salt"), Ascii("Control-Write-Encryption-Key"), shared), keys[0]);
        Assert.Equal(Hkdf.Key(Ascii("Control-Salt"), Ascii("Control-Read-Encryption-Key"), shared), keys[1]);
    }

    [Fact]
    public void Airplay_M5_names_the_plugin()
    {
        var s = new PairSetup(VectorRandom(PairingIdBytes), airplay: true);
        s.OnM2(Tlv8.Encode(new[]
        {
            new KeyValuePair<byte, byte[]>(Tlv8Type.State, new byte[] { 2 }),
            new KeyValuePair<byte, byte[]>(Tlv8Type.Salt, B("salt")),
            new KeyValuePair<byte, byte[]>(Tlv8Type.PublicKey, B("B")),
        }));
        s.M3(SrpV.GetProperty("pin").GetString()!);
        s.OnM4(Tlv8.Encode(new[]
        {
            new KeyValuePair<byte, byte[]>(Tlv8Type.State, new byte[] { 4 }),
            new KeyValuePair<byte, byte[]>(Tlv8Type.Proof, B("M2")),
        }));
        byte[] sessionKey = Hkdf.Key(Ascii("Pair-Setup-Encrypt-Salt"), Ascii("Pair-Setup-Encrypt-Info"), B("K"));
        var items = Tlv8.Decode(s.M5());
        Assert.Equal(new byte[] { 5 }, items[Tlv8Type.State]);
        var inner = Tlv8.Decode(Aead.Open(sessionKey, Aead.LabelNonce("PS-Msg05"), items[Tlv8Type.EncryptedData], new byte[0]));
        var name = (OpackDict)Opack.Decode(inner[Tlv8Type.Name], out _);
        Assert.Equal("Apple TV to Crestron IP Plugin", name["name"]);
    }
}
