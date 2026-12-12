using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Companion;
using AppleTvIp.Core.Tests.Fakes;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Controller;

/// <summary>
/// The Apple TV end of one TCP connection: answers pair-setup and pair-verify through
/// <see cref="FakeAppleTvSide"/>, then decrypts the session frames we send (in counter order, as
/// the real Apple TV does) and answers requests that have a responder.
/// </summary>
internal sealed class AppleTvPeer
{
    private readonly FrameReader _reader = new();
    private readonly object _lock = new();
    private readonly List<OpackDict> _received = new();
    private ulong _inCounter, _outCounter;

    public AppleTvPeer(string pin = "1234")
    {
        Side = new FakeAppleTvSide(pin);
        foreach (var name in StartupRequests)
        {
            Responders[name] = _ => new OpackDict();
        }
        foreach (var name in new[] { "_mcc", "_launchApp", "_tiStop", "FetchLaunchableApplicationsEvent" })
        {
            Responders[name] = _ => new OpackDict();
        }
    }

    /// <summary>The requests the controller sends when a session starts, in order.</summary>
    public static readonly string[] StartupRequests = { "_systemInfo", "_touchStart", "_sessionStart", "TVRCSessionStart", "_tiStart" };

    public FakeAppleTvSide Side { get; }

    /// <summary>Request name to reply content; return null to leave the request unanswered.</summary>
    public Dictionary<string, Func<OpackDict, OpackDict>> Responders { get; } = new();

    /// <summary>Pair-setup states (3: M3, 5: M5) whose reply is held in <see cref="Held"/> instead of sent.</summary>
    public HashSet<byte> HoldSetupStates { get; } = new();

    /// <summary>Held pair-setup replies, for the test to deliver later (or never).</summary>
    public Queue<byte[]> Held { get; } = new();

    /// <summary>Pair-verify finished: frames are encrypted from here on.</summary>
    public bool Verified { get; private set; }

    /// <summary>The first frame that failed to decrypt, if any.</summary>
    public string Error { get; private set; }

    /// <summary>Every session message received, decrypted, in order.</summary>
    public List<OpackDict> Received
    {
        get { lock (_lock) return new List<OpackDict>(_received); }
    }

    /// <summary>Received messages with this name (_i).</summary>
    public List<OpackDict> Named(string name) => Received.Where(m => (m["_i"] as string) == name).ToList();

    /// <summary>Takes bytes we wrote to the socket and returns the Apple TV's reply frames.</summary>
    public List<byte[]> Receive(byte[] data)
    {
        var replies = new List<byte[]>();
        _reader.Push(data);
        while (_reader.TryNext(out byte type, out byte[] header, out byte[] payload))
        {
            byte[] frame = header.Concat(payload).ToArray();
            switch (type)
            {
                case FrameType.PsStart:
                    replies.Add(FakeAppleTvSide.Reply(FrameType.PsNext, Side.SetupM2(frame)));
                    break;
                case FrameType.PsNext:
                {
                    var (_, msg) = FakeAppleTvSide.OpenFrame(frame);
                    byte state = FakeAppleTvSide.Pd(msg)[Tlv8Type.State][0];
                    byte[] reply = FakeAppleTvSide.Reply(FrameType.PsNext, state == 3 ? Side.SetupM4(frame) : Side.SetupM6(frame));
                    if (HoldSetupStates.Contains(state))
                    {
                        Held.Enqueue(reply);
                    }
                    else
                    {
                        replies.Add(reply);
                    }
                    break;
                }
                case FrameType.PvStart:
                    replies.Add(FakeAppleTvSide.Reply(FrameType.PvNext, Side.VerifyM2(frame)));
                    break;
                case FrameType.PvNext:
                    replies.Add(FakeAppleTvSide.Reply(FrameType.PvNext, Side.VerifyM4(frame)));
                    Verified = true;
                    break;
                case FrameType.EOpack:
                    OnSessionFrame(header, payload, replies);
                    break;
                default:
                    Error ??= "unexpected frame type " + type;
                    break;
            }
        }
        return replies;
    }

