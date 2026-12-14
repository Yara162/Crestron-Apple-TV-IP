using System.Globalization;
using System.Text;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Cli;

internal static class Program
{
    private static readonly object ConsoleLock = new();

    private static void Out(string line)
    {
        lock (ConsoleLock)
        {
            Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line);
        }
    }

    private sealed class ConsoleLog : ILog
    {
        public void Debug(string message) => Out("[log] " + message);
        public void Error(string message) => Out("[error] " + message);
    }

    private sealed class ConsoleView : IControllerView
    {
        public readonly object Gate = new();
        public readonly SortedDictionary<int, string> Slots = new();
        private int _emptySlots;
        public NowPlayingView LastNowPlaying;
        public IReadOnlyList<string> Installed = Array.Empty<string>();

        public void Status(StatusCode code, string text) => Out($"Status({code}, \"{text}\")");
        public void Connected(bool on) => Out($"Connected({on})");
        public void DeviceName(string name) => Out($"DeviceName(\"{name}\")");
        public void Credentials(string text) => Out($"Credentials({(text.Length == 0 ? "\"\"" : "<" + text.Length + " chars>")})");
        public void PinNeeded(bool on) => Out($"PinNeeded({on})");
        public void Availability(MediaFlags flags) => Out($"Availability({flags})");
        public void Keyboard(bool active, string text) => Out($"Keyboard({active}, {(text == null ? "null" : "\"" + text + "\"")})");

        public void AppSlot(int slot, string name)
        {
            lock (Gate) Slots[slot] = name;
            // Empty names (the 50 start-up resets) are only counted; Out() for them is noise.
            if (name.Length == 0)
            {
                Interlocked.Increment(ref _emptySlots);
                return;
            }
            Out($"AppSlot({slot}, \"{name}\")");
        }

        public void InstalledApps(IReadOnlyList<string> names)
        {
            lock (Gate) Installed = names.ToArray();
            Out($"InstalledApps({names.Count}): " + string.Join(", ", names) + $" ({_emptySlots} empty AppSlot calls not shown)");
        }

        public void AppCount(int installed) => Out($"AppCount({installed})");
        public void AirPlayCredentials(string text) => Out($"AirPlayCredentials({(text.Length == 0 ? "\"\"" : "<" + text.Length + " chars>")})");
        public void NowPlayingConnected(bool on) => Out($"NowPlayingConnected({on})");
        public void NowPlayingStatus(string text) => Out($"NowPlayingStatus(\"{text}\")");

        public void NowPlaying(NowPlayingView v)
        {
            NowPlayingView last;
            lock (Gate) { last = LastNowPlaying; LastNowPlaying = v; }
            // While playing the position ticks every second: print those ticks every 10 s, but a jump
            // (over 1.5 s: a seek or a new anchor) at once. Not playing, every change is printed.
            bool onlyClock = last != null && last.State == v.State && last.Title == v.Title && last.Artist == v.Artist
                && last.Album == v.Album && last.App == v.App && last.DurationText == v.DurationText
                && last.RepeatState == v.RepeatState && last.Shuffle == v.Shuffle;
            bool tick = onlyClock && v.Playing && Math.Abs(v.Position - last.Position) <= 1.5;
            if (tick && v.Position % 10 != 0) return;
            Out(Compact(v));
        }

        public static string Compact(NowPlayingView v)
        {
            if (v == null) return "NowPlaying: nothing yet";
            string who = string.Join(" — ", new[] { v.Title, v.Artist, v.Album }.Where(x => x.Length > 0));
            return $"NowPlaying: {(v.State.Length == 0 ? "-" : v.State)} {(v.PositionText.Length == 0 ? "-" : v.PositionText)}/{(v.DurationText.Length == 0 ? "-" : v.DurationText)} {who}{(v.App.Length > 0 ? " (" + v.App + ")" : "")}";
        }
    }

    private const string Help =
        "commands: pair | pin <n> | unpair | key <up|down|left|right|select|menu|home|playpause|volup|voldown> | " +
        "next | prev | skip+ | skip- | type <text> | back | clear | apps | launch <n> | " +
        "np | np play|next|prev|repeat|shuffle | np seek <seconds> (needs --now-playing) | quit";

    private static readonly Dictionary<string, RemoteKey> Keys = new()
    {
        ["up"] = RemoteKey.Up, ["down"] = RemoteKey.Down, ["left"] = RemoteKey.Left, ["right"] = RemoteKey.Right,
        ["select"] = RemoteKey.Select, ["menu"] = RemoteKey.Menu, ["home"] = RemoteKey.Home,
        ["playpause"] = RemoteKey.PlayPause, ["volup"] = RemoteKey.VolumeUp, ["voldown"] = RemoteKey.VolumeDown,
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string ip = "", name = "", dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppleTvIp");
        int mdnsPort = 5353;
        bool nowPlaying = false;
        int airPlayPort = AppleTvIp.Core.AirPlay.AirPlayConnection.DefaultPort;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + args[i]);
            switch (args[i])
            {
                case "--ip": ip = Next(); break;
                case "--name": name = Next(); break;
                case "--mdns-port": mdnsPort = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--data-dir": dataDir = Next(); break;
                case "--airplay-port": airPlayPort = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--now-playing": nowPlaying = true; break;
                default:
                    Console.Error.WriteLine("usage: AppleTvIp.Cli [--ip <addr>] [--name <name>] [--mdns-port <port>] [--data-dir <dir>] [--now-playing] [--airplay-port <port>]");
                    return 2;
            }
        }

        var log = new ConsoleLog();
        var view = new ConsoleView();
        using var scheduler = new SerialScheduler(log);
        var platform = new PlatformServices
        {
            Scheduler = scheduler,
            Tcp = new SocketTcpConnector(scheduler),
            Udp = new SocketUdpFactory(scheduler),
            Files = new DirectoryFileStore(dataDir),
            Log = log,
            Random = new SecureRandomSource(),
        };
        var controller = new AppleTvController(
            new ControllerOptions { IpAddress = ip, DeviceName = name, AppSlots = 50, MdnsPort = mdnsPort, NowPlaying = nowPlaying, AirPlayPort = airPlayPort }, platform, view);

        var stopped = 0;
        void StopOnce()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            controller.Stop();
            scheduler.Dispose();
        }
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; StopOnce(); Environment.Exit(0); };

        Out($"data dir: {dataDir}; ip: \"{ip}\"; name: \"{name}\"");
        Out(Help);
        controller.Start();

        string line;
        while ((line = Console.In.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            int sp = line.IndexOf(' ');
            string cmd = (sp < 0 ? line : line.Substring(0, sp)).ToLowerInvariant();
            string arg = sp < 0 ? "" : line.Substring(sp + 1).Trim();
            if (cmd == "quit") break;
            switch (cmd)
            {
                case "pair": controller.Pair(); break;
                case "pin" when arg.Length > 0: controller.SubmitPin(arg); break;
                case "unpair": controller.Unpair(); break;
                case "key" when Keys.TryGetValue(arg.ToLowerInvariant(), out var key):
                    controller.Key(key, true);
                    controller.Key(key, false);
                    break;
                case "next": controller.Next(); break;
                case "prev": controller.Previous(); break;
                case "skip+": controller.SkipForward(); break;
                case "skip-": controller.SkipBack(); break;
                case "type" when arg.Length > 0: controller.KeyboardAppend(arg); break;
                case "back": controller.KeyboardBackspace(); break;
                case "clear": controller.KeyboardClear(); break;
                case "apps": PrintApps(view); break;
                case "np": RunNp(controller, view, arg); break;
                case "launch" when int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var slot):
                    controller.LaunchApp(slot);
                    break;
                default: Out(Help); break;
            }
        }

        StopOnce();
        return 0;
    }

    private static void RunNp(AppleTvController controller, ConsoleView view, string arg)
    {
        int sp = arg.IndexOf(' ');
        string sub = (sp < 0 ? arg : arg.Substring(0, sp)).ToLowerInvariant();
        string rest = sp < 0 ? "" : arg.Substring(sp + 1).Trim();
        switch (sub)
        {
            case "": lock (view.Gate) Out(ConsoleView.Compact(view.LastNowPlaying)); break;
            case "play": controller.NpPlayPause(); break;
            case "next": controller.NpNext(); break;
            case "prev": controller.NpPrevious(); break;
            case "repeat": controller.NpRepeat(); break;
            case "shuffle": controller.NpShuffle(); break;
            case "seek" when double.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds):
                controller.NpSeek(seconds);
                break;
            default: Out(Help); break;
        }
    }

    private static void PrintApps(ConsoleView view)
    {
        lock (view.Gate)
        {
            Out($"installed apps ({view.Installed.Count}):");
            for (int i = 0; i < view.Installed.Count; i++) Out($"  {i + 1}. {view.Installed[i]}");
            var named = view.Slots.Where(s => s.Value.Length > 0).ToList();
            Out($"slot names last reported ({named.Count} non-empty):");
            foreach (var s in named) Out($"  slot {s.Key}: {s.Value}");
        }
    }
}
