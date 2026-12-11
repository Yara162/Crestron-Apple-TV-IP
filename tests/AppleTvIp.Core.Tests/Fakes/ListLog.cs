using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class ListLog : ILog
{
    public List<string> Lines { get; } = new();

    public void Debug(string message)
    {
        lock (Lines)
        {
            Lines.Add(message);
        }
    }

    public bool Has(string substring)
    {
        lock (Lines)
        {
            return Lines.Any(l => l.Contains(substring));
        }
    }
}