    private void OnSessionFrame(byte[] header, byte[] payload, List<byte[]> replies)
    {
        byte[] plain = Aead.Open(Side.VerifyClientToServerKey, Aead.CounterNonce(_inCounter), payload, header);
        if (plain == null)
        {
            Error ??= "frame " + _inCounter + " failed to decrypt";
            return;
        }
        _inCounter++;
        var msg = (OpackDict)Opack.Decode(plain, out _);
        lock (_lock)
        {
            _received.Add(msg);
        }
        if (Opack.Int(msg["_t"]) == 2 && msg["_i"] is string name && Responders.TryGetValue(name, out var respond))
        {
            var content = respond((OpackDict)msg["_c"]);
            if (content != null)
            {
                replies.Add(ReplyFrame(msg, content));
            }
        }
    }

    /// <summary>An encrypted response to <paramref name="request"/>; with an error it carries _em.</summary>
    public byte[] ReplyFrame(OpackDict request, OpackDict content, string error = null)
    {
        var d = new OpackDict();
        d["_c"] = content;
        d["_t"] = 3L;
        d["_x"] = Opack.Int(request["_x"]);
        if (error != null)
        {
            d["_em"] = error;
        }
        return Seal(d);
    }

    /// <summary>An encrypted event frame.</summary>
    public byte[] EventFrame(string name, OpackDict content)
    {
        var d = new OpackDict();
        d["_i"] = name;
        d["_t"] = 1L;
        d["_c"] = content;
        d["_x"] = 1L;
        return Seal(d);
    }

    /// <summary>Frame bytes that will not decrypt (and use up a counter on our side).</summary>
    public byte[] GarbageFrame()
    {
        var payload = new byte[40];
        return Frame.Header(FrameType.EOpack, payload.Length).Concat(payload).ToArray();
    }

    private byte[] Seal(OpackDict msg)
    {
        byte[] plain = Opack.Encode(msg);
        byte[] header = Frame.Header(FrameType.EOpack, plain.Length + 16);
        byte[] sealedData = Aead.Seal(Side.VerifyServerToClientKey, Aead.CounterNonce(_outCounter++), plain, header);
        return header.Concat(sealedData).ToArray();
    }
}

/// <summary>
/// An <see cref="AppleTvController"/> on a <see cref="ManualScheduler"/> with fake sockets, files
/// and view, and an <see cref="AppleTvPeer"/> answering on every TCP connection. Use
/// <see cref="Connected"/> to get a controller that is paired and in session.
/// </summary>
internal sealed class ControllerHarness
{
    public const string AtvIp = "10.0.5.118";
    public const int AtvPort = 49153;

    /// <summary>A pyatv-format credential string (not for the fake Apple TV).</summary>
    public static readonly string ValidCreds =
        string.Concat(Enumerable.Repeat("11", 32)) + ":" + string.Concat(Enumerable.Repeat("22", 32)) + ":" +
        Hex.Encode(System.Text.Encoding.ASCII.GetBytes("ATV")) + ":" +
        Hex.Encode(System.Text.Encoding.ASCII.GetBytes("0a0b0c0d-1111-2222-3333-444455556666"));

    private readonly Dictionary<FakeTcpConnection, AppleTvPeer> _peers = new();
    private readonly Dictionary<FakeTcpConnection, int> _consumed = new();

    /// <summary>Unix time (seconds) when the scheduler's clock reads zero.</summary>
    public const double UnixBase = 1_765_400_000;

