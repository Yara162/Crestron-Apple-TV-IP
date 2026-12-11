using System;
using System.Collections.Concurrent;
using System.Threading;

namespace AppleTvIp.Core.Platform
{
    /// <summary>One dedicated thread draining a queue; replaces the Lua worker's instruction-budget slicing.</summary>
    public sealed class SerialScheduler : IScheduler, IDisposable
    {
        private readonly ILog _log;
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _thread;

        public SerialScheduler(ILog log)
        {
            _log = log;
            _thread = new Thread(Drain) { IsBackground = true, Name = "AppleTvIp.Scheduler" };
            _thread.Start();
        }

        public void Post(Action action)
        {
            try
            {
                _queue.Add(action);
            }
            catch (InvalidOperationException)
            {
                // Disposed: drop the action.
            }
        }

        public ICancelable After(TimeSpan delay, Action action)
        {
            var timer = new TimerHandle();
            timer.Timer = new Timer(_ =>
            {
                timer.Timer.Dispose();
                Post(action);
            }, null, delay, Timeout.InfiniteTimeSpan);
            return timer;
        }

        public void RunInBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                T result;
                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    Post(() => failed(ex));
                    return;
                }
                Post(() => done(result));
            });
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            if (Thread.CurrentThread != _thread)
            {
                _thread.Join();
            }
        }

        private void Drain()
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _log.Debug("scheduler: task failed: " + ex.Message);
                }
            }
        }

        private sealed class TimerHandle : ICancelable
        {
            public Timer Timer;

            public void Cancel()
            {
                Timer.Dispose();
            }
        }
    }
}
