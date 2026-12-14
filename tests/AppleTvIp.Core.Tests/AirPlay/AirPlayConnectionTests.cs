using System.Globalization;
using System.Text;
using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Companion;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.AirPlay;

public class AirPlayConnectionTests
{
    private const string AtvIp = "10.0.2.50";

    // ---------------------------------------------------------------- harness

    private sealed class SeededRandom : IRandomSource
    {
        private readonly Random _r = new(1234);

        public byte[] Bytes(int count)
        {
            var b = new byte[count];
            lock (_r) _r.NextBytes(b);
            return b;
        }
    }

    private sealed class Events : IAirPlayEvents
    {
        public readonly List<string> Seen = new();
        public Credentials Creds;
        public NowPlaying Np;
        public Action OnReadyHook;

        public void OnPin() => Seen.Add("pin");
        public void OnPaired(Credentials creds) { Creds = creds; Seen.Add("paired"); }
        public void OnReady() { Seen.Add("ready"); OnReadyHook?.Invoke(); }
        public void OnNowPlaying(NowPlaying np) { Np = np; Seen.Add("np"); }
        public void OnClosed(string reason, bool retry) => Seen.Add("closed " + (retry ? "retry" : "no-retry") + ": " + reason);
    }

    /// <summary>The Apple TV's end of one fake link: reads what we wrote, answers through HAP once keyed.</summary>
    private sealed class Peer
    {
        public readonly FakeTcpConnection C;
        private readonly HttpParser _parser = new();
        private readonly DataStreamReader _frames = new();
        private Hap _hap;
        private int _read;

        public Peer(FakeTcpConnection c) { C = c; }

        public void Key(byte[] serverOut, byte[] serverIn) => _hap = new Hap(serverOut, serverIn);

        /// <summary>Everything written since the last call, decrypted once keyed.</summary>
        public byte[] Take()
        {
            var all = new List<byte>();
            for (; _read < C.Written.Count; _read++)
                all.AddRange(_hap != null ? _hap.Receive(C.Written[_read]) : C.Written[_read]);
            return all.ToArray();
        }

        public HttpMessage Next()
        {
            _parser.Push(Take());
            Assert.True(_parser.TryNext(out var m), "a complete request was written");
            return m;
        }

        public bool NothingNew() => _read == C.Written.Count;

        public DataFrame NextFrame()
        {
            _frames.Push(Take());
            Assert.True(_frames.TryNext(out var f), "a complete data frame was written");
            return f;
        }

        public void Send(byte[] plain) => C.Deliver(_hap != null ? _hap.Seal(plain) : plain);

        public void Respond(HttpMessage req, int code = 200, byte[] body = null, string contentType = null)
        {
            body ??= new byte[0];
            var sb = new StringBuilder();
            sb.Append(req.Protocol).Append(' ').Append(code).Append(code == 200 ? " OK" : " Error");
            sb.Append("\r\nServer: AirTunes/870.14.1");
            if (req.Headers.TryGetValue("cseq", out var cseq)) sb.Append("\r\nCSeq: ").Append(cseq);
            if (contentType != null) sb.Append("\r\nContent-Type: ").Append(contentType);
            sb.Append("\r\nContent-Length: ").Append(body.Length).Append("\r\n\r\n");
            Send(Encoding.ASCII.GetBytes(sb.ToString()).Concat(body).ToArray());
        }
    }

    private readonly ManualScheduler _sched = new();
    private readonly FakeTcpConnector _tcp;
    private readonly ListLog _log = new();
    private readonly Events _events = new();
    private readonly AirPlayConnection _conn;
    private readonly FakeAppleTvSide _atv = new("1234");
    private byte[] _shared;

    public AirPlayConnectionTests()
    {
        _tcp = new FakeTcpConnector(_sched);
        var platform = new PlatformServices { Scheduler = _sched, Tcp = _tcp, Log = _log, Random = new SeededRandom() };
        _conn = new AirPlayConnection(new AirPlayOptions { Ip = AtvIp }, platform, _events);
    }

    private static byte[] Tlv(params (byte Type, byte[] Value)[] items) =>
        Tlv8.Encode(items.Select(i => new KeyValuePair<byte, byte[]>(i.Type, i.Value)));