    /// <param name="wrapScheduler">Optionally wraps the scheduler the controller gets (for fault injection).</param>
    /// <param name="nowPlaying">The Now Playing option: AirPlay sessions are <see cref="FakeAirPlaySession"/>s.</param>
    /// <param name="savedAirPlayCredentials">Put in the AirPlay credential file before the start.</param>
    public ControllerHarness(string ipAddress = "", string deviceName = "Living Room", string savedCredentials = null,
        Func<ManualScheduler, IScheduler> wrapScheduler = null, bool nowPlaying = false, string savedAirPlayCredentials = null, int? appSlots = null)
    {
        Scheduler = new ManualScheduler();
        Tcp = new FakeTcpConnector(Scheduler);
        Udp = new FakeUdpFactory(Scheduler);
        Files = new MemoryFileStore();
        Log = new ListLog();
        View = new RecordingView();
        Options = new ControllerOptions { IpAddress = ipAddress, DeviceName = deviceName, NowPlaying = nowPlaying };
        if (appSlots.HasValue) Options.AppSlots = appSlots.Value;
        if (savedCredentials != null)
        {
            Files.Files[StorageKey + ".txt"] = savedCredentials;
        }
        if (savedAirPlayCredentials != null)
        {
            Files.Files[StorageKey + "-airplay.txt"] = savedAirPlayCredentials;
        }
        Controller = new AppleTvController(Options, new PlatformServices
        {
            Scheduler = wrapScheduler != null ? wrapScheduler(Scheduler) : Scheduler,
            Tcp = Tcp, Udp = Udp, Files = Files, Log = Log, Random = new SecureRandomSource(),
            UnixNow = () => UnixNow,
        }, View);
        Controller.AirPlaySessionFactory = (options, events) =>
        {
            var session = new FakeAirPlaySession(options, events);
            AirPlaySessions.Add(session);
            return session;
        };
    }

    /// <summary>The controller's clock: <see cref="UnixBase"/> plus the scheduler's time.</summary>
    public double UnixNow => UnixBase + Scheduler.Now.TotalSeconds;

    /// <summary>Every AirPlay session the controller made, in order.</summary>
    public List<FakeAirPlaySession> AirPlaySessions { get; } = new();

    /// <summary>The newest AirPlay session (null if none).</summary>
    public FakeAirPlaySession AirPlay => AirPlaySessions.LastOrDefault();

    public ManualScheduler Scheduler { get; }
    public FakeTcpConnector Tcp { get; }
    public FakeUdpFactory Udp { get; }
    public MemoryFileStore Files { get; }
    public ListLog Log { get; }
    public RecordingView View { get; }
    public ControllerOptions Options { get; }
    public AppleTvController Controller { get; }

    /// <summary>The PIN new peers expect.</summary>
    public string Pin { get; set; } = "1234";

    /// <summary>The credential file name for these options (IP, else name, else default).</summary>
    public string StorageKey =>
        System.Text.RegularExpressions.Regex.Replace(
            Options.IpAddress != "" ? Options.IpAddress : Options.DeviceName != "" ? Options.DeviceName : "default",
            "[^A-Za-z0-9_-]", "_");

    /// <summary>The newest TCP connection.</summary>
    public FakeTcpConnection Connection => Tcp.Connections.Last();

    /// <summary>The Apple TV end of the newest connection.</summary>
    public AppleTvPeer Peer => PeerFor(Connection);

    public AppleTvPeer PeerFor(FakeTcpConnection c)
    {
        if (!_peers.TryGetValue(c, out var peer))
        {
            peer = new AppleTvPeer(Pin);
            _peers[c] = peer;
            _consumed[c] = 0;
        }
        return peer;
    }

    /// <summary>The mDNS answer for "Living Room" (tests/vectors/mdns.json entry 1), optionally on another port.</summary>
    public static byte[] LivingRoomResponse(int port = AtvPort)
    {
        string hex = Hex.Encode(Vectors.Bytes(Vectors.Load("mdns")[1], "packed"));
        // The SRV record: priority 0, weight 0, port 49153 (c001).
        hex = hex.Replace("001900000000c001", "001900000000" + port.ToString("x4"));
        return Hex.Decode(hex);
    }

    public void Run() => Scheduler.RunPending();

    public void Advance(double seconds) => Scheduler.Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>Start, then let the 0.5 s startup connect run.</summary>
    public void Start()
    {
        Controller.Start();
        Advance(0.5);
    }

    /// <summary>Delivers an mDNS answer (default: Living Room on <see cref="AtvPort"/>) from the Apple TV.</summary>
    public void AnswerDiscovery(byte[] packet = null, string from = AtvIp)
    {
        Udp.Deliver(from, packet ?? LivingRoomResponse());
        Run();
    }

