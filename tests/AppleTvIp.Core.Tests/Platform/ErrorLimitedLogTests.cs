using AppleTvIp.Core.Platform;
using AppleTvIp.Core.Tests.Fakes;

namespace AppleTvIp.Core.Tests.Platform;

public class ErrorLimitedLogTests
{
    [Fact]
    public void Five_errors_an_hour_then_one_line_saying_the_rest_are_suppressed()
    {
        var inner = new ListLog();
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var log = new ErrorLimitedLog(inner, () => now);

        for (int i = 1; i <= 9; i++)
        {
            log.Error("error " + i);
            now = now.AddMinutes(1);
        }
        Assert.Equal(new[] { "error 1", "error 2", "error 3", "error 4", "error 5", ErrorLimitedLog.SuppressedText }, inner.Errors);

        // An hour after the first error the limit starts again.
        now = new DateTime(2026, 12, 13, 13, 0, 0, DateTimeKind.Utc);
        log.Error("error 10");
        Assert.Equal("error 10", inner.Errors.Last());
        Assert.Equal(7, inner.Errors.Count);
    }

    [Fact]
    public void Debug_lines_are_not_limited()
    {
        var inner = new ListLog();
        var log = new ErrorLimitedLog(inner);
        for (int i = 0; i < 20; i++) log.Debug("line " + i);
        Assert.Equal(20, inner.Lines.Count);
        Assert.Empty(inner.Errors);
    }
}
