using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class MemoryFileStore : IFileStore
{
    public Dictionary<string, string> Files { get; } = new();
    public bool FailReads { get; set; }
    public bool FailWrites { get; set; }

    public string Read(string name)
    {
        if (FailReads)
        {
            throw new IOException("read failed: " + name);
        }
        return Files.TryGetValue(name, out var text) ? text : null;
    }

    public void Write(string name, string text)
    {
        if (FailWrites)
        {
            throw new IOException("write failed: " + name);
        }
        Files[name] = text;
    }

    public void Delete(string name)
    {
        if (FailWrites)
        {
            throw new IOException("delete failed: " + name);
        }
        Files.Remove(name);
    }
}
