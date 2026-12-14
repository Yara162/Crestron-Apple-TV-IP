using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Platform;

[Collection(RealSocketsCollection.Name)]
public class SocketTests
{
    private sealed class QueueHandler : ITcpHandler
    {
        public BlockingCollection<string> Events { get; } = new();
        public void OnConnected() => Events.Add("connected");
        public void OnData(byte[] data) => Events.Add("data:" + System.Text.Encoding.ASCII.GetString(data));
        public void OnClosed(string reason) => Events.Add("closed");
        public string Next() => Events.TryTake(out var e, TimeSpan.FromSeconds(10)) ? e : "timeout";
    }

    [Fact]
    public void Tcp_connects_sends_receives_and_reports_close()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var handler = new QueueHandler();
            var conn = new SocketTcpConnector(scheduler).Connect("127.0.0.1", port, handler);
            using var server = listener.AcceptTcpClient();
            Assert.Equal("connected", handler.Next());

            conn.Write(new byte[] { 1, 2, 3 });
            var buf = new byte[3];
            var stream = server.GetStream();
            int got = 0;
            while (got < 3) got += stream.Read(buf, got, 3 - got);
            Assert.Equal(new byte[] { 1, 2, 3 }, buf);

            stream.Write(new byte[] { (byte)104, (byte)105 }, 0, 2);
            Assert.Equal("data:hi", handler.Next());

            server.Close();
            Assert.Equal("closed", handler.Next());
            conn.Close();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Tcp_reports_its_local_address_after_connect()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var handler = new QueueHandler();
            var conn = new SocketTcpConnector(scheduler).Connect("127.0.0.1", port, handler);
            using var server = listener.AcceptTcpClient();
            Assert.Equal("connected", handler.Next());
            Assert.Equal("127.0.0.1", conn.LocalAddress);
            conn.Close();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Tcp_close_by_us_makes_no_further_handler_call()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var handler = new QueueHandler();
            var conn = new SocketTcpConnector(scheduler).Connect("127.0.0.1", port, handler);
            using var server = listener.AcceptTcpClient();
            Assert.Equal("connected", handler.Next());
            conn.Close();
            Assert.False(handler.Events.TryTake(out _, TimeSpan.FromMilliseconds(500)));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Tcp_refused_reports_OnClosed_not_an_exception()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop(); // nothing listens on it now
        var handler = new QueueHandler();
        new SocketTcpConnector(scheduler).Connect("127.0.0.1", port, handler);
        Assert.Equal("closed", handler.Next());
    }

    [Fact]
    public void Udp_send_and_receive_on_loopback()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int peerPort = ((IPEndPoint)peer.Client.LocalEndPoint).Port;
        peer.Client.ReceiveTimeout = 10000;
        var received = new BlockingCollection<(string, byte[])>();
        var endpoint = new SocketUdpFactory(scheduler).Open((ip, data) => received.Add((ip, data)));
        try
        {
            endpoint.Send("127.0.0.1", peerPort, new byte[] { 9, 8, 7 });
            var from = new IPEndPoint(IPAddress.Any, 0);
            Assert.Equal(new byte[] { 9, 8, 7 }, peer.Receive(ref from));

            peer.Send(new byte[] { 4, 5 }, 2, from);
            Assert.True(received.TryTake(out var item, TimeSpan.FromSeconds(10)));
            Assert.Equal("127.0.0.1", item.Item1);
            Assert.Equal(new byte[] { 4, 5 }, item.Item2);
        }
        finally
        {
            endpoint.Close();
        }
    }

    [Fact]
    public void DirectoryFileStore_reads_null_for_missing_and_round_trips_text()
    {
        string dir = Path.Combine(Path.GetTempPath(), "atv-files-" + Guid.NewGuid().ToString("N"), "sub");
        try
        {
            var store = new DirectoryFileStore(dir);
            Assert.Null(store.Read("a.txt"));
            store.Delete("a.txt"); // missing: no error
            store.Write("a.txt", "café\nline 2");
            Assert.Equal("café\nline 2", store.Read("a.txt"));
            store.Delete("a.txt");
            Assert.Null(store.Read("a.txt"));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(dir)!, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Tcp_Close_ends_the_receive_thread_promptly()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var handler = new QueueHandler();
            int before = SocketTcpConnector.ActiveThreads;
            var conn = new SocketTcpConnector(scheduler).Connect("127.0.0.1", port, handler);
            using var server = listener.AcceptTcpClient();
            Assert.Equal("connected", handler.Next());
            Assert.Equal(before + 1, SocketTcpConnector.ActiveThreads);
            conn.Close();
            Assert.True(WaitFor(() => SocketTcpConnector.ActiveThreads == before, 2), "receive thread still running after Close");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Udp_Close_ends_the_receive_thread_promptly_and_Send_never_throws()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        int before = SocketUdpFactory.ActiveThreads;
        var endpoint = new SocketUdpFactory(scheduler).Open((ip, data) => { });
        Assert.Equal(before + 1, SocketUdpFactory.ActiveThreads);
        endpoint.Send("256.256.256.256", 9, new byte[] { 1 }); // invalid address: dropped
        endpoint.Send("no-such-host.invalid", 9, new byte[] { 1 });
        endpoint.Close();
        Assert.True(WaitFor(() => SocketUdpFactory.ActiveThreads == before, 3), "receive thread still running after Close");
        endpoint.Send("127.0.0.1", 9, new byte[] { 1 }); // after Close: dropped
        endpoint.Close(); // twice is fine
    }

    [Fact]
    public void DirectoryFileStore_write_replaces_atomically_and_leaves_no_temp_file()
    {
        string dir = Path.Combine(Path.GetTempPath(), "atv-files-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DirectoryFileStore(dir);
            store.Write("a.txt", "one");
            store.Write("a.txt", "two");
            Assert.Equal("two", store.Read("a.txt"));
            Assert.Equal(new[] { "a.txt" }, Directory.GetFiles(dir).Select(Path.GetFileName).ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static bool WaitFor(Func<bool> condition, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end) return false;
            Thread.Sleep(20);
        }
        return true;
    }
}