    private static byte[] AsFrame(byte type, byte[] tlv)
    {
        var d = new OpackDict();
        d["_pd"] = tlv;
        return FakeAppleTvSide.Reply(type, d);
    }

    private static byte[] Pd(OpackDict msg) => (byte[])msg["_pd"];

    private static byte[] Key(byte[] shared, string salt, string info) =>
        Hkdf.Key(Encoding.ASCII.GetBytes(salt), Encoding.ASCII.GetBytes(info), shared);

    /// <summary>Opens the control link and answers pair-verify; returns the control peer, now keyed.</summary>
    private Peer Verify()
    {
        _conn.Connect(FakeAppleTvSide.Creds());
        _sched.RunPending();
        Assert.Equal(AirPlayState.Verifying, _conn.State);
        var c = new Peer(_tcp.Connections.Last());
        Assert.Equal(AtvIp, c.C.Host);
        Assert.Equal(7000, c.C.Port);
        c.C.Connected();
        _sched.RunPending();

        var m1 = c.Next();
        Assert.Equal("/pair-verify", m1.Path);
        byte[] clientPub = Tlv8.Decode(m1.Body)[Tlv8Type.PublicKey];
        _shared = X25519.SharedSecret(Enumerable.Repeat((byte)7, 32).ToArray(), clientPub);
        c.Respond(m1, 200, Pd(_atv.VerifyM2(AsFrame(FrameType.PvStart, m1.Body))), "application/octet-stream");
        _sched.RunPending();

        var m3 = c.Next();
        Assert.Equal("/pair-verify", m3.Path);
        c.Respond(m3, 200, Pd(_atv.VerifyM4(AsFrame(FrameType.PvNext, m3.Body))), "application/octet-stream");
        Assert.True(c.NothingNew());
        _sched.RunPending();
        Assert.True(_atv.ClientSignatureValid);

        c.Key(Key(_shared, "Control-Salt", "Control-Read-Encryption-Key"), Key(_shared, "Control-Salt", "Control-Write-Encryption-Key"));
        return c;
    }

    private static byte[] Plist(BplistDict d) => Bplist.Encode(d);

    /// <summary>Drives a whole session to Ready; returns the control, event and data peers.</summary>
    private (Peer Control, Peer Events, Peer Data) Ready()
    {
        var c = Verify();

        var setup = c.Next();
        Assert.Equal("SETUP", setup.Method);
        var reply = new BplistDict();
        reply.Set("eventPort", 50001L);
        c.Respond(setup, 200, Plist(reply), "application/x-apple-binary-plist");
        _sched.RunPending();

        var ev = new Peer(_tcp.Connections[1]);
        Assert.Equal(50001, ev.C.Port);
        ev.Key(Key(_shared, "Events-Salt", "Events-Write-Encryption-Key"), Key(_shared, "Events-Salt", "Events-Read-Encryption-Key"));
        Assert.True(c.NothingNew());
        ev.C.Connected();
        _sched.RunPending();

        var record = c.Next();
        Assert.Equal("RECORD", record.Method);
        c.Respond(record);
        _sched.RunPending();

        var streams = c.Next();
        Assert.Equal("SETUP", streams.Method);
        var stream = (BplistDict)((BplistArray)((BplistDict)Bplist.Decode(streams.Body)).Get("streams"))[0];
        long seed = (long)stream.Get("seed");
        var dataReply = new BplistDict();
        var s0 = new BplistDict();
        s0.Set("dataPort", 50002L);
        s0.Set("type", 130L);
        dataReply.Set("streams", new BplistArray { s0 });
        c.Respond(streams, 200, Plist(dataReply), "application/x-apple-binary-plist");
        _sched.RunPending();

        var data = new Peer(_tcp.Connections[2]);
        Assert.Equal(50002, data.C.Port);
        string salt = "DataStream-Salt" + seed.ToString(CultureInfo.InvariantCulture);
        data.Key(Key(_shared, salt, "DataStream-Input-Encryption-Key"), Key(_shared, salt, "DataStream-Output-Encryption-Key"));
        data.C.Connected();
        _sched.RunPending();

        var f = data.NextFrame();
        Assert.Equal("sync", f.Type);
        var pbs = DataStream.Protobufs(f.Payload);
        Assert.Equal(Mrp.Type.DeviceInfo, Mrp.TypeOf(pbs.Single()));
        Assert.Equal(AirPlayState.Setup, _conn.State);
        data.Send(DataStream.EncodeSync(0x100000001UL, new List<byte[]> { Mrp.DeviceInfo("Living Room", "ATV-UID") }));
        _sched.RunPending();
        return (c, ev, data);
    }

