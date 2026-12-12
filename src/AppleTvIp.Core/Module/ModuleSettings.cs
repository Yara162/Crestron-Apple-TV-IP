namespace AppleTvIp.Core.Module
{
    /// <summary>The module parameters (IP_Address, Device_Name, Now_Playing, Debug).</summary>
    public sealed class ModuleSettings
    {
        public string IpAddress = "", DeviceName = "";
        public bool NowPlaying, Debug;
    }
}
