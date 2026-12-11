using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace AppleTvIp.Core.Platform
{
    /// <summary><see cref="IUdpFactory"/> on <see cref="UdpClient"/>, bound to an ephemeral port.</summary>
    public sealed class SocketUdpFactory : IUdpFactory
    {
        private readonly IScheduler _scheduler;

        public SocketUdpFactory(IScheduler scheduler)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        }

        public IUdpEndpoint Open(Action<string, byte[]> onReceived)
        {
            var endpoint = new Endpoint(_scheduler, onReceived);
            var thread = new Thread(endpoint.Receive) { IsBackground = true, Name = "AppleTvIp.Udp" };
            thread.Start();
            return endpoint;
        }

        private sealed class Endpoint : IUdpEndpoint
        {
            private readonly IScheduler _scheduler;
            private readonly Action<string, byte[]> _onReceived;
            private readonly UdpClient _client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            private volatile bool _closed;

            public Endpoint(IScheduler scheduler, Action<string, byte[]> onReceived)
            {
                _scheduler = scheduler;
                _onReceived = onReceived;
                try
                {
                    // Windows reports ICMP "port unreachable" as a receive error; ignore it.
                    _client.Client.IOControl((IOControlCode)(-1744830452), new byte[] { 0, 0, 0, 0 }, null);
                }
                catch (Exception) { /* not Windows */ }
            }

            public void Receive()
            {
                while (!_closed)
                {
                    try
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        byte[] data = _client.Receive(ref from);
                        string ip = from.Address.ToString();
                        _scheduler.Post(() =>
                        {
                            if (!_closed) _onReceived(ip, data);
                        });
                    }
                    catch (SocketException)
                    {
                        if (_closed) return;
                        Thread.Sleep(10);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
            }

            public void Send(string host, int port, byte[] data)
            {
                if (_closed) return;
                _client.Send(data, data.Length, host, port);
            }

            public void Close()
            {
                _closed = true;
                try { _client.Close(); }
                catch (Exception) { /* already closed */ }
            }
        }
    }
}
