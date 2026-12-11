namespace AppleTvIp.Core.Platform
{
    public sealed class PlatformServices
    {
        public IScheduler Scheduler;
        public ITcpConnector Tcp;
        public IUdpFactory Udp;
        public IFileStore Files;
        public ILog Log;
        public IRandomSource Random;
    }
}