    // ---------------------------------------------------------------- pairing

    [Fact]
    public void Pair_sends_pin_start_then_pair_setup_M1_with_the_AirPlay_headers()
    {
        _conn.Pair();
        _sched.RunPending();
        Assert.Equal(AirPlayState.Pairing, _conn.State);
        var c = new Peer(_tcp.Connections.Single());
        Assert.Equal(AtvIp, c.C.Host);
        Assert.Equal(7000, c.C.Port);
        c.C.Connected();
        _sched.RunPending();

        var start = c.Next();
        Assert.Equal("POST", start.Method);
        Assert.Equal("/pair-pin-start", start.Path);
        Assert.Equal("HTTP/1.1", start.Protocol);
        Assert.Equal("AirPlay/320.20", start.Headers["user-agent"]);
        Assert.Equal("keep-alive", start.Headers["connection"]);
        Assert.Equal("3", start.Headers["x-apple-hkp"]);
        Assert.Equal("application/octet-stream", start.Headers["content-type"]);
        Assert.Empty(start.Body);
        Assert.True(c.NothingNew());
        c.Respond(start);
        _sched.RunPending();

        var m1 = c.Next();
        Assert.Equal("POST", m1.Method);
        Assert.Equal("/pair-setup", m1.Path);
        Assert.Equal("3", m1.Headers["x-apple-hkp"]);
        Assert.Equal("AirPlay/320.20", m1.Headers["user-agent"]);
        Assert.Equal(Tlv((Tlv8Type.Method, new byte[] { 0 }), (Tlv8Type.State, new byte[] { 1 })), m1.Body);
        Assert.Empty(_events.Seen);

        c.Respond(m1, 200, Pd(_atv.SetupM2(AsFrame(FrameType.PsStart, m1.Body))), "application/octet-stream");
        _sched.RunPending();
        Assert.Equal(new[] { "pin" }, _events.Seen);
        Assert.Equal(AirPlayState.Pin, _conn.State);
    }

    private Peer PairToPin()
    {
        _conn.Pair();
        _sched.RunPending();
        var c = new Peer(_tcp.Connections.Single());
        c.C.Connected();
        _sched.RunPending();
        c.Respond(c.Next());
        _sched.RunPending();
        var m1 = c.Next();
        c.Respond(m1, 200, Pd(_atv.SetupM2(AsFrame(FrameType.PsStart, m1.Body))));
        _sched.RunPending();
        Assert.Equal(AirPlayState.Pin, _conn.State);
        return c;
    }

    [Fact]
    public void Pin_finishes_pair_setup_and_reports_the_credentials()
    {
        var c = PairToPin();
        Assert.True(_conn.Pin("1234"));
        Assert.Equal(AirPlayState.Pairing, _conn.State);
        Assert.False(_conn.Pin("1234")); // only once
        _sched.RunPending();

        var m3 = c.Next();
        Assert.Equal("/pair-setup", m3.Path);
        c.Respond(m3, 200, Pd(_atv.SetupM4(AsFrame(FrameType.PsNext, m3.Body))));
        Assert.True(_atv.PinAccepted);
        _sched.RunPending();

        var m5 = c.Next();
        Assert.Equal("/pair-setup", m5.Path);
        c.Respond(m5, 200, Pd(_atv.SetupM6(AsFrame(FrameType.PsNext, m5.Body))));
        _sched.RunPending();

        Assert.Equal("Apple TV to Crestron IP Plugin", _atv.ClientName);
        Assert.True(_atv.ClientSetupSignatureValid);
        Assert.Equal(new[] { "pin", "paired" }, _events.Seen);
        Assert.Equal(FakeAppleTvSide.AtvLtpk, _events.Creds.Ltpk);
        Assert.Equal(FakeAppleTvSide.AtvId, _events.Creds.AtvId);
        Assert.Equal(AirPlayState.Paired, _conn.State);
        Assert.True(c.C.Closed);
    }

