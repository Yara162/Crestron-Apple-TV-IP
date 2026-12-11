using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Tests.Fakes;

public sealed class QueueRandom : IRandomSource
{
    private readonly Queue<byte[]> _queue = new();

    public QueueRandom(params byte[][] values)
    {
        foreach (var value in values)
        {
            _queue.Enqueue(value);
        }
    }

    public void Enqueue(byte[] value) => _queue.Enqueue(value);

    public byte[] Bytes(int count)
    {
        if (_queue.Count == 0)
        {
            throw new InvalidOperationException("QueueRandom is empty (asked for " + count + " bytes)");
        }
        var next = _queue.Dequeue();
        if (next.Length != count)
        {
            throw new InvalidOperationException("QueueRandom: asked for " + count + " bytes, queued " + next.Length);
        }
        return next;
    }
}
