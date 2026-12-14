using System.Diagnostics;
using AppleTvIp.Core.Module;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Module;

[Collection(RealSocketsCollection.Name)]
public class ModuleHostTests
{
    private sealed class Sink : IJoinSink
    {
        public Dictionary<ushort, bool> D { get; } = new();
        public Dictionary<ushort, ushort> A { get; } = new();
        public Dictionary<ushort, string> T { get; } = new();
        /// <summary>Every text output, in order (under the lock of <see cref="T"/>).</summary>
        public List<(ushort Id, string Value)> TextHistory { get; } = new();
        public void Digital(ushort id, bool value) { lock (D) D[id] = value; }
        public void Analog(ushort id, ushort value) { lock (A) A[id] = value; }
        public void Text(ushort id, string value) { lock (T) { T[id] = value; TextHistory.Add((id, value)); } }
        public string Get(ushort id) { lock (T) return T.TryGetValue(id, out var v) ? v : null; }
    }

    /// <summary>A real UDP factory whose endpoints report when they are closed.</summary>
    private sealed class TrackingUdp : IUdpFactory
    {
        private readonly IUdpFactory _inner;
        public int Opened, Closed;
        public TrackingUdp(IScheduler scheduler) { _inner = new SocketUdpFactory(scheduler); }

        public IUdpEndpoint Open(Action<string, byte[]> onReceived)
        {
            Interlocked.Increment(ref Opened);
            return new Endpoint(_inner.Open(onReceived), this);
        }

        private sealed class Endpoint : IUdpEndpoint
        {
            private readonly IUdpEndpoint _real;
            private readonly TrackingUdp _owner;
            public Endpoint(IUdpEndpoint real, TrackingUdp owner) { _real = real; _owner = owner; }
            public void Send(string host, int port, byte[] data) => _real.Send(host, port, data);
            public void Close() { Interlocked.Increment(ref _owner.Closed); _real.Close(); }
        }
    }

    private static bool WaitFor(Func<bool> condition, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    [Fact]
    public void Stop_disposes_the_scheduler_and_closes_sockets()
    {
        IScheduler scheduler = null;
        TrackingUdp udp = null;
        var host = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.1" }, new Sink(), new ListLog(), new MemoryFileStore(),
            tcp: s => new SocketTcpConnector(s),
            udp: s => { scheduler = s; return udp = new TrackingUdp(s); });
        host.Start();
        host.Bridge.TextIn(Joins.InCredentials, Controller.ControllerHarness.ValidCreds); // connecting starts discovery (UDP)
        Assert.True(WaitFor(() => udp.Opened == 1, 3000), "the controller opens its UDP socket on start");

        var sw = Stopwatch.StartNew();
        host.Dispose();
        Assert.True(sw.ElapsedMilliseconds < 1500, "Dispose took " + sw.ElapsedMilliseconds + " ms");
        Assert.Equal(1, udp.Closed);

        // The scheduler is disposed: its thread has exited, so a posted action never runs.
        bool ran = false;
        scheduler.Post(() => ran = true);
        Thread.Sleep(100);
        Assert.False(ran);
        host.Dispose(); // a second Dispose is harmless
    }

