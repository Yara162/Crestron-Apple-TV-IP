using System.Diagnostics;
using System.Text;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.E2E;

/// <summary>[Fact] that is skipped, with a message, when the E2E Python environment is missing.</summary>
public sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (!File.Exists(FakeAppleTvRig.PythonPath))
        {
            Skip = "E2E skipped: " + FakeAppleTvRig.PythonPath + " not found. Run tools/setup_e2e.ps1 (or set ATV_E2E_PYTHON).";
        }
    }
}

/// <summary>
/// One run of tests/e2e/fake_atv.py in a fresh working directory, plus controllers that talk to it
/// over real sockets with a <see cref="DirectoryFileStore"/>. The fake is killed on Dispose.
/// </summary>
public sealed class FakeAppleTvRig : IDisposable
{
    /// <summary>The brief's ports; used when free (Windows may reserve 49900-49999 for UDP), else others are chosen.</summary>
    private const int PreferredPort = 49999, PreferredMdnsPort = 49998, PreferredAirPlayPort = 49997;

    public int Port { get; private set; }
    public int MdnsPort { get; private set; }
    public int AirPlayPort { get; private set; }

    private static int FreePort(int preferred, bool udp)
    {
        foreach (var port in new[] { preferred, 0 })
        {
            try
            {
                if (udp)
                {
                    using var u = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
                    return ((System.Net.IPEndPoint)u.Client.LocalEndPoint).Port;
                }
                var t = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
                t.Start();
                try { return ((System.Net.IPEndPoint)t.LocalEndpoint).Port; }
                finally { t.Stop(); }
            }
            catch (System.Net.Sockets.SocketException) { }
        }
        throw new InvalidOperationException("no free port");
    }

    private readonly StringBuilder _events = new();
    private readonly object _eventsLock = new();
    private Process _process;
    private readonly List<(AppleTvController, SerialScheduler)> _controllers = new();

    public string WorkDir { get; }
    public string DataDir { get; }
    public ListLog Log { get; } = new();

    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AppleTvIp.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        }
    }

    public static string PythonPath =>
        Environment.GetEnvironmentVariable("ATV_E2E_PYTHON") is { Length: > 0 } p
            ? p
            : Path.Combine(RepoRoot, ".venv-e2e", "Scripts", "python.exe");

    public FakeAppleTvRig()
    {
        WorkDir = Path.Combine(Path.GetTempPath(), "atv-e2e-" + Guid.NewGuid().ToString("N"));
        DataDir = Path.Combine(WorkDir, "media");
        Directory.CreateDirectory(WorkDir);
        // The ports are fixed and `dotnet test` runs the net8.0 and net472 hosts at the same time:
        // take a machine-wide file lock so only one rig is up at once.
        var lockPath = Path.Combine(Path.GetTempPath(), "atv-e2e-ports.lock");
        var end = DateTime.UtcNow.AddMinutes(10);
        while (_lockFile == null)
        {
            try { _lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                if (DateTime.UtcNow > end) throw new TimeoutException("another E2E run holds the fake's ports");
                Thread.Sleep(200);
            }
        }
        try { Start(); }
        catch { Dispose(); throw; }
    }

    private FileStream _lockFile;

    private void Start()
    {
        Port = FreePort(PreferredPort, false);
        MdnsPort = FreePort(PreferredMdnsPort, true);
        AirPlayPort = FreePort(PreferredAirPlayPort, false);
        var script = Path.Combine(RepoRoot, "tests", "e2e", "fake_atv.py");
        var info = new ProcessStartInfo(PythonPath)
        {
            WorkingDirectory = WorkDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        info.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
        // ArgumentList is not available on net472, so quote by hand.
        info.Arguments = $"-u \"{script}\" --port {Port} --mdns-port {MdnsPort} --airplay-port {AirPlayPort}";
        _process = new Process { StartInfo = info };
        _process.Start();
        Pump(_process.StandardOutput);
        Pump(_process.StandardError);
        if (!WaitUntil(() => Events.Contains("READY") || _process.HasExited, 30) || !Events.Contains("READY"))
        {
            var output = Events;
            throw new InvalidOperationException("fake_atv.py did not print READY:\n" + output);
        }
    }

    private void Pump(StreamReader reader)
    {
        new Thread(() =>
        {
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    lock (_eventsLock) _events.Append(line).Append('\n');
                }
            }
            catch (IOException) { }
        }) { IsBackground = true }.Start();
    }

    /// <summary>Everything the fake has printed so far, with LF line ends.</summary>
    public string Events
    {
        get { lock (_eventsLock) return _events.ToString(); }
    }

    public static bool WaitUntil(Func<bool> condition, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            if (condition()) return true;
            if (DateTime.UtcNow >= end) return false;
            Thread.Sleep(50);
        }
    }

    public bool WaitEvent(string text, double seconds) => WaitUntil(() => Events.Contains(text), seconds);

    public int Count(string text)
    {
        int n = 0, i = 0, e;
        var all = Events;
        while ((e = all.IndexOf(text, i, StringComparison.Ordinal)) >= 0) { n++; i = e + text.Length; }
        return n;
    }

    /// <summary>A started-from-scratch controller on real sockets; Start() is not called.</summary>
    public (AppleTvController Controller, RecordingView View, Scheduled Run) NewController(string dataDir = null, bool nowPlaying = false)
    {
        var scheduler = new SerialScheduler(Log);
        var view = new RecordingView();
        var platform = new PlatformServices
        {
            Scheduler = scheduler,
            Tcp = new SocketTcpConnector(scheduler),
            Udp = new SocketUdpFactory(scheduler),
            Files = new DirectoryFileStore(dataDir ?? DataDir),
            Log = Log,
            Random = new SecureRandomSource(),
        };
        var controller = new AppleTvController(
            new ControllerOptions { IpAddress = "127.0.0.1", DeviceName = "Fake ATV", AppSlots = 50, MdnsPort = MdnsPort, NowPlaying = nowPlaying, AirPlayPort = AirPlayPort },
            platform, view);
        _controllers.Add((controller, scheduler));
        return (controller, view, new Scheduled(scheduler));
    }

    /// <summary>Reads view state on the scheduler thread, where the controller writes it.</summary>
    public sealed class Scheduled
    {
        private readonly SerialScheduler _scheduler;
        public Scheduled(SerialScheduler scheduler) { _scheduler = scheduler; }

        public T Read<T>(Func<T> read)
        {
            T result = default;
            using var done = new ManualResetEventSlim();
            _scheduler.Post(() => { result = read(); done.Set(); });
            if (!done.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("scheduler did not answer");
            return result;
        }

        public bool Wait(Func<bool> condition, double seconds) => WaitUntil(() => Read(condition), seconds);
    }

    public void Dispose()
    {
        foreach (var (controller, scheduler) in _controllers)
        {
            try { controller.Stop(); } catch (Exception) { }
            try { scheduler.Dispose(); } catch (Exception) { }
        }
        try
        {
            if (_process != null && !_process.HasExited) _process.Kill();
            _process?.WaitForExit(5000);
        }
        catch (Exception) { }
        try { _process?.Dispose(); } catch (Exception) { }
        try { Directory.Delete(WorkDir, true); } catch (Exception) { }
        _lockFile?.Dispose();
    }
}
