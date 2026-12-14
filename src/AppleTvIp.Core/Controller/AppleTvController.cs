using System;
using System.Globalization;
using System.Text;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Controller
{
    /// <summary>
    /// Finds the Apple TV (mDNS), connects (TCP), runs pair-setup (PIN) or pair-verify, starts the
    /// encrypted Companion session, reports status and retries with backoff. Ported from
    /// src/plugin/controller.lua (credentials, connection, discovery, frames, session start,
    /// pair-verify, pair-setup, connect and retry); the partial files hold one concern each.
    /// <para>
    /// States: idle → discovering → connecting → verifying → starting → ready. Pairing is a separate
    /// path started by <see cref="Pair"/>; with <see cref="ControllerOptions.NowPlaying"/> on it has a
    /// second step (PairingAirPlay, PIN 2 of 2) and an AirPlay session runs beside Companion while
    /// it is ready (AppleTvController.NowPlaying.cs). Every public method posts onto the scheduler and returns
    /// at once, so callers may be on any thread; all state lives on the scheduler thread. A
    /// generation counter, bumped on every reset, makes stale timer, socket and background
    /// callbacks do nothing. Every callback runs guarded: an exception becomes a logged failure
    /// (and a retry where the Lua retries), never an exception on the scheduler thread.
    /// </para>
    /// </summary>
    public sealed partial class AppleTvController
    {
        private static readonly int[] Backoff = { 2, 4, 8, 30 };
        private const int DiscoveryTries = 4;
        private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan NotFoundRetry = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(0.5);

        /// <summary>Pairing: pair-setup (step 1 of 2 with Now Playing on). PairingAirPlay: step 2 of 2.</summary>
        private enum State { Idle, Discovering, Connecting, Verifying, Starting, Ready, Pairing, PairingAirPlay }

        private readonly IScheduler _scheduler;
        private readonly ITcpConnector _tcp;
        private readonly IUdpFactory _udpFactory;
        private readonly IFileStore _files;
        private readonly ILog _log;
        private readonly IRandomSource _random;
        private readonly IControllerView _view;
        private readonly string _ipAddress;
        private readonly int _mdnsPort;

        private State _state = State.Idle;
        private int _attempt;
        private bool _unstable; // Ready for less than 30 s so far
        private int _generation;
        private bool _running;
        private int _runId;
        private bool _startupConnectPending; // Start's 0.5 s connect has not run (and nothing else has connected)
        private string _deviceName;
        private string _credentialsText = "";
        private bool? _connectedShown;
        private bool? _pinNeededShown;

        public AppleTvController(ControllerOptions options, PlatformServices platform, IControllerView view)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (platform == null) throw new ArgumentNullException(nameof(platform));
            _view = view ?? throw new ArgumentNullException(nameof(view));
            _scheduler = platform.Scheduler;
            _tcp = platform.Tcp;
            _udpFactory = platform.Udp;
            _files = platform.Files;
            _log = platform.Log;
            _random = platform.Random;
            _ipAddress = (options.IpAddress ?? "").Trim();
            _deviceName = (options.DeviceName ?? "").Trim();
            _mdnsPort = options.MdnsPort;
            _appCount = Math.Max(0, options.AppSlots);
            _slots = new AppSlots(_appCount);
            _nowPlaying = options.NowPlaying;
            _airPlayPort = options.AirPlayPort;
            _unixNow = platform.UnixNow ?? SystemUnixNow;
            AirPlaySessionFactory = (o, events) => new AirPlay.AirPlayConnection(o, platform, events);
        }

        // ------------------------------------------------------------ inputs

        /// <summary>Shows "Starting…" and connects 0.5 s later (unless Pair was pressed meanwhile).</summary>
        public void Start() => Post("Start", DoStart);

        /// <summary>Drops the connection and stops every timer and retry.</summary>
        public void Stop() => Post("Stop", DoStop);

        /// <summary>Starts pair-setup: the Apple TV shows a PIN for <see cref="SubmitPin"/>.</summary>
        public void Pair() => Post("Pair", DoPair);

        /// <summary>The PIN shown on the TV (surrounding spaces are fine); one typed early is held until the TV asks.</summary>
        public void SubmitPin(string pin) => Post("PIN", () => DoSubmitPin(pin));

        /// <summary>Forgets the credentials (and deletes the file).</summary>
        public void Unpair() => Post("Unpair", DoUnpair);

        /// <summary>A pasted pyatv credential string: saved and used to connect.</summary>
        public void SetCredentials(string text) => Post("Credentials", () => DoSetCredentials(text));

        private void DoStart()
        {
            if (_running) return;
            _running = true;
            _attempt = 0;
            int run = ++_runId;
            _startupConnectPending = true;
            LoadSlots(); // saved names show before the Apple TV's list arrives
            Status(StatusCode.Initializing, "Starting…");
            if (_deviceName != "") ToView("DeviceName", v => v.DeviceName(_deviceName));
            NpShowInitial();
            // Not if Pair was pressed in the meantime: that would cut the pairing off.
            _scheduler.After(StartupDelay, () =>
            {
                if (run == _runId && _startupConnectPending && !_pairing) Guard("connect", ConnectNow);
            });
        }

        private void DoStop()
        {
            CancelFallback();
            _running = false;
            _runId++;
            _startupConnectPending = false;
            EndPairing();
            Reset();
            _state = State.Idle;
            if (_udp != null)
            {
                var udp = _udp;
                _udp = null;
                try { udp.Close(); }
                catch (Exception e) { Log("UDP close failed: " + e.Message); }
            }
            ShowConnected(false);
            Log("stopped");
        }

        private void DoPair()
        {
            CancelFallback();
            if (!_running)
            {
                Log("Pair ignored: not started");
                return;
            }
            _npPairError = null;
            StartPairing();
        }

        private void DoUnpair()
        {
            CancelFallback();
            EndPairing();
            Reset();
            Save(null);
            NpUnpair();
            _state = State.Idle;
            Status(StatusCode.Compromised, "Not paired");
        }

        private void DoSetCredentials(string text)
        {
            text = text ?? "";
            if (text == "") return;
            CancelFallback();
            Credentials creds;
            try
            {
                creds = Credentials.Parse(text);
            }
            catch (FormatException e)
            {
                // Like the Q-SYS Credentials control, the text stays as typed: the next connect reports it.
                Log("credentials: " + e.Message);
                ShowCredentials(text);
                Status(StatusCode.Compromised, "Credentials invalid");
                return;
            }
            // Compared with the saved pairing (read from the file if not yet loaded), in canonical
            // form: SIMPL+ re-sends a wired Credentials$ right after Start, before anything is loaded.
            var current = CurrentCredentials(out _);
            if (current != null && creds.Format() == current.Format())
            {
                Log("credentials unchanged: ignored");
                return;
            }
            Save(creds);
            _attempt = 0;
            if (!_running) return;
            if (_startupConnectPending && !_pairing)
            {
                Log("credentials: the start-up connect will use them");
                return;
            }
            ConnectNow();
        }

        // ------------------------------------------------------------ outputs

        /// <summary>Logging never fails the caller.</summary>
        private void Log(string message)
        {
            try { _log.Debug(message); }
            catch (Exception) { /* nowhere left to report it */ }
        }

        /// <summary>An unexpected exception, for the error log (rate-limited by the module); never fails the caller.</summary>
        private void LogError(string what, Exception e)
        {
            try { _log.Error(what + " failed: " + ErrorText.Describe(e)); }
            catch (Exception) { /* nowhere left to report it */ }
        }

        /// <summary>
        /// Calls the view; an exception there is logged and the caller carries on, so a failing
        /// output can never cut a state change (or the timer that follows it) short.
        /// </summary>
        private void ToView(string what, Action<IControllerView> call)
        {
            try
            {
                call(_view);
            }
            catch (Exception e)
            {
                Log("view " + what + " failed: " + e.GetType().Name + ": " + e.Message);
                LogError("view " + what, e);
            }
        }

        private void Status(StatusCode code, string text)
        {
            ToView("Status", v => v.Status(code, text));
            if (code != StatusCode.Ok) ShowConnected(false);
            Log("status: " + text);
        }

        private void ShowConnected(bool on)
        {
            if (_connectedShown == on) return;
            _connectedShown = on;
            ToView("Connected", v => v.Connected(on));
        }

        private void ShowPinNeeded(bool on)
        {
            if (_pinNeededShown == on) return;
            _pinNeededShown = on;
            ToView("PinNeeded", v => v.PinNeeded(on));
        }

        private void ShowCredentials(string text)
        {
            _credentialsText = text;
            ToView("Credentials", v => v.Credentials(text));
        }

        // ------------------------------------------------------------ scheduling

        private void Post(string what, Action action) => _scheduler.Post(() => Guard(what, action));

        /// <summary>Runs a callback; an exception becomes a logged failure instead of escaping.</summary>
        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                LogError(what, e);
                try
                {
                    OnUnexpected(what, e);
                }
                catch (Exception inner)
                {
                    Log(what + " failed: " + inner.Message);
                    LogError(what + " recovery", inner);
                }
            }
        }

        private void OnUnexpected(string what, Exception e)
        {
            Log(what + " failed: " + e.GetType().Name + ": " + e.Message);
            if (_state == State.Pairing) PairFail("Pairing failed: " + e.Message);
            else if (_state == State.PairingAirPlay) StepTwoFailed(what + " failed: " + e.Message);
            else if (_state != State.Idle)
            {
                EndPairing(); // e.g. during pairing's discovery: drop back to a normal reconnect
                Fail(what + " failed: " + e.Message, true);
            }
        }

        /// <summary>A timer that does nothing once the connection it belongs to has been reset.</summary>
        private ICancelable After(TimeSpan delay, string what, Action action)
        {
            int g = _generation;
            return _scheduler.After(delay, () =>
            {
                if (g == _generation) Guard(what, action);
            });
        }

        /// <summary>Slow work off the scheduler thread; the result is dropped if the connection was reset meanwhile.</summary>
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

        // ------------------------------------------------------------ credentials

        /// <summary>
        /// The file name stem: IP first, since with an IP set the device name only shows what the
        /// Apple TV reports and changing it must not move the saved credentials. Each UTF-8 byte
        /// outside [A-Za-z0-9_-] becomes "_" (as Lua's gsub does).
        /// </summary>
        private string StorageKey()
        {
            string k = _ipAddress != "" ? _ipAddress : _deviceName;
            if (k == "") k = "default";
            var sb = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(k))
            {
                char c = (char)b;
                bool keep = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                sb.Append(keep ? c : '_');
            }
            return sb.ToString();
        }

        private string CredentialsFile() => StorageKey() + ".txt";

        private string ReadFile(string name)
        {
            try
            {
                return _files.Read(name);
            }
            catch (Exception e)
            {
                Log("file read failed (" + name + "): " + e.Message);
                return null;
            }
        }

        /// <summary>Shows and stores the credentials; null forgets them. A file failure is logged and the run goes on.</summary>
        private void Save(Credentials creds)
        {
            string s = creds != null ? creds.Format() : "";
            ShowCredentials(s);
            string file = CredentialsFile();
            try
            {
                if (s == "") _files.Delete(file);
                else _files.Write(file, s);
                Log(s == "" ? "credentials removed (" + file + ")" : "credentials saved to " + file);
            }
            catch (Exception e)
            {
                Log("credential file write failed: " + e.Message);
            }
        }

        /// <summary>The credentials in use, else those in the file; or null and why not.</summary>
        private Credentials CurrentCredentials(out string why)
        {
            why = null;
            string s = _credentialsText;
            if (s == "")
            {
                s = ReadFile(CredentialsFile()) ?? "";
                if (s != "") ShowCredentials(s);
            }
            if (s == "")
            {
                why = "Not paired";
                return null;
            }
            try
            {
                return Credentials.Parse(s);
            }
            catch (FormatException)
            {
                why = "Credentials invalid";
                return null;
            }
        }

        // ------------------------------------------------------------ connect and retry

        /// <summary>Drops the connection: a new generation, so callbacks of the old one do nothing.</summary>
        private void Reset()
        {
            _generation++;
            _unstable = false;
            CloseSocket();
            _session = null;
            _setup = null;
            _verify = null;
            ClearFeedback();
            ShowPinNeeded(false);
            NpStop();
        }

        private void Fail(string reason, bool retry)
        {
            Log("failure: " + reason);
            if (_unstable) Log("dropped within 30 s of connecting - is another controller using the same pairing?");
            Reset();
            _state = State.Idle;
            if (retry) ScheduleRetry(reason);
        }

        private void ScheduleRetry(string reason)
        {
            _attempt++;
            int delay = Backoff[Math.Min(_attempt, Backoff.Length) - 1];
            Status(StatusCode.Fault, "Connection lost, retrying in " + delay.ToString(CultureInfo.InvariantCulture) + "s");
            Log(reason);
            After(TimeSpan.FromSeconds(delay), "reconnect", ConnectNow);
        }

        private void ConnectNow()
        {
            _startupConnectPending = false; // whatever connects first replaces the start-up connect
            EndPairing();
            Reset();
            var creds = CurrentCredentials(out string why);
            if (creds == null)
            {
                _state = State.Idle;
                Status(StatusCode.Compromised, why);
                return;
            }
            Discover(() =>
            {
                _state = State.Connecting;
                Status(StatusCode.Initializing, "Connecting…");
                Connect(() => StartVerify(creds));
            });
        }
    }
}