    [Fact]
    public void Wrong_PIN_closes_without_retry()
    {
        var c = PairToPin();
        Assert.True(_conn.Pin("9999"));
        _sched.RunPending();
        var m3 = c.Next();
        c.Respond(m3, 200, Pd(_atv.SetupM4(AsFrame(FrameType.PsNext, m3.Body))));
        _sched.RunPending();
        Assert.Equal("closed no-retry: Wrong PIN", _events.Seen.Last());
        Assert.Equal(AirPlayState.Closed, _conn.State);
        Assert.True(c.C.Closed);
    }

    [Fact]
    public void Pin_outside_the_pin_wait_is_refused()
    {
        Assert.False(_conn.Pin("1234"));
        _conn.Pair();
        _sched.RunPending();
        Assert.False(_conn.Pin("1234"));
    }

    // ---------------------------------------------------------------- connect

    [Fact]
    public void Connect_verifies_then_switches_the_control_link_to_HAP()
    {
        var c = Verify();
        Assert.Equal(AirPlayState.Setup, _conn.State);

        var setup = c.Next(); // decrypted with the Control-Salt keys
        Assert.Equal("SETUP", setup.Method);
        Assert.Equal("RTSP/1.0", setup.Protocol);
        Assert.Matches(@"^rtsp://10\.0\.2\.89/[0-9]+$", setup.Path);
        Assert.Equal("0", setup.Headers["cseq"]);
        Assert.Equal("AirPlay/550.10", setup.Headers["user-agent"]);
        Assert.Matches("^[0-9A-F]{16}$", setup.Headers["dacp-id"]);
        Assert.Equal(setup.Headers["dacp-id"], setup.Headers["client-instance"]);
        Assert.Matches("^[0-9]+$", setup.Headers["active-remote"]);
        Assert.Equal("application/x-apple-binary-plist", setup.Headers["content-type"]);

        var body = (BplistDict)Bplist.Decode(setup.Body);
        Assert.Equal(new[] { "deviceID", "isRemoteControlOnly", "macAddress", "model", "name", "osBuildVersion",
            "osName", "osVersion", "sessionUUID", "sourceVersion", "timingProtocol" }, body.Select(kv => kv.Key));
        Assert.Equal("Apple TV to Crestron IP Plugin", body.Get("name"));
        Assert.Equal(true, body.Get("isRemoteControlOnly"));
        Assert.Equal("02:0A:0B:0C:0D:11", body.Get("deviceID"));
        Assert.Equal("02:0A:0B:0C:0D:11", body.Get("macAddress"));
        Assert.Equal("iPhone10,6", body.Get("model"));
        Assert.Equal("18G82", body.Get("osBuildVersion"));
        Assert.Equal("iPhone OS", body.Get("osName"));
        Assert.Equal("14.7.1", body.Get("osVersion"));
        Assert.Equal("550.10", body.Get("sourceVersion"));
        Assert.Equal("None", body.Get("timingProtocol"));
        Assert.Matches("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", (string)body.Get("sessionUUID"));
        Assert.Empty(_events.Seen);
    }

    [Fact]
    public void Session_opens_events_and_data_links_then_becomes_ready_and_posts_feedback()
    {
        var (c, ev, data) = Ready();
        Assert.Equal(AirPlayState.Ready, _conn.State);
        Assert.Equal(new[] { "ready", "np" }, _events.Seen);

        // The rest of the MRP startup, after the Apple TV's DEVICE_INFO.
        var rply = data.NextFrame(); // to the Apple TV's DEVICE_INFO sync
        Assert.Equal("rply", rply.Type);
        Assert.Equal(0x100000001UL, rply.Seqno);
        var types = new List<int?>();
        for (int i = 0; i < 2; i++)
        {
            var f = data.NextFrame();
            Assert.Equal("sync", f.Type);
            types.AddRange(DataStream.Protobufs(f.Payload).Select(Mrp.TypeOf));
        }
        Assert.Equal(new int?[] { Mrp.Type.SetConnectionState, Mrp.Type.ClientUpdatesConfig }, types);

        // Feedback every 2 s on the control link.
        Assert.True(c.NothingNew());
        _sched.Advance(TimeSpan.FromSeconds(2));
        var fb = c.Next();
        Assert.Equal("POST", fb.Method);
        Assert.Equal("/feedback", fb.Path);
        Assert.Equal("RTSP/1.0", fb.Protocol);
        c.Respond(fb);
        _sched.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("/feedback", c.Next().Path);
        Assert.Equal(AirPlayState.Ready, _conn.State);
        Assert.Equal(new[] { "ready", "np" }, _events.Seen);
    }

