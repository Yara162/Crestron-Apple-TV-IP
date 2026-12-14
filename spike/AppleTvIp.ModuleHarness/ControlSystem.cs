using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using AppleTvIp.Core.Module;
using AppleTvIp.Simpl;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;

namespace AppleTvIp.ModuleHarness
{
    /// <summary>
    /// Drives one AppleTvModule from the console, the way the SIMPL+ wrapper does, and prints every
    /// output change as "atv: D Connected = 1". Credentials outputs print their length only.
    ///   atv start &lt;ip&gt; [nowplaying 0|1] [debug 0|1]   (once per program run)
    ///   atv press &lt;input&gt; | atv hold &lt;input&gt; | atv release &lt;input&gt;
    ///   atv set &lt;analog input&gt; &lt;0-65535&gt; | atv text &lt;string input&gt; [text]
    ///   atv show [all]    atv inputs
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        private enum Kind { D, A, S }

        private static readonly Dictionary<string, ushort> DigitalIn = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            { "pair", Joins.InPair }, { "unpair", Joins.InUnpair },
            { "up", Joins.InKeyUp }, { "down", Joins.InKeyDown }, { "left", Joins.InKeyLeft }, { "right", Joins.InKeyRight },
            { "select", Joins.InKeySelect }, { "menu", Joins.InKeyMenu }, { "home", Joins.InKeyHome },
            { "playpause", Joins.InKeyPlayPause }, { "volup", Joins.InKeyVolumeUp }, { "voldown", Joins.InKeyVolumeDown },
            { "rewind", Joins.InKeyRewind }, { "ff", Joins.InKeyFastForward },
            { "previous", Joins.InPrevious }, { "next", Joins.InNext }, { "skipback", Joins.InSkipBack }, { "skipfwd", Joins.InSkipForward },
            { "backspace", Joins.InKeyboardBackspace }, { "clear", Joins.InKeyboardClear }, { "refreshapps", Joins.InRefreshApps },
            { "npplaypause", Joins.InNpPlayPause }, { "npprevious", Joins.InNpPrevious }, { "npnext", Joins.InNpNext },
            { "nprepeat", Joins.InNpRepeat }, { "npshuffle", Joins.InNpShuffle },
        };

        private static readonly Dictionary<string, ushort> AnalogIn = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            { "npseek", Joins.InNpSeek }, { "npseekprogress", Joins.InNpSeekProgress },
        };

        private static readonly Dictionary<string, ushort> TextIn = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            { "pin", Joins.InPin }, { "credentials", Joins.InCredentials }, { "airplaycredentials", Joins.InAirPlayCredentials },
            { "kbset", Joins.InKeyboardSet }, { "kbappend", Joins.InKeyboardAppend },
        };

        private static readonly Dictionary<ushort, string> DigitalOut = new Dictionary<ushort, string>
        {
            { Joins.Connected, "Connected" }, { Joins.PinNeeded, "PIN_Needed" },
            { Joins.AvailPlay, "Avail_Play" }, { Joins.AvailPause, "Avail_Pause" }, { Joins.AvailNext, "Avail_Next" },
            { Joins.AvailPrevious, "Avail_Previous" }, { Joins.AvailFastForward, "Avail_FF" }, { Joins.AvailRewind, "Avail_Rewind" },
            { Joins.AvailVolume, "Avail_Volume" }, { Joins.AvailSkipForward, "Avail_SkipFwd" }, { Joins.AvailSkipBack, "Avail_SkipBack" },
            { Joins.KeyboardActive, "Keyboard_Active" }, { Joins.NpConnected, "NP_Connected" }, { Joins.NpPlaying, "NP_Playing" },
            { Joins.NpShuffleOn, "NP_Shuffle_On" },
        };

        private static readonly Dictionary<ushort, string> AnalogOut = new Dictionary<ushort, string>
        {
            { Joins.StatusCode, "Status_Code" }, { Joins.AppCount, "App_Count" }, { Joins.NpPosition, "NP_Position" },
            { Joins.NpDuration, "NP_Duration" }, { Joins.NpProgress, "NP_Progress" }, { Joins.NpRepeatState, "NP_Repeat_State" },
        };

        private static readonly Dictionary<ushort, string> TextOut = new Dictionary<ushort, string>
        {
            { Joins.Status, "Status$" }, { Joins.CredentialsOut, "Credentials_Out$" }, { Joins.AirPlayCredentialsOut, "AirPlay_Credentials_Out$" },
            { Joins.DeviceNameOut, "Device_Name$" }, { Joins.KeyboardText, "Keyboard_Text$" }, { Joins.NpStatus, "NP_Status$" },
            { Joins.NpApp, "NP_App$" }, { Joins.NpTitle, "NP_Title$" }, { Joins.NpArtist, "NP_Artist$" }, { Joins.NpAlbum, "NP_Album$" },
            { Joins.NpGenre, "NP_Genre$" }, { Joins.NpState, "NP_State$" }, { Joins.NpPositionText, "NP_Position_Text$" },
            { Joins.NpDurationText, "NP_Duration_Text$" },
        };

        private readonly object _gate = new object();
        private readonly SortedDictionary<string, string> _values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        private AppleTvModule _module;

        public ControlSystem() : base() { }

        public override void InitializeSystem()
        {
            CrestronConsole.AddNewConsoleCommand(Command, "atv", "Apple TV IP module test: atv help",
                ConsoleAccessLevelEnum.AccessOperator);
        }

        private static void Print(string line) => CrestronConsole.PrintLine("atv: " + line);

        private void Command(string args)
        {
            try
            {
                string[] parts = (args ?? "").Trim().Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
                string verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "help";
                string name = parts.Length > 1 ? parts[1] : "";
                string rest = parts.Length > 2 ? parts[2] : "";
                switch (verb)
                {
                    case "start": Start(name, rest); break;
                    case "press": Digital(name, true); Thread.Sleep(150); Digital(name, false); break;
                    case "hold": Digital(name, true); break;
                    case "release": Digital(name, false); break;
                    case "set": Analog(name, rest); break;
                    case "text": Text(name, rest); break;
                    case "show": Show(name.Equals("all", StringComparison.OrdinalIgnoreCase)); break;
                    case "inputs":
                        Print("digital: " + string.Join(" ", DigitalIn.Keys) + " launch1..launch50");
                        Print("analog: " + string.Join(" ", AnalogIn.Keys));
                        Print("text: " + string.Join(" ", TextIn.Keys) + " slot1..slot50");
                        break;
                    default:
                        Print("atv start <ip> [nowplaying 0|1] [debug 0|1] | press/hold/release <input> | set <input> <n> | text <input> [text] | show [all] | inputs");
                        break;
                }
            }
            catch (Exception e)
            {
                Print("command failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private void Start(string ip, string rest)
        {
            if (_module != null) { Print("already started; restart the program to start again"); return; }
            string[] flags = rest.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            ushort nowPlaying = (ushort)(flags.Length > 0 && flags[0] == "0" ? 0 : 1);
            ushort debug = (ushort)(flags.Length > 1 && flags[1] == "0" ? 0 : 1);
            var module = new AppleTvModule
            {
                OnDigital = (id, v) => Changed(Kind.D, id, v.ToString()),
                OnAnalog = (id, v) => Changed(Kind.A, id, v.ToString()),
                OnText = (id, v) => Changed(Kind.S, id, v == null ? "" : v.ToString()),
            };
            _module = module;
            Print("start ip=" + ip + " nowplaying=" + nowPlaying + " debug=" + debug);
            module.Initialize(ip, "", nowPlaying, debug);
            Print("Initialize returned");
        }

        private void Digital(string name, bool value)
        {
            if (!Started()) return;
            ushort id;
            if (!DigitalIn.TryGetValue(name, out id) && !Indexed(name, "launch", Joins.InAppLaunchBase, out id))
            {
                Print("no digital input " + name); return;
            }
            _module.Digital(id, (ushort)(value ? 1 : 0));
        }

        private void Analog(string name, string value)
        {
            if (!Started()) return;
            ushort id, v;
            if (!AnalogIn.TryGetValue(name, out id)) { Print("no analog input " + name); return; }
            if (!ushort.TryParse(value.Trim(), out v)) { Print("value must be 0-65535"); return; }
            _module.Analog(id, v);
        }

        private void Text(string name, string value)
        {
            if (!Started()) return;
            ushort id;
            if (!TextIn.TryGetValue(name, out id) && !Indexed(name, "slot", Joins.InAppSlotBase, out id))
            {
                Print("no text input " + name); return;
            }
            _module.Text(id, value);
        }

        private bool Started()
        {
            if (_module == null) Print("not started: atv start <ip>");
            return _module != null;
        }

        private static bool Indexed(string name, string prefix, ushort baseId, out ushort id)
        {
            id = 0;
            int n;
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (!int.TryParse(name.Substring(prefix.Length), out n) || n < 1 || n > Joins.AppSlotCount) return false;
            id = (ushort)(baseId + n);
            return true;
        }

        private void Changed(Kind kind, ushort id, string value)
        {
            string name = OutputName(kind, id);
            bool secret = kind == Kind.S && (id == Joins.CredentialsOut || id == Joins.AirPlayCredentialsOut);
            string shown = kind == Kind.S
                ? (secret ? (value.Length == 0 ? "\"\"" : "<" + value.Length + " chars, starts " + value.Substring(0, Math.Min(5, value.Length)) + ">") : Quote(value))
                : value;
            string key = kind + " " + name;
            lock (_gate)
            {
                string old;
                if (_values.TryGetValue(key, out old) && old == shown) return;
                _values[key] = shown;
            }
            bool quietApp = kind == Kind.S && id > Joins.AppNameBase && value.Length == 0;
            if (!quietApp) Print(kind + " " + name + " = " + shown);
        }

        private static string OutputName(Kind kind, ushort id)
        {
            string name;
            switch (kind)
            {
                case Kind.D: return DigitalOut.TryGetValue(id, out name) ? name : "d" + id;
                case Kind.A: return AnalogOut.TryGetValue(id, out name) ? name : "a" + id;
                default:
                    if (TextOut.TryGetValue(id, out name)) return name;
                    if (id > Joins.InstalledAppBase && id <= Joins.InstalledAppBase + Joins.AppSlotCount)
                        return "Installed_App$[" + (id - Joins.InstalledAppBase) + "]";
                    if (id > Joins.AppNameBase && id <= Joins.AppNameBase + Joins.AppSlotCount)
                        return "App_Name$[" + (id - Joins.AppNameBase) + "]";
                    return "s" + id;
            }
        }

        private void Show(bool all)
        {
            List<KeyValuePair<string, string>> copy;
            lock (_gate) copy = _values.ToList();
            foreach (var kv in copy)
            {
                if (!all && (kv.Value == "\"\"" || kv.Value == "0")) continue;
                Print("= " + kv.Key + " = " + kv.Value);
            }
            Print("= " + copy.Count + " outputs seen");
        }

        private static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c >= 0x20 && c < 0x7f) b.Append(c);
                else b.Append("\\x").Append(((int)c).ToString("X2"));
            }
            return b.Append('"').ToString();
        }
    }
}
