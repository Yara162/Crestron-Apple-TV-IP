using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class FakeTcpConnector : ITcpConnector
{
    private readonly IScheduler _scheduler;

    public FakeTcpConnector(IScheduler scheduler) => _scheduler = scheduler;

    public List<FakeTcpConnection> Connections { get; } = new();

    public ITcpConnection Connect(string host, int port, ITcpHandler handler)
    {
        var connection = new FakeTcpConnection(_scheduler, host, port, handler);
        Connections.Add(connection);
        return connection;
    }
}

public sealed class FakeTcpConnection : ITcpConnection
{
    private readonly IScheduler _scheduler;
    private readonly ITcpHandler _handler;

    public FakeTcpConnection(IScheduler scheduler, string host, int port, ITcpHandler handler)
    {
        _scheduler = scheduler;
        Host = host;
        Port = port;
        _handler = handler;
    }

    public string Host { get; }
    public int Port { get; }
    public List<byte[]> Written { get; } = new();
    public bool Closed { get; private set; }
    public string LocalAddress { get; set; } = "10.0.2.89";

    public void Write(byte[] data) => Written.Add(data);

    public void Close() => Closed = true;

    public void Connected() => Invoke(() => _handler.OnConnected());

    public void Deliver(byte[] data) => Invoke(() => _handler.OnData(data));

    public void Drop(string reason) => Invoke(() => _handler.OnClosed(reason));

    // Like a real socket: nothing is delivered once the owner has closed.
    private void Invoke(Action call) => _scheduler.Post(() =>
    {
        if (!Closed)
        {
            call();
        }
    });
}
