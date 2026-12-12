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
    }

    private sealed class ConsoleView : IControllerView
    {
        public readonly object Gate = new();
        public readonly SortedDictionary<int, string> Slots = new();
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
            Out($"AppSlot({slot}, \"{name}\")");
        }

        public void InstalledApps(IReadOnlyList<string> names)
        {
            lock (Gate) Installed = names.ToArray();
            Out($"InstalledApps({names.Count}): " + string.Join(", ", names));
        }

        public void AirPlayCredentials(string text) => Out($"AirPlayCredentials({(text.Length == 0 ? "\"\"" : "<" + text.Length + " chars>")})");
        public void NowPlayingConnected(bool on) => Out($"NowPlayingConnected({on})");
        public void NowPlayingStatus(string text) => Out($"NowPlayingStatus(\"{text}\")");
        public void NowPlaying(NowPlayingView v) =>
            Out($"NowPlaying({v.State} \"{v.Title}\" {v.PositionText}/{v.DurationText})");
    }

    private const string Help =
        "commands: pair | pin <n> | unpair | key <up|down|left|right|select|menu|home|playpause|volup|voldown> | " +
        "next | prev | skip+ | skip- | type <text> | back | clear | apps | launch <n> | quit";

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
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + args[i]);
            switch (args[i])
            {
                case "--ip": ip = Next(); break;
                case "--name": name = Next(); break;
                case "--mdns-port": mdnsPort = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--data-dir": dataDir = Next(); break;
                default:
                    Console.Error.WriteLine("usage: AppleTvIp.Cli [--ip <addr>] [--name <name>] [--mdns-port <port>] [--data-dir <dir>]");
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
            new ControllerOptions { IpAddress = ip, DeviceName = name, AppSlots = 50, MdnsPort = mdnsPort }, platform, view);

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
                case "launch" when int.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var slot):
                    controller.LaunchApp(slot);
                    break;
                default: Out(Help); break;
            }
        }

        StopOnce();
        return 0;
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
