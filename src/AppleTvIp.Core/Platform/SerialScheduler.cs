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
        private readonly ConcurrentDictionary<TimerHandle, bool> _live = new ConcurrentDictionary<TimerHandle, bool>();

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
            var handle = new TimerHandle(_live);
            // Created disarmed so the field is assigned before the callback can possibly run.
            // _live keeps the timer rooted until it fires or is cancelled.
            var timer = new Timer(_ =>
            {
                handle.Cancel();
                Post(action);
            }, null, Timeout.Infinite, Timeout.Infinite);
            handle.Timer = timer;
            _live[handle] = true;
            timer.Change(delay, Timeout.InfiniteTimeSpan);
            return handle;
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
                    // A failing log must not kill the drain thread (it would end the process).
                    try { _log.Debug("scheduler: task failed: " + ex); }
                    catch { }
                    try { _log.Error("scheduler: task failed: " + ErrorText.Describe(ex)); }
                    catch { }
                }
            }
        }

        private sealed class TimerHandle : ICancelable
        {
            private readonly ConcurrentDictionary<TimerHandle, bool> _live;

            public TimerHandle(ConcurrentDictionary<TimerHandle, bool> live)
            {
                _live = live;
            }

            public Timer Timer;

            public void Cancel()
            {
                bool ignored;
                _live.TryRemove(this, out ignored);
                Timer.Dispose();
            }
        }
    }
}
