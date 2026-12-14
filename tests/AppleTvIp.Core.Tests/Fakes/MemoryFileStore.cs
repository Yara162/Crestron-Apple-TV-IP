using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

/// <summary>
/// Files in memory. Safe to share between modules on different scheduler threads (as the real
/// folder is): every call locks <see cref="Files"/>, so a test reading it from another thread
/// should lock it too.
/// </summary>
public sealed class MemoryFileStore : IFileStore
{
    public Dictionary<string, string> Files { get; } = new();

    /// <summary>The name of every file written or deleted, in order.</summary>
    public List<string> Writes { get; } = new();

    public bool FailReads { get; set; }
    public bool FailWrites { get; set; }

    public string Read(string name)
    {
        lock (Files)
        {
            if (FailReads)
            {
                throw new IOException("read failed: " + name);
            }
            return Files.TryGetValue(name, out var text) ? text : null;
        }
    }

    public void Write(string name, string text)
    {
        lock (Files)
        {
            if (FailWrites)
            {
                throw new IOException("write failed: " + name);
            }
            Writes.Add(name);
            Files[name] = text;
        }
    }

    public void Delete(string name)
    {
        lock (Files)
        {
            if (FailWrites)
            {
                throw new IOException("delete failed: " + name);
            }
            Writes.Add(name);
            Files.Remove(name);
        }
    }

    /// <summary>A copy of the file names, taken under the lock.</summary>
    public List<string> Names()
    {
        lock (Files)
        {
            return Files.Keys.ToList();
        }
    }
}
