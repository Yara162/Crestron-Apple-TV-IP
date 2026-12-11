using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class FakeUdpFactory : IUdpFactory
{
    private readonly IScheduler _scheduler;
    private readonly List<Endpoint> _endpoints = new();

    public FakeUdpFactory(IScheduler scheduler) => _scheduler = scheduler;

    public List<(string Host, int Port, byte[] Data)> Sent { get; } = new();

    public IUdpEndpoint Open(Action<string, byte[]> onReceived)
    {
        var endpoint = new Endpoint(this, onReceived);
        _endpoints.Add(endpoint);
        return endpoint;
    }

    public void Deliver(string fromIp, byte[] data)
    {
        foreach (var endpoint in _endpoints.ToArray())
        {
            var target = endpoint;
            _scheduler.Post(() =>
            {
                if (!target.Closed)
                {
                    target.OnReceived(fromIp, data);
                }
            });
        }
    }

    private sealed class Endpoint : IUdpEndpoint
    {
        private readonly FakeUdpFactory _owner;

        public Endpoint(FakeUdpFactory owner, Action<string, byte[]> onReceived)
        {
            _owner = owner;
            OnReceived = onReceived;
        }

        public Action<string, byte[]> OnReceived { get; }
        public bool Closed { get; private set; }

        public void Send(string host, int port, byte[] data) => _owner.Sent.Add((host, port, data));

        public void Close() => Closed = true;
    }
}