    [Fact]
    public void Two_modules_keep_separate_state()
    {
        // On a processor every module shares one folder (/user/AppleTV-IP/), kept apart only by the
        // storage key (the IP address here): so both hosts share one store.
        var sinkA = new Sink();
        var sinkB = new Sink();
        var files = new MemoryFileStore();
        IScheduler schedulerB = null;
        using var a = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.1" }, sinkA, new ListLog(), files,
            s => new FakeTcpConnector(s), s => new FakeUdpFactory(s));
        using var b = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.2" }, sinkB, new ListLog(), files,
            s => { schedulerB = s; return new FakeTcpConnector(s); }, s => new FakeUdpFactory(s));
        Assert.NotSame(a.Bridge, b.Bridge);
        a.Start();
        b.Start();

        // A pairing pasted into A is saved under A's key and shown on A's outputs only.
        a.Bridge.TextIn(Joins.InCredentials, Controller.ControllerHarness.ValidCreds);
        Assert.True(WaitFor(() => files.Names().Contains("127_0_0_1.txt"), 2000), "A saved its credentials under its own key");
        Assert.True(WaitFor(() => !string.IsNullOrEmpty(sinkA.Get(Joins.CredentialsOut)), 2000), "A shows its pairing");
        // B's start-up connect (0.5 s) has looked for its own pairing, and B's queue has run dry.
        Assert.True(WaitFor(() => sinkB.Get(Joins.Status) is string st && !st.StartsWith("Starting", StringComparison.Ordinal), 3000),
            "B never ran its start-up connect");
        using (var drained = new ManualResetEventSlim())
        {
            schedulerB.Post(drained.Set);
            Assert.True(drained.Wait(2000));
        }

        Assert.All(files.Names(), name => Assert.StartsWith("127_0_0_1", name));
        lock (files.Files) Assert.DoesNotContain(files.Writes, name => name.StartsWith("127_0_0_2", StringComparison.Ordinal));
        lock (sinkB.T) Assert.DoesNotContain(sinkB.TextHistory, t => t.Id == Joins.CredentialsOut && t.Value != "");
        Assert.Equal("Not paired", sinkB.Get(Joins.Status));
    }

    [Fact]
    public void Module_methods_return_while_the_scheduler_is_blocked()
    {
        IScheduler scheduler = null;
        using var host = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.1" }, new Sink(), new ListLog(), new MemoryFileStore(),
            s => { scheduler = s; return new FakeTcpConnector(s); }, s => new FakeUdpFactory(s));
        host.Start();
        var release = new ManualResetEventSlim();
        var started = new ManualResetEventSlim();
        scheduler.Post(() => { started.Set(); release.Wait(3000); });
        Assert.True(started.Wait(2000));

        var sw = Stopwatch.StartNew();
        host.Bridge.DigitalIn(Joins.InPair, true);
        host.Bridge.DigitalIn(Joins.InKeyUp, true);
        host.Bridge.DigitalIn(Joins.InKeyUp, false);
        host.Bridge.AnalogIn(Joins.InNpSeek, 5);
        host.Bridge.TextIn(Joins.InPin, "1234");
        // Far below the 3 s block: the inputs only post. (Loose, so a loaded machine cannot fail it.)
        Assert.True(sw.ElapsedMilliseconds < 500, "inputs took " + sw.ElapsedMilliseconds + " ms");
        release.Set();
    }

    [Fact]
    public void Each_module_rate_limits_its_error_log()
    {
        IScheduler scheduler = null;
        var log = new ListLog();
        using var host = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.1" }, new Sink(), log, new MemoryFileStore(),
            s => { scheduler = s; return new FakeTcpConnector(s); }, s => new FakeUdpFactory(s));
        for (int i = 1; i <= 8; i++)
        {
            string text = "boom " + i;
            scheduler.Post(() => throw new InvalidOperationException(text));
        }
        using var done = new ManualResetEventSlim();
        scheduler.Post(done.Set);
        Assert.True(done.Wait(3000));

        var errors = log.ErrorLines();
        Assert.Equal(6, errors.Count);
        Assert.StartsWith("scheduler: task failed: InvalidOperationException: boom 5", errors[4]);
        Assert.Equal(ErrorLimitedLog.SuppressedText, errors[5]);
        Assert.True(log.Has("boom 8"), "the debug log still sees every failure");
    }

    [Fact]
    public void The_controller_exists_when_Start_returns()
    {
        // SIMPL+ raises inputs right after Initialize: a Credentials$ value must not be lost.
        var files = new MemoryFileStore();
        using var host = new ModuleHost(new ModuleSettings { IpAddress = "127.0.0.1" }, new Sink(), new ListLog(), files,
            s => new FakeTcpConnector(s), s => new FakeUdpFactory(s));
        host.Start();
        host.Bridge.TextIn(Joins.InCredentials, Controller.ControllerHarness.ValidCreds);
        Assert.True(WaitFor(() => files.Files.Count > 0, 2000));
    }

    [Fact]
    public void Storage_path_falls_back_to_slash_user()
    {
        Assert.Equal("/user/AppleTV-IP/", StoragePath.Resolve(""));
        Assert.Equal("/user/AppleTV-IP/", StoragePath.Resolve(null));
        Assert.Equal("/rmc/user/AppleTV-IP/", StoragePath.Resolve("/rmc"));
        Assert.Equal("/rmc/user/AppleTV-IP/", StoragePath.Resolve("/rmc/"));
        Assert.Equal("\\rmc/user/AppleTV-IP/", StoragePath.Resolve("\\rmc\\"));
    }
}
