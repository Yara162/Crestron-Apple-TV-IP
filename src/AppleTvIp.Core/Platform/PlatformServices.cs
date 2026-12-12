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
        /// <summary>The time now as Unix seconds (for the Now Playing position); null means the system clock.</summary>
        public System.Func<double> UnixNow;
    }
}
