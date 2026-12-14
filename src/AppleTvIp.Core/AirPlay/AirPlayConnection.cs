using System;
using System.Collections.Generic;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.AirPlay
{
    public sealed class AirPlayOptions
    {
        public string Ip;
        public int Port = AirPlayConnection.DefaultPort;
        /// <summary>Our name in the RTSP SETUP and MRP DEVICE_INFO; null means <see cref="PairSetup.DisplayName"/>.</summary>
        public string Name;
    }

    public enum AirPlayState { Idle, Pairing, Pin, Paired, Verifying, Setup, Ready, Closed }

    /// <summary>Session events, all called on the scheduler thread. None fires after Close.</summary>
    public interface IAirPlayEvents
    {
        /// <summary>pair-setup wants the PIN shown on the TV.</summary>
        void OnPin();
        void OnPaired(Credentials creds);
        /// <summary>The Now Playing session is up.</summary>
        void OnReady();
        void OnNowPlaying(NowPlaying np);
        /// <summary>Failed or lost; <paramref name="retry"/> is false when only pairing again can help.</summary>
        void OnClosed(string reason, bool retry);
    }

    /// <summary>What the controller drives (so it can be tested with a double).</summary>
    internal interface IAirPlaySession
    {
        void Pair();
        bool Pin(string pin);
        void Connect(Credentials creds);
        void Close();
        bool Send(byte[] protobuf);
        AirPlayState State { get; }
    }

    /// <summary>
    /// One AirPlay 2 remote-control session to an Apple TV, for Now Playing (port of
    /// src/airplay/connection.lua, following pyatv 0.18.0 ap2_session.py, auth/hap.py,
    /// channels.py, support/rtsp.py and protocols/mrp/protocol.py):
    /// <list type="bullet">
    /// <item>pairing: POST /pair-pin-start, /pair-setup ×3 (raw TLV8 bodies);</item>
    /// <item>connect: POST /pair-verify ×2, then HAP framing on the control link (Control-Salt);
    /// RTSP SETUP → event link (Events-Salt), RECORD, SETUP streams → data link
    /// (DataStream-Salt&lt;seed&gt;); on the data link DEVICE_INFO (wait for the Apple TV's),
    /// SET_CONNECTION_STATE, CLIENT_UPDATES_CONFIG; then POST /feedback every 2 s.</item>
    /// </list>
    /// Every method is called on the scheduler thread and every event is raised there. Socket,
    /// timer and background callbacks of an earlier session are dropped by a generation counter;
    /// any exception in them becomes a logged close with retry. Split by concern: this file (API,
    /// pairing, scheduling), AirPlayConnection.Control.cs (links, control requests, RTSP) and
    /// AirPlayConnection.Channels.cs (event link, data link, MRP, feedback).
    /// </summary>
    public sealed partial class AirPlayConnection : IAirPlaySession
    {
        public const int DefaultPort = 7000;
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan FeedbackInterval = TimeSpan.FromSeconds(2);

        private const string ClientTypeUuid = "1910A70F-DBC0-4242-AF95-115DB30604E1";
        private const ulong SeedMask = 0x3FFFFFFFFFFFFFFF;

        private static readonly List<KeyValuePair<string, string>> PairHeaders = new List<KeyValuePair<string, string>>
        {
            H("User-Agent", "AirPlay/320.20"), H("Connection", "keep-alive"),
            H("X-Apple-HKP", "3"), H("Content-Type", "application/octet-stream"),
        };

        private readonly AirPlayOptions _options;
        private readonly IScheduler _scheduler;
        private readonly ITcpConnector _tcp;
        private readonly IRandomSource _random;
        private readonly ILog _log;
        private readonly IAirPlayEvents _events;

        private AirPlayState _state = AirPlayState.Idle;
        private int _generation;
        private readonly List<Link> _links = new List<Link>();
        private Link _control, _data;

        // Control-link requests: one at a time, answered in order.
        private readonly Queue<Request> _queue = new Queue<Request>();
        private Request _pending;
        private HttpParser _controlParser;
        private ICancelable _requestTimer, _deviceInfoTimer, _feedbackTimer;

        private PairSetup _setup;
        private PairVerify _verifier;
        private Credentials _creds;
        private PlayerState _model;

        // RTSP session.
        private int _cseq;
        private string _uri, _dacpId, _activeRemote;

        // Data stream.
        private DataStreamReader _reader;
        private ulong _sendSeqno;
        private bool _awaitingDeviceInfo;

        public AirPlayConnection(AirPlayOptions options, PlatformServices platform, IAirPlayEvents events)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (platform == null) throw new ArgumentNullException(nameof(platform));
            _scheduler = platform.Scheduler ?? throw new ArgumentNullException(nameof(platform), "Scheduler missing");
            _tcp = platform.Tcp ?? throw new ArgumentNullException(nameof(platform), "Tcp missing");
            _random = platform.Random ?? throw new ArgumentNullException(nameof(platform), "Random missing");
            _log = platform.Log;
            _events = events ?? throw new ArgumentNullException(nameof(events));
        }

        public AirPlayState State => _state;

        private string Name => _options.Name ?? PairSetup.DisplayName;

        // ================================================================ public API

        public void Pair()
        {
            Close();
            _generation++;
            _state = AirPlayState.Pairing;
            var setup = new PairSetup(_random, airplay: true);
            _setup = setup;
            Guard("pair", () => OpenControl(() =>
                PostTlv("/pair-pin-start", null, _ =>
                    PostTlv("/pair-setup", setup.M1(), m2 =>
                    {
                        try { setup.OnM2(m2); }
                        catch (PairingException e) { Fail(e.Message, false); return; }
                        _state = AirPlayState.Pin;
                        Emit("pin", e => e.OnPin());
                    }))));
        }

        public bool Pin(string pin)
        {
            if (_state != AirPlayState.Pin) return false;
            _state = AirPlayState.Pairing;
            var s = _setup;
            InBackground("pair-setup M3", () => s.M3(pin),
                m3 => PostTlv("/pair-setup", m3, m4 =>
                {
                    byte[] m5;
                    try
                    {
                        s.OnM4(m4);
                        m5 = s.M5();
                    }
                    catch (PairingException e) { Fail(e.Message, false); return; }
                    PostTlv("/pair-setup", m5, m6 =>
                    {
                        Credentials creds;
                        try { creds = s.OnM6(m6); }
                        catch (PairingException e) { Fail(e.Message, false); return; }
                        Log("paired");
                        Close();
                        _state = AirPlayState.Paired;
                        Emit("paired", e => e.OnPaired(creds));
                    });
                }),
                e =>
                {
                    if (e is PairingException) Fail(e.Message, false);
                    else Fail("internal error: " + e.Message, true);
                });
            return true;
        }

        public void Connect(Credentials creds)
        {
            if (creds == null) throw new ArgumentNullException(nameof(creds));
            Close();
            _generation++;
            _state = AirPlayState.Verifying;
            _creds = creds;
            _model = new PlayerState();
            var v = new PairVerify(creds, _random, airplay: true);
            _verifier = v;
            Guard("connect", () => OpenControl(() =>
                PostTlv("/pair-verify", v.M1(), m2 =>
                {
                    byte[] m3;
                    try { m3 = v.OnM2(m2); }
                    catch (PairingException e)
                    {
                        bool pairAgain = e.Message.StartsWith("Pair required", StringComparison.Ordinal)
                            || e.Message == "Apple TV signature invalid";
                        Fail(e.Message, !pairAgain);
                        return;
                    }
                    PostTlv("/pair-verify", m3, m4 =>
                    {
                        try { v.OnM4(m4); }
                        catch (PairingException e) { Fail(e.Message, false); return; }
                        byte[][] keys = v.Derive("Control-Salt", "Control-Write-Encryption-Key", "Control-Read-Encryption-Key");
                        _control.Hap = new Hap(keys[0], keys[1]);
                        Log("pair-verify done");
                        StartRtsp();
                    });
                })));
        }

        /// <summary>Closes every link; no event fires afterwards.</summary>
        public void Close()
        {
            _generation++;
            foreach (var l in _links)
            {
                try { l.Connection?.Close(); }
                catch (Exception e) { Log(l.Name + " link close failed: " + e.Message); }
            }
            _links.Clear();
            _control = null;
            _data = null;
            _pending = null;
            _queue.Clear();
            Cancel(ref _requestTimer);
            Cancel(ref _deviceInfoTimer);
            Cancel(ref _feedbackTimer);
            _awaitingDeviceInfo = false;
            if (_state != AirPlayState.Idle) _state = AirPlayState.Closed;
        }

        /// <summary>Sends an MRP message on the data link; true only when the session is ready.</summary>
        public bool Send(byte[] protobuf)
        {
            if (_state != AirPlayState.Ready) return false;
            return SendRaw(protobuf);
        }

        // ================================================================ failure and scheduling

        private void Fail(string reason, bool retry)
        {
            if (_state == AirPlayState.Closed || _state == AirPlayState.Idle) return;
            Log("failed: " + reason);
            Close();
            Emit("closed", e => e.OnClosed(reason, retry));
        }

        /// <summary>Runs a callback; an exception becomes a logged close with retry instead of escaping.</summary>
        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Log(what + " failed: " + e.GetType().Name + ": " + e.Message);
                LogError(what, e);
                try { Fail(what + " failed: " + e.Message, true); }
                catch (Exception inner) { Log("close failed: " + inner.Message); }
            }
        }

        /// <summary>Raises an event; an exception from the receiver is logged and the session goes on.</summary>
        private void Emit(string what, Action<IAirPlayEvents> call)
        {
            try { call(_events); }
            catch (Exception e) { Log(what + " event handler failed: " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Runs <paramref name="action"/> later (in a callback of its own when the delay is zero), only if this session is still current.</summary>
        private ICancelable Later(TimeSpan delay, string what, Action action)
        {
            int g = _generation;
            Action run = () =>
            {
                if (g == _generation) Guard(what, action);
            };
            if (delay <= TimeSpan.Zero)
            {
                _scheduler.Post(run);
                return null;
            }
            return _scheduler.After(delay, run);
        }

        private void InBackground<T>(string what, Func<T> work, Action<T> done, Action<Exception> failed)
        {
            int g = _generation;
            _scheduler.RunInBackground(work,
                result =>
                {
                    if (g == _generation) Guard(what, () => done(result));
                },
                e =>
                {
                    if (g == _generation) Guard(what, () => failed(e));
                });
        }

        private static void Cancel(ref ICancelable timer)
        {
            timer?.Cancel();
            timer = null;
        }

        private void Log(string text)
        {
            if (_log == null) return;
            try { _log.Debug("AirPlay: " + text); }
            catch (Exception) { /* logging must not break the session */ }
        }

        /// <summary>An unexpected exception, for the error log (rate-limited by the module).</summary>
        private void LogError(string what, Exception e)
        {
            if (_log == null) return;
            try { _log.Error("AirPlay: " + what + " failed: " + ErrorText.Describe(e)); }
            catch (Exception) { /* logging must not break the session */ }
        }

        private static KeyValuePair<string, string> H(string name, string value) => new KeyValuePair<string, string>(name, value);
    }
}
