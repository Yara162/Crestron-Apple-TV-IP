using System;
using System.Globalization;
using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Controller
{
    // Now Playing (ControllerOptions.NowPlaying): AirPlay pairing as step 2 of 2, the AirPlay
    // session beside Companion with its own backoff, the Now Playing outputs, the 1 s position
    // timer and the Now Playing inputs. Ported from src/plugin/nowplaying.lua and the Now Playing
    // parts of src/plugin/controller.lua (pair_airplay, the PIN handler, reset, session_ready, Unpair).
    public sealed partial class AppleTvController
    {
        private const string PairToEnable = "Pair to enable Now Playing";
        private static readonly TimeSpan PositionInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan NpStableAfter = TimeSpan.FromSeconds(30);
        private static readonly string[] PlayStateText = { "Playing", "Paused", "Stopped", "Loading", "Seeking" };
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly bool _nowPlaying;
        private readonly int _airPlayPort;
        private readonly Func<double> _unixNow;

        /// <summary>Makes the AirPlay session (a test replaces it with a double).</summary>
        internal Func<AirPlayOptions, IAirPlayEvents, IAirPlaySession> AirPlaySessionFactory;

        private IAirPlaySession _np;
        private AirPlayHandler _npHandler;
        private bool _npStarted;   // between NpStart (Companion ready) and NpStop
        private int _npRun;        // bumped by NpStart and NpStop: retry and stable timers of an earlier run do nothing
        private int _npAttempt;
        private NowPlaying _npCurrent;
        private NowPlaying _npHeld;  // the anchor held over a pause that re-sent the old one (see HoldPosition), or null
        private NowPlayingView _npShown;
        private ICancelable _npTick;
        private int _npTickId;
        private string _airPlayText = "";
        private string _npPairError; // "Pairing failed: …" from step 2: the Now Playing status until AirPlay is next ready
        private string _npStatusShown;
        private bool? _npConnectedShown;

        // ------------------------------------------------------------ inputs

        /// <summary>MRP Toggle (play/pause) over AirPlay.</summary>
        public void NpPlayPause() => NpPost("NpPlayPause", () => NpSend("play/pause", Mrp.Command(Mrp.Cmd.Toggle)));

        public void NpNext() => NpPost("NpNext", () => NpSend("next", Mrp.Command(Mrp.Cmd.Next)));

        public void NpPrevious() => NpPost("NpPrevious", () => NpSend("previous", Mrp.Command(Mrp.Cmd.Previous)));

        /// <summary>Steps repeat Off → All → One → Off, as the iPhone's Now Playing screen does.</summary>
        public void NpRepeat() => NpPost("NpRepeat", () =>
            NpSend("repeat", Mrp.SetRepeat(NextRepeat(_npCurrent?.RepeatMode ?? Mrp.Repeat.Off))));

        /// <summary>Shuffle Off → Songs; any other mode → Off.</summary>
        public void NpShuffle() => NpPost("NpShuffle", () =>
        {
            int mode = _npCurrent?.ShuffleMode ?? Mrp.Shuffle.Off;
            NpSend("shuffle", Mrp.SetShuffle(mode == Mrp.Shuffle.Off ? Mrp.Shuffle.Songs : Mrp.Shuffle.Off));
        });

        /// <summary>Seeks to a position in seconds (kept within the track).</summary>
        public void NpSeek(double seconds) => NpPost("NpSeek", () => DoNpSeek(duration => seconds));

        /// <summary>Seeks to a point on the 0–65535 scale of <see cref="NowPlayingView.Progress"/>.</summary>
        public void NpSeekProgress(int progress) => NpPost("NpSeekProgress", () =>
            DoNpSeek(duration => Math.Max(0, Math.Min(65535, progress)) / 65535.0 * duration));

        /// <summary>A pasted pyatv AirPlay credential string: saved and used (Now Playing on only).</summary>
        public void SetAirPlayCredentials(string text) => NpPost("AirPlayCredentials", () => DoSetAirPlayCredentials(text));

        private void DoNpSeek(Func<double, double> toSeconds)
        {
            var n = _npCurrent;
            if (n == null || !n.Duration.HasValue || !(n.Duration.Value > 0))
            {
                Log("seek ignored: nothing with a duration is playing");
                ShowNowPlayingAgain();
                return;
            }
            if (!n.CanSeek)
            {
                Log("seek ignored: " + (n.App ?? "this app") + " does not allow seeking");
                ShowNowPlayingAgain();
                return;
            }
            double duration = n.Duration.Value;
            double seconds = toSeconds(duration);
            if (double.IsNaN(seconds))
            {
                Log("seek ignored: not a number");
                ShowNowPlayingAgain();
                return;
            }
            seconds = Math.Max(0, Math.Min(duration, seconds));
            Log(string.Format(CultureInfo.InvariantCulture, "seek to {0:0.0} s", seconds));
            NpSend("seek", Mrp.Seek(seconds));
        }

        private void DoSetAirPlayCredentials(string text)
        {
            if (!_nowPlaying)
            {
                Log("AirPlay credentials ignored: Now Playing is off");
                return;
            }
            text = text ?? "";
            if (text == "") return;
            _npPairError = null; // the program supplies AirPlay credentials instead
            Credentials creds;
            try
            {
                creds = Credentials.Parse(text);
            }
            catch (FormatException e)
            {
                Log("AirPlay credentials: " + e.Message);
                ShowAirPlayCredentials(text);
                NpStatus("AirPlay credentials invalid");
                return;
            }
            // Compared with the saved pairing (read from the file if not yet loaded) in canonical form,
            // so a wired AirPlay_Credentials$ re-sent at every start is not saved again.
            var current = LoadAirPlay(out _);
            if (current != null && creds.Format() == current.Format())
            {
                Log("AirPlay credentials unchanged: ignored");
                return;
            }
            SaveAirPlay(creds);
            if (_state == State.Ready) NpStart();
            else NpStatus(NpIdleText());
        }

        private static int NextRepeat(int mode)
        {
            switch (mode)
            {
                case Mrp.Repeat.Off: return Mrp.Repeat.All;
                case Mrp.Repeat.All: return Mrp.Repeat.One;
                default: return Mrp.Repeat.Off;
            }
        }

        private void NpSend(string label, byte[] protobuf)
        {
            var session = _np;
            if (session == null || session.State != AirPlayState.Ready)
            {
                Log(label + " ignored: Now Playing not connected");
                return;
            }
            if (!session.Send(protobuf)) Log(label + " not sent");
        }

        // ------------------------------------------------------------ scheduling

        private void NpPost(string what, Action action) => _scheduler.Post(() => NpGuard(what, action));

        /// <summary>
        /// Runs a Now Playing callback. An exception is logged and, while Now Playing runs, drops
        /// the AirPlay session and retries it with backoff; it never touches the Companion connection.
        /// </summary>
        private void NpGuard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                LogError("Now Playing: " + what, e);
                try
                {
                    Log("Now Playing: " + what + " failed: " + e.GetType().Name + ": " + e.Message);
                    if (_npStarted) NpLost(what + " failed: " + e.Message);
                }
                catch (Exception inner)
                {
                    Log("Now Playing: " + what + " failed: " + inner.Message);
                    LogError("Now Playing: " + what + " recovery", inner);
                }
            }
        }

        /// <summary>Receives one AirPlay session's events; those of a replaced or closed session are ignored.</summary>
        private sealed class AirPlayHandler : IAirPlayEvents
        {
            private readonly AppleTvController _owner;

            public AirPlayHandler(AppleTvController owner) { _owner = owner; }

            /// <summary>Pairing events drive the controller's state (Guard); the session's own go through NpGuard.</summary>
            private void On(string what, Action action)
            {
                Action current = () =>
                {
                    if (_owner._npHandler == this) action();
                };
                if (_owner._state == State.PairingAirPlay) _owner.Guard(what, current);
                else _owner.NpGuard(what, current);
            }

            public void OnPin() => On("AirPlay PIN", _owner.OnAirPlayPin);

            public void OnPaired(Credentials creds) => On("AirPlay paired", () => _owner.OnAirPlayPaired(creds));

            public void OnReady() => On("AirPlay ready", _owner.OnAirPlayReady);

            public void OnNowPlaying(NowPlaying np) => On("Now Playing", () => _owner.NpShow(np));

            public void OnClosed(string reason, bool retry) => On("AirPlay closed", () => _owner.OnAirPlayClosed(reason, retry));
        }

        private IAirPlaySession OpenAirPlay()
        {
            CloseAirPlay();
            var handler = new AirPlayHandler(this);
            _npHandler = handler;
            var options = new AirPlayOptions { Ip = _found?.Ip, Port = _airPlayPort, Name = PairSetup.DisplayName };
            _np = AirPlaySessionFactory(options, handler);
            return _np;
        }

        private void CloseAirPlay()
        {
            _npHandler = null;
            var old = _np;
            _np = null;
            if (old == null) return;
            try { old.Close(); }
            catch (Exception e) { Log("AirPlay close failed: " + e.Message); }
        }

        // ------------------------------------------------------------ step 2 of 2: AirPlay pairing

        /// <summary>Step 1's credentials are saved: pair AirPlay on the same Apple TV (PIN 2 of 2).</summary>
        private void PairAirPlay()
        {
            Reset(); // closes the Companion pairing socket (and any AirPlay session)
            _state = State.PairingAirPlay;
            _pinReady = false; // PIN 1 is not PIN 2
            _pin = "";
            _npPairError = null;
            Status(StatusCode.Initializing, "Pairing… starting step 2 of 2");
            var session = OpenAirPlay();
            StepTwoTimeout(PairingStepTimeout, PairStep.M1);
            session.Pair();
        }

        /// <summary>Gives up on step 2 if it is still at <paramref name="step"/> after <paramref name="delay"/>.</summary>
        private void StepTwoTimeout(TimeSpan delay, PairStep step)
        {
            _pairStep = step;
            After(delay, "pairing timeout", () =>
            {
                if (_state == State.PairingAirPlay && _pairStep == step) StepTwoFailed("timed out");
            });
        }

        private void OnAirPlayPin()
        {
            if (_state != State.PairingAirPlay) return;
            Status(StatusCode.Initializing, "Pairing… enter PIN 2 of 2 shown on the TV");
            ShowPinNeeded(true);
            StepTwoTimeout(PinTimeout, PairStep.Pin);
            if (_pinReady) SubmitAirPlayPin(); // typed before the TV showed it
        }

        /// <summary>Sends the held PIN once the Apple TV shows PIN 2.</summary>
        private void SubmitAirPlayPin()
        {
            if (_pairStep != PairStep.Pin || _np == null) return;
            string pin = ParsePin(_pin);
            if (pin == null)
            {
                Log("PIN ignored: enter the 4 digits shown on the TV");
                return;
            }
            _pin = "";
            if (!_np.Pin(pin))
            {
                Log("PIN ignored: the Apple TV is not asking for one");
                return;
            }
            // From here AirPlay's own request timeout (10 s per request) ends a silent Apple TV.
            _pairStep = PairStep.Working;
            ShowPinNeeded(false);
            Status(StatusCode.Initializing, "Pairing… working, step 2 of 2 (about 5 s)");
        }

        private void OnAirPlayPaired(Credentials creds)
        {
            if (_state != State.PairingAirPlay) return;
            SaveAirPlay(creds);
            Log("Now Playing: paired");
            _npPairError = null;
            _state = State.Idle;
            ConnectNow(); // ends the pairing; the remote connects, then AirPlay
        }

        /// <summary>
        /// Step 2 failed (any AirPlay close while pairing, whatever its retry flag, an exception, or
        /// a step 2 timeout): step 1's credentials stay and the remote connects now; Now Playing
        /// reads "Pairing failed: …" until an AirPlay session is next ready (see <see cref="NpStatus"/>).
        /// Old AirPlay credentials are kept: they may still work.
        /// </summary>
        private void StepTwoFailed(string reason)
        {
            Log("Now Playing pairing failed: " + reason);
            CloseAirPlay();
            _npPairError = "Pairing failed: " + reason;
            NpStatus(_npPairError);
            _state = State.Idle;
            ConnectNow();
        }

        // ------------------------------------------------------------ the AirPlay session

        /// <summary>The remote is Connected: start AirPlay (Lua np:start).</summary>
        private void NpStart()
        {
            if (!_nowPlaying) return;
            _npRun++;
            _npStarted = true;
            _npAttempt = 0;
            NpConnect();
        }

        /// <summary>The remote dropped, reconnects or pairs: close AirPlay and clear the outputs (Lua np:stop).</summary>
        private void NpStop()
        {
            if (!_nowPlaying) return;
            _npRun++;
            _npStarted = false;
            CloseAirPlay();
            ShowNpConnected(false);
            NpClear();
            NpStatus(NpIdleText());
        }

        private void NpConnect()
        {
            CloseAirPlay();
            var creds = LoadAirPlay(out string why);
            if (creds == null)
            {
                NpStatus(why);
                return;
            }
            if (_found == null)
            {
                NpStatus("Waiting for the Apple TV");
                return;
            }
            NpStatus("Connecting…");
            OpenAirPlay().Connect(creds);
        }

        private void OnAirPlayReady()
        {
            if (_state == State.PairingAirPlay) return;
            _npPairError = null;
            ShowNpConnected(true);
            NpStatus("Connected");
            // Only a session that stays up for 30 s resets the backoff.
            var session = _np;
            int run = _npRun;
            _scheduler.After(NpStableAfter, () => NpGuard("AirPlay stable", () =>
            {
                if (run == _npRun && _np == session && session.State == AirPlayState.Ready) _npAttempt = 0;
            }));
        }

        private void OnAirPlayClosed(string reason, bool retry)
        {
            if (_state == State.PairingAirPlay)
            {
                StepTwoFailed(reason);
                return;
            }
            if (retry)
            {
                NpLost(reason);
                return;
            }
            CloseAirPlay();
            ShowNpConnected(false);
            NpClear();
            NpStatus(reason.StartsWith("Pair required", StringComparison.Ordinal) ? "Pair required" : reason);
        }

        /// <summary>The AirPlay session failed or dropped: clear and retry with backoff (2, 4, 8, 30 s).</summary>
        private void NpLost(string reason)
        {
            CloseAirPlay();
            ShowNpConnected(false);
            NpClear();
            _npAttempt++;
            int delay = Backoff[Math.Min(_npAttempt, Backoff.Length) - 1];
            NpStatus("Lost, retrying in " + delay.ToString(CultureInfo.InvariantCulture) + "s");
            Log("Now Playing: " + reason);
            int run = _npRun;
            _scheduler.After(TimeSpan.FromSeconds(delay), () => NpGuard("AirPlay reconnect", () =>
            {
                if (run == _npRun) NpConnect();
            }));
        }

        /// <summary>The status while AirPlay waits for the remote: or why it cannot start.</summary>
        private string NpIdleText() => LoadAirPlay(out _) != null ? "Waiting for the remote connection" : PairToEnable;

        // ------------------------------------------------------------ AirPlay credentials

        private string AirPlayFile() => StorageKey() + "-airplay.txt";

        private void SaveAirPlay(Credentials creds)
        {
            string s = creds != null ? creds.Format() : "";
            ShowAirPlayCredentials(s);
            string file = AirPlayFile();
            try
            {
                if (s == "") _files.Delete(file);
                else _files.Write(file, s);
                Log(s == "" ? "AirPlay credentials removed (" + file + ")" : "AirPlay credentials saved to " + file);
            }
            catch (Exception e)
            {
                Log("AirPlay credential file write failed: " + e.Message);
            }
        }

        /// <summary>The AirPlay credentials in use, else those in the file; or null and why not.</summary>
        private Credentials LoadAirPlay(out string why)
        {
            why = null;
            string s = _airPlayText;
            if (s == "")
            {
                s = ReadFile(AirPlayFile()) ?? "";
                if (s != "") ShowAirPlayCredentials(s);
            }
            if (s == "")
            {
                why = PairToEnable;
                return null;
            }
            try
            {
                return Credentials.Parse(s);
            }
            catch (FormatException)
            {
                why = "AirPlay credentials invalid";
                return null;
            }
        }

        /// <summary>Unpair: forget the AirPlay credentials too (Lua np:unpair).</summary>
        private void NpUnpair()
        {
            if (!_nowPlaying) return;
            _npPairError = null;
            SaveAirPlay(null);
            NpStatus(PairToEnable);
        }

        // ------------------------------------------------------------ outputs

        /// <summary>The Now Playing outputs as they are before anything connects.</summary>
        private void NpShowInitial()
        {
            if (!_nowPlaying) return;
            ShowNpConnected(false);
            NpClear();
            NpStatus(NpIdleText());
        }

        private void ShowAirPlayCredentials(string text)
        {
            _airPlayText = text;
            ToView("AirPlayCredentials", v => v.AirPlayCredentials(text));
        }

        private void ShowNpConnected(bool on)
        {
            if (_npConnectedShown == on) return;
            _npConnectedShown = on;
            ToView("NowPlayingConnected", v => v.NowPlayingConnected(on));
        }

        /// <summary>
        /// Shows a Now Playing status; while a step 2 failure is pending (<see cref="_npPairError"/>)
        /// that text is shown instead, so it stays readable until AirPlay is next ready.
        /// </summary>
        private void NpStatus(string text)
        {
            text = _npPairError ?? text;
            if (_npStatusShown == text) return;
            _npStatusShown = text;
            ToView("NowPlayingStatus", v => v.NowPlayingStatus(text));
            Log("Now Playing status: " + text);
        }

        private void NpShow(NowPlaying n)
        {
            if (n == null) return;
            HoldPosition(_npCurrent, n);
            _npCurrent = n;
            ShowNowPlaying();
            UpdateTick();
        }

        /// <summary>
        /// The Apple TV may pause re-sending the elapsed time and timestamp it played from, which
        /// would show that anchor instead of where playback stopped (seen on hardware). When playing
        /// stops and the item and that pair are unchanged, the position reached is held (capped to the
        /// duration) as a new anchor; while the pair stays the same the held anchor is used and moved
        /// on at each update, so a resume without a new anchor continues from the frozen point. A
        /// different pair (a seek, another track, a fresh elapsed) drops it.
        /// </summary>
        private void HoldPosition(NowPlaying previous, NowPlaying n)
        {
            bool same = previous != null && previous.Elapsed == n.Elapsed && previous.Timestamp == n.Timestamp
                && previous.Bundle == n.Bundle && previous.Title == n.Title && previous.Duration == n.Duration;
            bool stopped = previous != null && previous.State == Mrp.State.Playing && n.State != Mrp.State.Playing;
            if (!same || (_npHeld == null && !stopped))
            {
                _npHeld = null;
                return;
            }
            double now = _unixNow();
            double? position = Position(previous, now);
            if (!position.HasValue)
            {
                _npHeld = null;
                return;
            }
            double reached = position.Value;
            if (n.Duration.HasValue && n.Duration.Value > 0 && reached > n.Duration.Value) reached = n.Duration.Value;
            _npHeld = new NowPlaying { Elapsed = reached, Timestamp = now - Mrp.CocoaEpoch };
        }

        /// <summary>The position of <paramref name="n"/> (the current model) at <paramref name="nowUnix"/>, from the held anchor if any.</summary>
        private double? Position(NowPlaying n, double nowUnix)
        {
            var held = _npHeld;
            if (held == null) return Mrp.Position(n, nowUnix);
            return Mrp.Position(new NowPlaying { State = n.State, Rate = n.Rate, Elapsed = held.Elapsed, Timestamp = held.Timestamp }, nowUnix);
        }

        private void NpClear()
        {
            _npCurrent = null;
            _npHeld = null;
            CancelTick();
            ShowNowPlaying();
        }

        /// <summary>Shows the fields, unless they are what is already shown.</summary>
        private void ShowNowPlaying()
        {
            var view = BuildView(_npCurrent);
            if (view.SameAs(_npShown)) return;
            _npShown = view;
            ToView("NowPlaying", v => v.NowPlaying(view));
        }

        /// <summary>Shows the fields even if unchanged: a panel slider moved by an ignored seek goes back (Lua show_position).</summary>
        private void ShowNowPlayingAgain()
        {
            if (!_nowPlaying) return;
            _npShown = null;
            ShowNowPlaying();
        }

        /// <summary>The 1 s position timer runs while something is playing.</summary>
        private void UpdateTick()
        {
            if (_npCurrent == null || _npCurrent.State != Mrp.State.Playing)
            {
                CancelTick();
                return;
            }
            if (_npTick != null) return;
            int id = ++_npTickId;
            _npTick = _scheduler.After(PositionInterval, () => NpGuard("position", () =>
            {
                if (id != _npTickId) return;
                _npTick = null;
                ShowNowPlaying();
                UpdateTick();
            }));
        }

        private void CancelTick()
        {
            _npTickId++;
            var tick = _npTick;
            _npTick = null;
            tick?.Cancel();
        }

        private NowPlayingView BuildView(NowPlaying n)
        {
            var v = new NowPlayingView();
            if (n == null) return v;
            v.App = n.App ?? n.Bundle ?? "";
            v.Title = n.Title ?? "";
            v.Artist = n.Artist ?? n.Series ?? "";
            v.Album = n.Album ?? "";
            v.Genre = n.Genre ?? "";
            v.State = n.State.HasValue && n.State.Value >= 1 && n.State.Value <= PlayStateText.Length
                ? PlayStateText[n.State.Value - 1]
                : (n.App != null ? "Idle" : "");
            v.Playing = n.State == Mrp.State.Playing;

            double? duration = n.Duration;
            double? position = Position(n, _unixNow());
            if (position.HasValue && duration.HasValue && duration.Value > 0 && position.Value > duration.Value) position = duration;
            v.DurationText = Clock(duration);
            v.Duration = WholeSeconds(duration);
            v.PositionText = Clock(position);
            v.Position = WholeSeconds(position);
            v.Progress = position.HasValue && duration.HasValue && duration.Value > 0 && position.Value > 0
                ? (int)Math.Floor(Math.Min(1.0, position.Value / duration.Value) * 65535 + 0.5)
                : 0;

            switch (n.RepeatMode)
            {
                case Mrp.Repeat.One: v.RepeatState = 1; break;
                case Mrp.Repeat.All: v.RepeatState = 2; break;
                default: v.RepeatState = 0; break;
            }
            v.Shuffle = n.ShuffleMode == Mrp.Shuffle.Albums || n.ShuffleMode == Mrp.Shuffle.Songs;
            v.CanSeek = n.CanSeek;
            return v;
        }

        /// <summary>Seconds as m:ss, or h:mm:ss from an hour, rounded to the nearest second; "" when unknown.</summary>
        internal static string Clock(double? seconds)
        {
            if (!seconds.HasValue || double.IsNaN(seconds.Value) || seconds.Value < 0 || seconds.Value > int.MaxValue) return "";
            long s = (long)Math.Floor(seconds.Value + 0.5);
            if (s >= 3600)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", s / 3600, s % 3600 / 60, s % 60);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", s / 60, s % 60);
        }

        private static int WholeSeconds(double? seconds)
        {
            if (!seconds.HasValue || double.IsNaN(seconds.Value) || seconds.Value <= 0) return 0;
            if (seconds.Value >= int.MaxValue) return int.MaxValue;
            return (int)Math.Floor(seconds.Value + 0.5);
        }

        private static double SystemUnixNow() => (DateTime.UtcNow - UnixEpoch).TotalSeconds;
    }
}
