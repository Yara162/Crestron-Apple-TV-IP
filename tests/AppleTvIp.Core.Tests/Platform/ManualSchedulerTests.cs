using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Platform;

public class ManualSchedulerTests
{
    [Fact]
    public void Advance_runs_due_timers_in_time_order()
    {
        var scheduler = new ManualScheduler();
        var order = new List<string>();
        scheduler.After(TimeSpan.FromSeconds(3), () => order.Add("c"));
        scheduler.After(TimeSpan.FromSeconds(1), () => order.Add("a"));
        var cancelled = scheduler.After(TimeSpan.FromSeconds(2), () => order.Add("x"));
        scheduler.After(TimeSpan.FromSeconds(2), () => order.Add("b"));
        cancelled.Cancel();
        scheduler.After(TimeSpan.FromSeconds(10), () => order.Add("late"));

        scheduler.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { "a", "b", "c" }, order);
        Assert.Equal(TimeSpan.FromSeconds(5), scheduler.Now);
    }

    [Fact]
    public void RunUntil_stops_when_the_condition_holds()
    {
        var scheduler = new ManualScheduler();
        var ticks = 0;
        void Tick()
        {
            ticks++;
            scheduler.After(TimeSpan.FromSeconds(1), Tick);
        }
        scheduler.After(TimeSpan.FromSeconds(1), Tick);

        Assert.True(scheduler.RunUntil(() => ticks == 3, TimeSpan.FromSeconds(60)));
        Assert.Equal(3, ticks);
        Assert.Equal(TimeSpan.FromSeconds(3), scheduler.Now);
        Assert.False(scheduler.RunUntil(() => ticks == 100, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Posts_run_on_RunPending_and_background_work_posts_its_result()
    {
        var scheduler = new ManualScheduler();
        var got = 0;
        scheduler.RunInBackground(() => 7, v => got = v, _ => { });
        Assert.Equal(0, got);
        scheduler.RunPending();
        Assert.Equal(7, got);
    }
}
