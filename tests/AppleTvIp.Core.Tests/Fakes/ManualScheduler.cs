using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

/// <summary>Virtual-time scheduler: nothing runs until RunPending/Advance/RunUntil is called.</summary>
public sealed class ManualScheduler : IScheduler
{
    private readonly Queue<Action> _posts = new();
    private readonly List<Timer> _timers = new();
    private long _seq;

    public TimeSpan Now { get; private set; }

    public void Post(Action action) => _posts.Enqueue(action);

    public ICancelable After(TimeSpan delay, Action action)
    {
        var timer = new Timer { Due = Now + delay, Seq = _seq++, Action = action };
        _timers.Add(timer);
        return timer;
    }

    public void RunInBackground<T>(Func<T> work, Action<T> done, Action<Exception> failed)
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
    }

    /// <summary>The number of timers still to fire within <paramref name="span"/> from now.</summary>
    public int PendingWithin(TimeSpan span) => _timers.Count(t => !t.Canceled && t.Due <= Now + span);

    public void RunPending()
    {
        while (_posts.Count > 0)
        {
            _posts.Dequeue()();
        }
    }

    public void Advance(TimeSpan by)
    {
        var target = Now + by;
        RunPending();
        while (NextDue(target) is { } timer)
        {
            _timers.Remove(timer);
            Now = timer.Due;
            Post(timer.Action);
            RunPending();
        }
        Now = target;
    }

    public bool RunUntil(Func<bool> cond, TimeSpan limit)
    {
        var target = Now + limit;
        RunPending();
        while (!cond() && NextDue(target) is { } timer)
        {
            _timers.Remove(timer);
            Now = timer.Due;
            Post(timer.Action);
            RunPending();
        }
        return cond();
    }

    private Timer NextDue(TimeSpan target) =>
        _timers.Where(t => !t.Canceled && t.Due <= target).OrderBy(t => t.Due).ThenBy(t => t.Seq).FirstOrDefault();

    private sealed class Timer : ICancelable
    {
        public TimeSpan Due;
        public long Seq;
        public Action Action = null;
        public bool Canceled;

        public void Cancel() => Canceled = true;
    }
}
