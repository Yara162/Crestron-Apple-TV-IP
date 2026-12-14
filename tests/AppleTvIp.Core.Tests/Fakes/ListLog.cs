using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class ListLog : ILog
{
    public List<string> Lines { get; } = new();

    /// <summary>The <see cref="Error"/> lines, in order.</summary>
    public List<string> Errors { get; } = new();

    public void Debug(string message)
    {
        lock (Lines)
        {
            Lines.Add(message);
        }
    }

    public void Error(string message)
    {
        lock (Errors)
        {
            Errors.Add(message);
        }
    }

    /// <summary>A copy of <see cref="Errors"/>, taken under the lock.</summary>
    public List<string> ErrorLines()
    {
        lock (Errors)
        {
            return Errors.ToList();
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
