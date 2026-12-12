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
        private static int _activeThreads;
        private readonly IScheduler _scheduler;

        /// <summary>Receive threads currently running (for tests).</summary>
        internal static int ActiveThreads => Volatile.Read(ref _activeThreads);

        public SocketTcpConnector(IScheduler scheduler)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        }

        public ITcpConnection Connect(string host, int port, ITcpHandler handler)
        {
            var connection = new Connection(_scheduler, handler);
            Interlocked.Increment(ref _activeThreads);
            var thread = new Thread(() =>
            {
                try { connection.RunGuarded(host, port); }
                finally { Interlocked.Decrement(ref _activeThreads); }
            }) { IsBackground = true, Name = "AppleTvIp.Tcp" };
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
            private volatile string _localAddress;

            public string LocalAddress => _localAddress;

            public Connection(IScheduler scheduler, ITcpHandler handler)
            {
                _scheduler = scheduler;
                _handler = handler;
            }

            /// <summary>Nothing may escape the thread: on .NET Framework an unhandled exception ends the process.</summary>
            public void RunGuarded(string host, int port)
            {
                try
                {
                    Run(host, port);
                }
                catch (Exception e)
                {
                    try { Fail(Describe(e)); }
                    catch (Exception) { /* nothing left to do */ }
                }
            }

            private void Run(string host, int port)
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
                    // A peer that stops reading must not stall the scheduler thread in Write forever,
                    // and a half-open connection (cable pulled) must eventually be noticed.
                    client.SendTimeout = 5000;
                    try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); }
                    catch (Exception) { /* not supported here */ }
                    try
                    {
                        // A dual-stack socket reports an IPv4 peer as ::ffff:a.b.c.d.
                        var address = (client.Client.LocalEndPoint as System.Net.IPEndPoint)?.Address;
                        if (address != null && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
                        _localAddress = address?.ToString();
                    }
                    catch (Exception) { /* the socket is already gone */ }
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
                if (client == null) return;
                // Shutdown first: Close alone need not wake a thread blocked in Read on every runtime (Mono).
                try { client.Client.Shutdown(SocketShutdown.Both); }
                catch (Exception) { /* not connected, or already gone */ }
                try { client.Close(); }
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