    [Fact]
    public void Second_SETUP_describes_the_MRP_data_stream()
    {
        var c = Verify();
        var setup = c.Next();
        var reply = new BplistDict();
        reply.Set("eventPort", 50001L);
        c.Respond(setup, 200, Plist(reply), "application/x-apple-binary-plist");
        _sched.RunPending();
        _tcp.Connections[1].Connected();
        _sched.RunPending();
        var record = c.Next();
        Assert.Equal("1", record.Headers["cseq"]);
        Assert.Equal(setup.Path, record.Path);
        c.Respond(record);
        _sched.RunPending();

        var streams = c.Next();
        Assert.Equal("2", streams.Headers["cseq"]);
        var root = (BplistDict)Bplist.Decode(streams.Body);
        var s = (BplistDict)((BplistArray)root.Get("streams")).Single();
        Assert.Equal(new[] { "channelID", "clientTypeUUID", "clientUUID", "controlType", "seed", "type", "wantsDedicatedSocket" },
            s.Select(kv => kv.Key));
        Assert.Equal("1910A70F-DBC0-4242-AF95-115DB30604E1", s.Get("clientTypeUUID"));
        Assert.Equal(2L, s.Get("controlType"));
        Assert.Equal(130L, s.Get("type"));
        Assert.Equal(true, s.Get("wantsDedicatedSocket"));
        long seed = (long)s.Get("seed");
        Assert.InRange(seed, 0L, 0x3FFFFFFFFFFFFFFFL);
    }

    [Fact]
    public void Event_link_requests_are_answered_200_with_their_CSeq()
    {
        var (_, ev, _) = Ready();
        ev.Send(Encoding.ASCII.GetBytes("POST /command RTSP/1.0\r\nCSeq: 7\r\nServer: AirTunes/870.14.1\r\nContent-Length: 0\r\n\r\n"));
        _sched.RunPending();
        var reply = new HttpParser();
        reply.Push(ev.Take());
        Assert.True(reply.TryNext(out var m));
        Assert.Equal(200, m.Code);
        Assert.Equal("RTSP/1.0", m.Protocol);
        Assert.Equal("7", m.Headers["cseq"]);
        Assert.Equal("AirTunes/870.14.1", m.Headers["server"]);
        Assert.Equal("0", m.Headers["audio-latency"]);
    }

    [Fact]
    public void Data_sync_frames_are_answered_and_Send_works_only_when_ready()
    {
        Assert.False(_conn.Send(Mrp.Command(Mrp.Cmd.Toggle)));
        var (_, _, data) = Ready();
        data.Take(); // startup messages

        data.Send(DataStream.EncodeSync(0x100000042UL, new List<byte[]>()));
        _sched.RunPending();
        var r = data.NextFrame();
        Assert.Equal("rply", r.Type);
        Assert.Equal(0x100000042UL, r.Seqno);

        Assert.True(_conn.Send(Mrp.Command(Mrp.Cmd.Toggle)));
        var f = data.NextFrame();
        Assert.Equal("sync", f.Type);
        Assert.InRange(f.Seqno, 0x100000000UL, 0x1FFFFFFFFUL);
        Assert.Equal(Mrp.Type.SendCommand, Mrp.TypeOf(DataStream.Protobufs(f.Payload).Single()));
    }

    // ---------------------------------------------------------------- failures

    [Fact]
    public void A_request_with_no_reply_times_out_and_closes_with_retry()
    {
        _conn.Pair();
        _sched.RunPending();
        var c = _tcp.Connections.Single();
        c.Connected();
        _sched.Advance(TimeSpan.FromSeconds(9.9));
        Assert.Empty(_events.Seen);
        _sched.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(new[] { "closed retry: no reply to POST /pair-pin-start" }, _events.Seen);
        Assert.True(c.Closed);
        Assert.Equal(AirPlayState.Closed, _conn.State);
    }