    /// <summary>Completes the TCP connect of the newest connection.</summary>
    public FakeTcpConnection Accept()
    {
        var c = Connection;
        c.Connected();
        Run();
        return c;
    }

    /// <summary>Feeds everything written so far to the peers and delivers their replies, until quiet.</summary>
    public void Pump()
    {
        for (int round = 0; round < 1000; round++)
        {
            Run();
            bool any = false;
            foreach (var c in Tcp.Connections.ToArray())
            {
                var peer = PeerFor(c);
                while (_consumed[c] < c.Written.Count)
                {
                    byte[] data = c.Written[_consumed[c]++];
                    foreach (var reply in peer.Receive(data))
                    {
                        c.Deliver(reply);
                    }
                    any = true;
                }
            }
            if (!any)
            {
                return;
            }
        }
        throw new InvalidOperationException("Pump: no quiet point after 1000 rounds");
    }

    /// <summary>Discovery answer, TCP connect and every handshake step the peer can answer.</summary>
    public void DiscoverConnectAndPump()
    {
        AnswerDiscovery();
        Accept();
        Pump();
    }

    /// <summary>Pair with the PIN, then pair-verify and start the session.</summary>
    public void PairAndConnect(string pin = null)
    {
        Controller.Pair();
        Run();
        DiscoverConnectAndPump();
        Assert.Equal("Pairing… enter the PIN shown on the TV", View.StatusText);
        Controller.SubmitPin(pin ?? Pin);
        Pump();
        DiscoverConnectAndPump();
    }

    /// <summary>A controller in session with the fake Apple TV.</summary>
    /// <param name="pair">Pair with a PIN first (slower: SRP); otherwise start from saved credentials.</param>
    /// <param name="nowPlaying">The Now Playing option.</param>
    /// <param name="airPlayCredentials">Saved AirPlay credentials (with <paramref name="nowPlaying"/>).</param>
    public static ControllerHarness Connected(bool pair = false, string ipAddress = "", string deviceName = "Living Room",
        bool nowPlaying = false, string airPlayCredentials = null)
    {
        var h = new ControllerHarness(ipAddress, deviceName, pair ? null : FakeAppleTvSide.Creds().Format(),
            nowPlaying: nowPlaying, savedAirPlayCredentials: airPlayCredentials);
        h.Start();
        if (pair)
        {
            h.PairAndConnect();
        }
        else
        {
            h.DiscoverConnectAndPump();
        }
        Assert.Equal("Connected", h.View.StatusText);
        Assert.True(h.View.IsConnected);
        return h;
    }
}

/// <summary>
/// The controller's AirPlay session, as a test double: records what the controller asks of it, and
/// raises the session events when the test calls <see cref="ShowPin"/>, <see cref="Paired"/>,
/// <see cref="Ready"/>, <see cref="Show"/> or <see cref="Drop"/>.
/// </summary>
internal sealed class FakeAirPlaySession : IAirPlaySession
{
    public FakeAirPlaySession(AirPlayOptions options, IAirPlayEvents events)
    {
        Options = options;
        Events = events;
    }

    public AirPlayOptions Options { get; }
    public IAirPlayEvents Events { get; }
    public AirPlayState State { get; private set; } = AirPlayState.Idle;
    public List<string> Calls { get; } = new();
    public List<byte[]> Sent { get; } = new();
    public Credentials ConnectedWith { get; private set; }
    public string PinGiven { get; private set; }
    public bool Closed => Calls.Contains("Close");

    public void Pair()
    {
        Calls.Add("Pair");
        State = AirPlayState.Pairing;
    }

    public bool Pin(string pin)
    {
        Calls.Add("Pin");
        if (State != AirPlayState.Pin)
        {
            return false;
        }
        PinGiven = pin;
        State = AirPlayState.Pairing;
        return true;
    }

    public void Connect(Credentials creds)
    {
        Calls.Add("Connect");
        ConnectedWith = creds;
        State = AirPlayState.Verifying;
    }

    public void Close()
    {
        Calls.Add("Close");
        if (State != AirPlayState.Idle)
        {
            State = AirPlayState.Closed;
        }
    }

    public bool Send(byte[] protobuf)
    {
        if (State != AirPlayState.Ready)
        {
            return false;
        }
        Sent.Add(protobuf);
        return true;
    }

