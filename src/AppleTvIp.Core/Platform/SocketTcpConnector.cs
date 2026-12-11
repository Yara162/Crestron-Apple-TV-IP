using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace AppleTvIp.Core.Platform
{
    /// <summary>
    /// <see cref="ITcpConnector"/> on <see cref="TcpClient"/>: a 5 s connect timeout and a background
    /// receive thread per connection. Handler calls are posted to the scheduler; after
    /// <see cref="ITcpConnection.Close"/> none is made.
    /// </summary>
    public sealed class SocketTcpConnector : ITcpConnector
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
        private readonly IScheduler _scheduler;

        public SocketTcpConnector(IScheduler scheduler)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        }

        public ITcpConnection Connect(string host, int port, ITcpHandler handler)
        {
            var connection = new Connection(_scheduler, handler);
            var thread = new Thread(() => connection.Run(host, port)) { IsBackground = true, Name = "AppleTvIp.Tcp" };
            thread.Start();
            return connection;
        }

        private sealed class Connection : ITcpConnection
        {
            private readonly IScheduler _scheduler;
            private readonly ITcpHandler _handler;
            private readonly object _lock = new object();
            private TcpClient _client;
            private NetworkStream _stream;
            private volatile bool _closed;
            private int _closedReported;

            public Connection(IScheduler scheduler, ITcpHandler handler)
            {
                _scheduler = scheduler;
                _handler = handler;
            }

            public void Run(string host, int port)
            {
                TcpClient client = null;
                try
                {
                    client = new TcpClient();
                    lock (_lock)
                    {
                        if (_closed)
                        {
                            client.Close();
                            return;
                        }
                        _client = client;
                    }
                    var connecting = client.ConnectAsync(host, port);
                    if (!connecting.Wait(ConnectTimeout))
                    {
                        Fail("connect timeout");
                        return;
                    }
                    client.NoDelay = true;
                    lock (_lock)
                    {
                        if (_closed) return;
                        _stream = client.GetStream();
                    }
                }
                catch (Exception e)
                {
                    Fail(Describe(e));
                    return;
                }

                Post(() => _handler.OnConnected());
                var buffer = new byte[16384];
                try
                {
                    while (!_closed)
                    {
                        int n = _stream.Read(buffer, 0, buffer.Length);
                        if (n <= 0)
                        {
                            Fail("closed by the remote");
                            return;
                        }
                        var data = new byte[n];
                        Buffer.BlockCopy(buffer, 0, data, 0, n);
                        Post(() => _handler.OnData(data));
                    }
                }
                catch (Exception e)
                {
                    Fail(Describe(e));
                }
            }

            public void Write(byte[] data)
            {
                NetworkStream stream;
                lock (_lock) stream = _stream;
                if (_closed || stream == null) return;
                try
                {
                    stream.Write(data, 0, data.Length);
                }
                catch (Exception e)
                {
                    Fail(Describe(e));
                }
            }

            public void Close()
            {
                _closed = true;
                Dispose();
            }

            /// <summary>Reports the end of the connection once (unless Close was called) and releases the socket.</summary>
            private void Fail(string reason)
            {
                Dispose();
                if (_closed) return;
                if (Interlocked.Exchange(ref _closedReported, 1) != 0) return;
                Post(() => _handler.OnClosed(reason));
            }

            private void Dispose()
            {
                TcpClient client;
                lock (_lock) client = _client;
                try { client?.Close(); }
                catch (Exception) { /* already gone */ }
            }

            /// <summary>Posts a handler call that is dropped if Close ran in between.</summary>
            private void Post(Action call)
            {
                _scheduler.Post(() =>
                {
                    if (!_closed) call();
                });
            }

            private static string Describe(Exception e)
            {
                var inner = e is AggregateException a && a.InnerException != null ? a.InnerException : e;
                if (inner is IOException io && io.InnerException != null) inner = io.InnerException;
                return inner.Message;
            }
        }
    }
}