    [Fact]
    public void Pair_required_from_verify_closes_without_retry()
    {
        _conn.Connect(FakeAppleTvSide.Creds());
        _sched.RunPending();
        var c = new Peer(_tcp.Connections.Single());
        c.C.Connected();
        _sched.RunPending();
        var m1 = c.Next();
        c.Respond(m1, 200, Tlv((Tlv8Type.State, new byte[] { 2 }), (Tlv8Type.Error, new byte[] { 2 })));
        _sched.RunPending();
        Assert.Equal(new[] { "closed no-retry: Pair required" }, _events.Seen);
        Assert.True(c.C.Closed);
        Assert.Equal(AirPlayState.Closed, _conn.State);
    }

    [Fact]
    public void Refused_pair_verify_closes_without_retry_but_a_refused_RTSP_step_retries()
    {
        _conn.Connect(FakeAppleTvSide.Creds());
        _sched.RunPending();
        var c = new Peer(_tcp.Connections.Single());
        c.C.Connected();
        _sched.RunPending();
        c.Respond(c.Next(), 470);
        _sched.RunPending();
        Assert.Equal(new[] { "closed no-retry: /pair-verify answered 470" }, _events.Seen);

        _events.Seen.Clear();
        var c2 = Verify();
        c2.Respond(c2.Next(), 500);
        _sched.RunPending();
        Assert.Equal(new[] { "closed retry: SETUP answered 500" }, _events.Seen);
    }

    [Fact]
    public void A_bad_HAP_block_on_the_control_link_closes_with_retry()
    {
        var c = Verify();
        c.C.Deliver(new byte[] { 4, 0, 1, 2, 3, 4 }.Concat(new byte[16]).ToArray());
        _sched.RunPending();
        Assert.Equal(new[] { "closed retry: control link failed authentication" }, _events.Seen);
        Assert.True(c.C.Closed);
    }

    [Fact]
    public void A_bad_data_frame_closes_with_retry()
    {
        var (_, _, data) = Ready();
        _events.Seen.Clear();
        data.Send(new byte[] { 0, 0, 0, 5 }.Concat(new byte[28]).ToArray());
        _sched.RunPending();
        Assert.Single(_events.Seen);
        Assert.StartsWith("closed retry: data link: ", _events.Seen[0]);
        Assert.All(_tcp.Connections, c => Assert.True(c.Closed));
    }

