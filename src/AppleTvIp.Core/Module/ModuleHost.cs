using System;
using System.Threading;
using AppleTvIp.Core.Controller;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Module
{
    /// <summary>
    /// One module instance: builds the platform (its own <see cref="SerialScheduler"/>), the
    /// <see cref="ModuleBridge"/> and the controller, and starts and stops them. Everything the
    /// Crestron library does that can be tested off the processor lives here.
    /// </summary>
    public sealed class ModuleHost : IDisposable
    {
        private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(1);

        private readonly SerialScheduler _scheduler;
        private readonly AppleTvController _controller;
        private readonly object _lock = new object();
        private bool _started, _disposed;

        public ModuleHost(ModuleSettings settings, IJoinSink sink, ILog log, IFileStore files,
            Func<IScheduler, ITcpConnector> tcp = null, Func<IScheduler, IUdpFactory> udp = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            if (log == null) throw new ArgumentNullException(nameof(log));
            log = new ErrorLimitedLog(log); // one limit per module, shared by the scheduler and the controller
            _scheduler = new SerialScheduler(log);
            try
            {
                Bridge = new ModuleBridge(sink, _scheduler);
                var platform = new PlatformServices
                {
                    Scheduler = _scheduler,
                    Tcp = tcp != null ? tcp(_scheduler) : new SocketTcpConnector(_scheduler),
                    Udp = udp != null ? udp(_scheduler) : new SocketUdpFactory(_scheduler),
                    Files = files,
                    Log = log,
                    Random = new SecureRandomSource(),
                };
                _controller = new AppleTvController(new ControllerOptions
                {
                    IpAddress = settings.IpAddress ?? "",
                    DeviceName = settings.DeviceName ?? "",
                    AppSlots = Joins.AppSlotCount,
                    NowPlaying = settings.NowPlaying,
                }, platform, Bridge);
            }
            catch
            {
                _scheduler.Dispose();
                throw;
            }
        }

        public ModuleBridge Bridge { get; }

        /// <summary>
        /// Starts the controller. The bridge has its controller and its start-up window before this
        /// returns, so no SIMPL+ input can arrive before the controller exists.
        /// </summary>
        public void Start()
        {
            lock (_lock)
            {
                if (_disposed || _started) return;
                _started = true;
                Bridge.Controller = _controller;
                Bridge.Started();
                _controller.Start();
            }
        }

        /// <summary>Stops the controller (closing its sockets), waits up to 1 s for that, then ends the scheduler.</summary>
        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            bool stopped = false;
            if (_started)
            {
                using (var done = new ManualResetEventSlim())
                {
                    _controller.Stop();
                    _scheduler.Post(done.Set);
                    stopped = done.Wait(StopWait);
                }
            }
            else stopped = true;
            if (stopped) _scheduler.Dispose();
            else
            {
                // The scheduler thread is stuck in something long: do not hold program shutdown for it.
                var scheduler = _scheduler;
                ThreadPool.QueueUserWorkItem(_ => scheduler.Dispose());
            }
        }
    }
}