    /// <summary>pair-setup M2 arrived: the TV shows PIN 2.</summary>
    public void ShowPin()
    {
        State = AirPlayState.Pin;
        Events.OnPin();
    }

    public void Paired(Credentials creds)
    {
        State = AirPlayState.Paired;
        Events.OnPaired(creds);
    }

    public void Ready()
    {
        State = AirPlayState.Ready;
        Events.OnReady();
    }

    public void Show(NowPlaying np) => Events.OnNowPlaying(np);

    /// <summary>The session fails or is lost (as AirPlayConnection does: closed first, then the event).</summary>
    public void Drop(string reason, bool retry)
    {
        State = AirPlayState.Closed;
        Events.OnClosed(reason, retry);
    }
}

/// <summary>A scheduler whose next <see cref="After"/> throws once <see cref="ThrowOnNextAfter"/> is set.</summary>
internal sealed class FlakyScheduler : IScheduler
{
    private readonly IScheduler _inner;

    public FlakyScheduler(IScheduler inner) => _inner = inner;

    public bool ThrowOnNextAfter { get; set; }

    public void Post(Action action) => _inner.Post(action);

    public ICancelable After(TimeSpan delay, Action action)
    {
        if (ThrowOnNextAfter)
        {
            ThrowOnNextAfter = false;
            throw new InvalidOperationException("scheduler refused a timer");
        }
        return _inner.After(delay, action);
    }

    public void RunInBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed) =>
        _inner.RunInBackground(work, done, failed);
}

/// <summary>
/// Sockets that answer by themselves, for a controller on a real <see cref="SerialScheduler"/>:
/// every mDNS query gets the Living Room answer and every TCP connection talks to an
/// <see cref="AppleTvPeer"/> as the bytes are written.
/// </summary>
internal sealed class LoopbackAppleTv : ITcpConnector, IUdpFactory
{
    private readonly IScheduler _scheduler;
    private readonly List<AppleTvPeer> _peers = new();

    public LoopbackAppleTv(IScheduler scheduler) => _scheduler = scheduler;

    public AppleTvPeer Peer
    {
        get { lock (_peers) return _peers.LastOrDefault(); }
    }

    public ITcpConnection Connect(string host, int port, ITcpHandler handler)
    {
        var peer = new AppleTvPeer();
        lock (_peers)
        {
            _peers.Add(peer);
        }
        var c = new Connection(_scheduler, peer, handler);
        _scheduler.Post(() => c.Invoke(handler.OnConnected));
        return c;
    }

    public IUdpEndpoint Open(Action<string, byte[]> onReceived) => new Udp(_scheduler, onReceived);

    private sealed class Connection : ITcpConnection
    {
        private readonly IScheduler _scheduler;
        private readonly AppleTvPeer _peer;
        private readonly ITcpHandler _handler;
        private volatile bool _closed;

        public string LocalAddress => "10.0.2.89";

        public Connection(IScheduler scheduler, AppleTvPeer peer, ITcpHandler handler)
        {
            _scheduler = scheduler;
            _peer = peer;
            _handler = handler;
        }

        public void Invoke(Action call)
        {
            if (!_closed)
            {
                call();
            }
        }

        public void Write(byte[] data)
        {
            List<byte[]> replies;
            lock (_peer)
            {
                replies = _peer.Receive(data);
            }
            foreach (var reply in replies)
            {
                _scheduler.Post(() => Invoke(() => _handler.OnData(reply)));
            }
        }

        public void Close() => _closed = true;
    }

    private sealed class Udp : IUdpEndpoint
    {
        private readonly IScheduler _scheduler;
        private readonly Action<string, byte[]> _onReceived;

        public Udp(IScheduler scheduler, Action<string, byte[]> onReceived)
        {
            _scheduler = scheduler;
            _onReceived = onReceived;
        }

        public void Send(string host, int port, byte[] data) =>
            _scheduler.Post(() => _onReceived(ControllerHarness.AtvIp, ControllerHarness.LivingRoomResponse()));

        public void Close() { }
    }
}
