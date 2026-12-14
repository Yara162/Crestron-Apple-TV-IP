namespace AppleTvIp.Core.Tests;

/// <summary>
/// Test classes that open real sockets. SocketTests checks the process-wide
/// SocketTcpConnector/SocketUdpFactory.ActiveThreads counters exactly, so nothing else that opens
/// a real socket may run beside it: this collection runs on its own, after the parallel ones.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealSocketsCollection
{
    public const string Name = "Real sockets";
}