    [Fact]
    public void No_device_info_from_the_Apple_TV_closes_with_retry()
    {
        var c = Verify();
        var setup = c.Next();
        var reply = new BplistDict();
        reply.Set("eventPort", 50001L);
        c.Respond(setup, 200, Plist(reply), "application/x-apple-binary-plist");
        _sched.RunPending();
        _tcp.Connections[1].Connected();
        _sched.RunPending();
        c.Respond(c.Next());
        _sched.RunPending();
        var streams = c.Next();
        var dataReply = new BplistDict();
        var s0 = new BplistDict();
        s0.Set("dataPort", 50002L);
        dataReply.Set("streams", new BplistArray { s0 });
        c.Respond(streams, 200, Plist(dataReply), "application/x-apple-binary-plist");
        _sched.RunPending();
        _tcp.Connections[2].Connected();
        _sched.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { "closed retry: no device info from the Apple TV" }, _events.Seen);
    }

    [Fact]
    public void SETUP_without_an_event_port_closes_with_retry()
    {
        var c = Verify();
        c.Respond(c.Next(), 200, Plist(new BplistDict()), "application/x-apple-binary-plist");
        _sched.RunPending();
        Assert.Equal(new[] { "closed retry: SETUP gave no event port" }, _events.Seen);
    }

    [Fact]
    public void A_dropped_link_closes_every_link_with_retry()
    {
        var (_, ev, _) = Ready();
        _events.Seen.Clear();
        ev.C.Drop("connection reset");
        _sched.RunPending();
        Assert.Equal(new[] { "closed retry: events link closed: connection reset" }, _events.Seen);
        Assert.All(_tcp.Connections, c => Assert.True(c.Closed));
        Assert.False(_conn.Send(Mrp.Command(Mrp.Cmd.Toggle)));
    }

    [Fact]
    public void No_local_address_fails_the_setup_with_a_clear_reason()
    {
        _conn.Connect(FakeAppleTvSide.Creds());
        _sched.RunPending();
        var c = new Peer(_tcp.Connections.Single());
        c.C.LocalAddress = null;
        c.C.Connected();
        _sched.RunPending();
        var m1 = c.Next();
        c.Respond(m1, 200, Pd(_atv.VerifyM2(AsFrame(FrameType.PvStart, m1.Body))));
        _sched.RunPending();
        var m3 = c.Next();
        c.Respond(m3, 200, Pd(_atv.VerifyM4(AsFrame(FrameType.PvNext, m3.Body))));
        _sched.RunPending();
        Assert.Equal(new[] { "closed retry: no local address on the control link" }, _events.Seen);
        Assert.True(c.NothingNew());
    }

    [Fact]
    public void An_exception_in_a_guarded_callback_reaches_the_error_log()
    {
        var (_, _, data) = Ready();
        _events.Seen.Clear();
        byte[] frame = DataStream.EncodeSync(0x100000042UL, new List<byte[]> { Mrp.Command(Mrp.Cmd.Toggle) });
        for (int i = DataStream.HeaderSize; i < frame.Length; i++) frame[i] = 0; // the payload is no longer a bplist
        data.Send(frame);
        _sched.RunPending();
        Assert.Single(_events.Seen);
        Assert.StartsWith("closed retry: data frame failed: ", _events.Seen[0]);
        var error = Assert.Single(_log.ErrorLines());
        Assert.StartsWith("AirPlay: data frame failed: ", error);
    }

    [Fact]
    public void An_exception_in_an_event_handler_is_logged_and_does_not_escape()
    {
        _events.OnReadyHook = () => throw new InvalidOperationException("boom");
        Ready();
        Assert.Equal(AirPlayState.Ready, _conn.State);
        Assert.True(_log.Has("boom"));
    }

    [Fact]
    public void Close_stops_every_link_and_no_event_fires_afterwards()
    {
        var (c, ev, data) = Ready();
        _events.Seen.Clear();

        // A reply that has arrived but whose handler has not run yet, then Close.
        _sched.Advance(TimeSpan.FromSeconds(2));
        var fb = c.Next();
        c.Respond(fb);
        data.Send(DataStream.EncodeSync(0x100000002UL, new List<byte[]> { Mrp.DeviceInfo("Living Room", "ATV-UID") }));
        _sched.Post(() => _conn.Close());
        _sched.RunPending();

        Assert.Equal(AirPlayState.Closed, _conn.State);
        Assert.All(_tcp.Connections, x => Assert.True(x.Closed));
        Assert.False(_conn.Send(Mrp.Command(Mrp.Cmd.Toggle)));
        int written = _tcp.Connections.Sum(x => x.Written.Count);

        _sched.Advance(TimeSpan.FromSeconds(60));
        Assert.Empty(_events.Seen);
        Assert.Equal(written, _tcp.Connections.Sum(x => x.Written.Count));
        Assert.Equal(3, _tcp.Connections.Count);
    }

    [Fact]
    public void Close_from_inside_OnReady_stops_the_now_playing_event()
    {
        _events.OnReadyHook = () => _conn.Close();
        Ready();
        Assert.Equal(new[] { "ready" }, _events.Seen);
        Assert.Equal(AirPlayState.Closed, _conn.State);
    }

    [Fact]
    public void Connect_again_replaces_the_previous_session()
    {
        _conn.Pair();
        _sched.RunPending();
        var first = _tcp.Connections.Single();
        first.Connected();
        _conn.Connect(FakeAppleTvSide.Creds());
        _sched.Advance(TimeSpan.FromSeconds(11));
        Assert.True(first.Closed);
        Assert.Empty(first.Written);
        Assert.Equal(2, _tcp.Connections.Count);
        // the old pin-start timeout never fires; the new session's link has not connected yet
        Assert.Empty(_events.Seen);
        Assert.Equal(AirPlayState.Verifying, _conn.State);
    }
}
