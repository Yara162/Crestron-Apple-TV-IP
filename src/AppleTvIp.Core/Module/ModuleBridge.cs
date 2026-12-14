using System;
using System.Collections.Generic;
using System.Text;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Module
{
    /// <summary>Where the bridge puts the module's outputs. Called on the scheduler thread.</summary>
    public interface IJoinSink
    {
        void Digital(ushort id, bool value);
        void Analog(ushort id, ushort value);
        void Text(ushort id, string value);
    }

    /// <summary>
    /// Turns the controller's outputs into numbered joins for SIMPL+ and numbered SIMPL+ inputs into
    /// controller calls. The host calls <see cref="Started"/> when it starts the controller: for the
    /// first <see cref="StartupWindow"/> after that, App_Slot$ input is ignored, so a value wired to
    /// it at program load does not overwrite the saved assignments.
    /// </summary>
    public sealed class ModuleBridge : IControllerView
    {
        /// <summary>How long after Start the App_Slot$ inputs are ignored.</summary>
        public static readonly TimeSpan StartupWindow = TimeSpan.FromSeconds(5);

        /// <summary>The longest text SIMPL+ takes (a 255-character STRING).</summary>
        public const int MaxText = 255;

        private readonly IJoinSink _sink;
        private readonly IScheduler _scheduler;
        private readonly object _lock = new object();
        private readonly HashSet<ushort> _down = new HashSet<ushort>();
        // Slot input is ignored until Started() and then for the window; cleared by a scheduler timer.
        private volatile bool _slotsLocked = true;
        private int _startGeneration;
        private AppleTvController _controller;

        public ModuleBridge(IJoinSink sink, IScheduler scheduler)
        {
            _sink = sink;
            _scheduler = scheduler;
        }

        public AppleTvController Controller
        {
            set { lock (_lock) _controller = value; }
        }

        /// <summary>The host started the controller: the start-up window opens now.</summary>
        public void Started()
        {
            int generation = System.Threading.Interlocked.Increment(ref _startGeneration);
            _slotsLocked = true;
            // A later Started() restarts the window: the earlier timer must not unlock it.
            _scheduler.After(StartupWindow, () =>
            {
                if (generation == System.Threading.Volatile.Read(ref _startGeneration)) _slotsLocked = false;
            });
        }

        // ------------------------------------------------------------ text and numbers

        /// <summary>
        /// SIMPL strings are 8-bit and 255 long: typographic punctuation becomes ASCII, any other
        /// character above U+00FF becomes "?" (a surrogate pair is one), and longer text is cut to 252
        /// characters plus "...".
        /// </summary>
        public static string ToSimpl(string text)
        {
            string mapped = Map(text);
            if (mapped.Length > MaxText) return mapped.Substring(0, MaxText - 3) + "...";
            return mapped;
        }

        /// <summary>The <see cref="ToSimpl"/> character mapping, without the length cap.</summary>
        private static string Map(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '…': sb.Append("..."); break;
                    case '’': case '‘': sb.Append('\''); break;
                    case '“': case '”': sb.Append('"'); break;
                    case '–': case '—': sb.Append('-'); break;
                    default:
                        if (c <= 'ÿ') sb.Append(c);
                        else
                        {
                            sb.Append('?');
                            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static ushort Clamp(int value) => value < 0 ? (ushort)0 : value > 65535 ? (ushort)65535 : (ushort)value;

        private void Text(ushort id, string value) => SendText(id, ToSimpl(value));

        // Each output goes to SIMPL+ only when its value differs from the last one sent: in SIMPL every
        // write to a serial or analog output is a change event, and Now Playing redraws once a second.
        private readonly Dictionary<ushort, bool> _sentDigital = new Dictionary<ushort, bool>();
        private readonly Dictionary<ushort, ushort> _sentAnalog = new Dictionary<ushort, ushort>();
        private readonly Dictionary<ushort, string> _sentText = new Dictionary<ushort, string>();

        private void SendDigital(ushort id, bool value)
        {
            lock (_sentDigital)
            {
                if (_sentDigital.TryGetValue(id, out bool last) && last == value) return;
                _sentDigital[id] = value;
            }
            _sink.Digital(id, value);
        }

        private void SendAnalog(ushort id, ushort value)
        {
            lock (_sentAnalog)
            {
                if (_sentAnalog.TryGetValue(id, out ushort last) && last == value) return;
                _sentAnalog[id] = value;
            }
            _sink.Analog(id, value);
        }

        private void SendText(ushort id, string value)
        {
            value = value ?? "";
            lock (_sentText)
            {
                if (_sentText.TryGetValue(id, out string last) && last == value) return;
                _sentText[id] = value;
            }
            _sink.Text(id, value);
        }

        // ------------------------------------------------------------ IControllerView

        public void Status(StatusCode code, string text)
        {
            SendAnalog(Joins.StatusCode, Clamp((int)code));
            Text(Joins.Status, text);
        }

        public void Connected(bool on) => SendDigital(Joins.Connected, on);

        public void DeviceName(string name) => Text(Joins.DeviceNameOut, name);

        public void Credentials(string text) => CredentialText(Joins.CredentialsOut, text);

        public void PinNeeded(bool on) => SendDigital(Joins.PinNeeded, on);

        public void Availability(MediaFlags flags)
        {
            SendDigital(Joins.AvailPlay, (flags & MediaFlags.Play) != 0);
            SendDigital(Joins.AvailPause, (flags & MediaFlags.Pause) != 0);
            SendDigital(Joins.AvailNext, (flags & MediaFlags.Next) != 0);
            SendDigital(Joins.AvailPrevious, (flags & MediaFlags.Previous) != 0);
            SendDigital(Joins.AvailFastForward, (flags & MediaFlags.FastForward) != 0);
            SendDigital(Joins.AvailRewind, (flags & MediaFlags.Rewind) != 0);
            SendDigital(Joins.AvailVolume, (flags & MediaFlags.Volume) != 0);
            SendDigital(Joins.AvailSkipForward, (flags & MediaFlags.SkipForward) != 0);
            SendDigital(Joins.AvailSkipBack, (flags & MediaFlags.SkipBackward) != 0);
        }

        public void Keyboard(bool active, string text)
        {
            SendDigital(Joins.KeyboardActive, active);
            if (text != null) Text(Joins.KeyboardText, text);
        }

        public void AppSlot(int slot, string name)
        {
            if (slot < 1 || slot > Joins.AppSlotCount) return;
            Text((ushort)(Joins.AppNameBase + slot), name);
        }

        public void InstalledApps(IReadOnlyList<string> names)
        {
            for (int i = 1; i <= Joins.AppSlotCount; i++)
            {
                Text((ushort)(Joins.InstalledAppBase + i), names != null && i <= names.Count ? names[i - 1] : "");
            }
        }

        public void AppCount(int installed) => SendAnalog(Joins.AppCount, Clamp(installed));

        public void AirPlayCredentials(string text) => CredentialText(Joins.AirPlayCredentialsOut, text);

        /// <summary>
        /// A pairing goes out in its compact form ("atv1:" + base64, about 193 characters): the
        /// pyatv form is about 275, more than a SIMPL+ string output holds, and a pairing cut short
        /// could never be pasted back. Nothing here is ever truncated: blank if it can't be shown whole.
        /// </summary>
        private void CredentialText(ushort id, string text)
        {
            string shown = "";
            if (!string.IsNullOrEmpty(text))
            {
                // Text that is not a pairing (shown with "Credentials invalid") goes back as typed.
                try { shown = Companion.Credentials.Parse(text).FormatCompact(); }
                catch (FormatException) { shown = Map(text); }
                if (shown.Length > MaxText) shown = "";
            }
            SendText(id, shown);
        }

        public void NowPlayingConnected(bool on) => SendDigital(Joins.NpConnected, on);

        public void NowPlayingStatus(string text) => Text(Joins.NpStatus, text);

        public void NowPlaying(NowPlayingView view)
        {
            if (view == null) return;
            Text(Joins.NpApp, view.App);
            Text(Joins.NpTitle, view.Title);
            Text(Joins.NpArtist, view.Artist);
            Text(Joins.NpAlbum, view.Album);
            Text(Joins.NpGenre, view.Genre);
            Text(Joins.NpState, view.State);
            Text(Joins.NpPositionText, view.PositionText);
            Text(Joins.NpDurationText, view.DurationText);
            SendDigital(Joins.NpPlaying, view.Playing);
            SendDigital(Joins.NpShuffleOn, view.Shuffle);
            SendAnalog(Joins.NpPosition, Clamp(view.Position));
            SendAnalog(Joins.NpDuration, Clamp(view.Duration));
            SendAnalog(Joins.NpProgress, Clamp(view.Progress));
            SendAnalog(Joins.NpRepeatState, Clamp(view.RepeatState));
        }

        // ------------------------------------------------------------ inputs

        private AppleTvController Current
        {
            get { lock (_lock) return _controller; }
        }

        private static bool KeyFor(ushort id, out RemoteKey key)
        {
            switch (id)
            {
                case Joins.InKeyUp: key = RemoteKey.Up; return true;
                case Joins.InKeyDown: key = RemoteKey.Down; return true;
                case Joins.InKeyLeft: key = RemoteKey.Left; return true;
                case Joins.InKeyRight: key = RemoteKey.Right; return true;
                case Joins.InKeySelect: key = RemoteKey.Select; return true;
                case Joins.InKeyMenu: key = RemoteKey.Menu; return true;
                case Joins.InKeyHome: key = RemoteKey.Home; return true;
                case Joins.InKeyPlayPause: key = RemoteKey.PlayPause; return true;
                case Joins.InKeyVolumeUp: key = RemoteKey.VolumeUp; return true;
                case Joins.InKeyVolumeDown: key = RemoteKey.VolumeDown; return true;
                default: key = RemoteKey.Up; return false;
            }
        }

        /// <summary>
        /// A digital input. Held keys send a press on true and a release on false; the release of a key
        /// that was not pressed (SIMPL+ sets every input at program start) is not sent. The rest act on
        /// the rising edge.
        /// </summary>
        public void DigitalIn(ushort id, bool value)
        {
            bool isKey = KeyFor(id, out var key);
            bool isHeld = isKey || id == Joins.InKeyRewind || id == Joins.InKeyFastForward;
            if (isHeld)
            {
                // The controller only posts, so calling it under the lock keeps press and release in order.
                lock (_lock)
                {
                    if (_controller == null) return; // nothing is remembered, so a later release has no press to pair with
                    if (value ? !_down.Add(id) : !_down.Remove(id)) return;
                    if (isKey) _controller.Key(key, value);
                    else if (id == Joins.InKeyRewind) _controller.Rewind(value);
                    else _controller.FastForward(value);
                }
                return;
            }
            var c = Current;
            if (!value || c == null) return;
            if (id > Joins.InAppLaunchBase && id <= Joins.InAppLaunchBase + Joins.AppSlotCount)
            {
                c.LaunchApp(id - Joins.InAppLaunchBase);
                return;
            }
            switch (id)
            {
                case Joins.InPair: c.Pair(); break;
                case Joins.InUnpair: c.Unpair(); break;
                case Joins.InPrevious: c.Previous(); break;
                case Joins.InNext: c.Next(); break;
                case Joins.InSkipBack: c.SkipBack(); break;
                case Joins.InSkipForward: c.SkipForward(); break;
                case Joins.InKeyboardBackspace: c.KeyboardBackspace(); break;
                case Joins.InKeyboardClear: c.KeyboardClear(); break;
                case Joins.InRefreshApps: c.RefreshApps(); break;
                case Joins.InNpPlayPause: c.NpPlayPause(); break;
                case Joins.InNpPrevious: c.NpPrevious(); break;
                case Joins.InNpNext: c.NpNext(); break;
                case Joins.InNpRepeat: c.NpRepeat(); break;
                case Joins.InNpShuffle: c.NpShuffle(); break;
            }
        }

        public void AnalogIn(ushort id, ushort value)
        {
            var c = Current;
            if (c == null) return;
            switch (id)
            {
                case Joins.InNpSeek: c.NpSeek(value); break;
                case Joins.InNpSeekProgress: c.NpSeekProgress(value); break;
            }
        }

        public void TextIn(ushort id, string value)
        {
            var c = Current;
            if (c == null) return;
            value = value ?? "";
            bool blank = value.Trim().Length == 0;
            if (id > Joins.InAppSlotBase && id <= Joins.InAppSlotBase + Joins.AppSlotCount)
            {
                if (blank || _slotsLocked) return;
                c.AssignAppSlot(id - Joins.InAppSlotBase, value);
                return;
            }
            switch (id)
            {
                case Joins.InPin: if (!blank) c.SubmitPin(value); break;
                case Joins.InCredentials: if (!blank) c.SetCredentials(value); break;
                case Joins.InAirPlayCredentials: if (!blank) c.SetAirPlayCredentials(value); break;
                case Joins.InKeyboardSet: c.KeyboardSet(value); break;
                case Joins.InKeyboardAppend: if (value.Length != 0) c.KeyboardAppend(value); break;
            }
        }
    }
}
