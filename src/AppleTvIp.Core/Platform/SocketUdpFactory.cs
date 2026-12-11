using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace AppleTvIp.Core.Platform
{
    /// <summary><see cref="IUdpFactory"/> on <see cref="UdpClient"/>, bound to an ephemeral port.</summary>
    public sealed class SocketUdpFactory : IUdpFactory
    {
        private static int _activeThreads;
        private readonly IScheduler _scheduler;

        /// <summary>Receive threads currently running (for tests).</summary>
        internal static int ActiveThreads => Volatile.Read(ref _activeThreads);

        public SocketUdpFactory(IScheduler scheduler)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        }

        public IUdpEndpoint Open(Action<string, byte[]> onReceived)
        {
            var endpoint = new Endpoint(_scheduler, onReceived);
            Interlocked.Increment(ref _activeThreads);
            var thread = new Thread(() =>
            {
                try { endpoint.Receive(); }
                catch (Exception) { /* nothing may escape the thread: it would end the process on .NET Framework */ }
                finally { Interlocked.Decrement(ref _activeThreads); }
            }) { IsBackground = true, Name = "AppleTvIp.Udp" };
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
                // Close need not wake a blocked Receive on every runtime (Mono): wake up regularly and look.
                _client.Client.ReceiveTimeout = 1000;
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
                    catch (SocketException e)
                    {
                        if (_closed) return;
                        if (e.SocketErrorCode != SocketError.TimedOut) Thread.Sleep(10);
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
                try
                {
                    _client.Send(data, data.Length, host, port);
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException || e is ArgumentException)
                {
                    // Network unreachable, a Close racing the send, or an unusable address: UDP is
                    // best effort, so the datagram is dropped.
                }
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
