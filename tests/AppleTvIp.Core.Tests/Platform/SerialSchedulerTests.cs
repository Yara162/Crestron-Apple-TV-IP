using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Platform;

public class SerialSchedulerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public void Posted_actions_run_in_order_on_one_thread()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var seen = new List<(int Index, int Thread)>();
        using var done = new ManualResetEventSlim();
        for (var i = 0; i < 1000; i++)
        {
            var index = i;
            scheduler.Post(() =>
            {
                seen.Add((index, Environment.CurrentManagedThreadId));
                if (index == 999) done.Set();
            });
        }

        Assert.True(done.Wait(Wait));
        Assert.Equal(Enumerable.Range(0, 1000), seen.Select(s => s.Index));
        Assert.Single(seen.Select(s => s.Thread).Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, seen[0].Thread);
    }

    [Fact]
    public void After_runs_once_after_the_delay()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var count = 0;
        using var fired = new ManualResetEventSlim();
        var start = DateTime.UtcNow;
        DateTime? at = null;
        scheduler.After(TimeSpan.FromMilliseconds(100), () =>
        {
            at = DateTime.UtcNow;
            count++;
            fired.Set();
        });

        Assert.True(fired.Wait(Wait));
        Thread.Sleep(250);
        Assert.Equal(1, count);
        Assert.True(at.Value - start >= TimeSpan.FromMilliseconds(95));
    }

    [Fact]
    public void Cancel_stops_a_pending_After()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        var fired = false;
        var handle = scheduler.After(TimeSpan.FromMilliseconds(100), () => fired = true);
        handle.Cancel();

        Thread.Sleep(300);
        using var barrier = new ManualResetEventSlim();
        scheduler.Post(barrier.Set);
        Assert.True(barrier.Wait(Wait));
        Assert.False(fired);
    }

    [Fact]
    public void Background_result_is_posted_back_to_the_scheduler_thread()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        int schedulerThread = 0, workThread = 0, doneThread = 0;
        using var posted = new ManualResetEventSlim();
        scheduler.Post(() =>
        {
            schedulerThread = Environment.CurrentManagedThreadId;
            posted.Set();
        });
        Assert.True(posted.Wait(Wait));

        var result = 0;
        using var done = new ManualResetEventSlim();
        scheduler.RunInBackground(
            () =>
            {
                workThread = Environment.CurrentManagedThreadId;
                return 42;
            },
            value =>
            {
                result = value;
                doneThread = Environment.CurrentManagedThreadId;
                done.Set();
            },
            _ => done.Set());

        Assert.True(done.Wait(Wait));
        Assert.Equal(42, result);
        Assert.NotEqual(schedulerThread, workThread);
        Assert.Equal(schedulerThread, doneThread);
    }

    [Fact]
    public void Background_failure_is_posted_back_to_failed()
    {
        using var scheduler = new SerialScheduler(new ListLog());
        Exception error = null;
        using var done = new ManualResetEventSlim();
        scheduler.RunInBackground<int>(
            () => throw new InvalidOperationException("boom"),
            _ => done.Set(),
            ex =>
            {
                error = ex;
                done.Set();
            });

        Assert.True(done.Wait(Wait));
        Assert.Equal("boom", error.Message);
    }

    [Fact]
    public void A_throwing_action_is_logged_and_the_queue_continues()
    {
        var log = new ListLog();
        using var scheduler = new SerialScheduler(log);
        using var done = new ManualResetEventSlim();
        scheduler.Post(() => throw new InvalidOperationException("kaput"));
        scheduler.Post(done.Set);

        Assert.True(done.Wait(Wait));
        Assert.True(log.Has("kaput"));
    }

    [Fact]
    public void After_with_zero_delay_fires_every_time_without_crashing()
    {
        var log = new ListLog();
        using var scheduler = new SerialScheduler(log);
        var count = 0;
        using var done = new ManualResetEventSlim();
        const int total = 2000;
        for (var i = 0; i < total; i++)
        {
            scheduler.After(TimeSpan.Zero, () =>
            {
                if (++count == total) done.Set();
            });
        }

        Assert.True(done.Wait(Wait));
        Assert.Equal(total, count);
    }

    private sealed class ThrowingLog : ILog
    {
        public void Debug(string message) => throw new InvalidOperationException("log failed");
        public void Error(string message) => throw new InvalidOperationException("log failed");
    }

    [Fact]
    public void A_throwing_action_reaches_the_error_log()
    {
        var log = new ListLog();
        using var scheduler = new SerialScheduler(log);
        using var done = new ManualResetEventSlim();
        scheduler.Post(() => throw new InvalidOperationException("boom"));
        scheduler.Post(done.Set);
        Assert.True(done.Wait(Wait));
        var error = Assert.Single(log.ErrorLines());
        Assert.StartsWith("scheduler: task failed: InvalidOperationException: boom", error);
    }

    [Fact]
    public void A_throwing_action_and_a_throwing_log_do_not_stop_the_queue()
    {
        using var scheduler = new SerialScheduler(new ThrowingLog());
        using var done = new ManualResetEventSlim();
        scheduler.Post(() => throw new InvalidOperationException("boom"));
        scheduler.Post(done.Set);
        Assert.True(done.Wait(Wait));
    }
}
