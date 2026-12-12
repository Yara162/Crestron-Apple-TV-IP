namespace AppleTvIp.Core.Controller
{
    /// <summary>The module parameters (read once by <see cref="AppleTvController"/>'s constructor).</summary>
    public sealed class ControllerOptions
    {
        /// <summary>The Apple TV's address; blank finds it by <see cref="DeviceName"/>.</summary>
        public string IpAddress = "";
        /// <summary>The Apple TV's name, used when <see cref="IpAddress"/> is blank (blank: the first found).</summary>
        public string DeviceName = "";
        public int AppSlots = 50;
        public int MdnsPort = 5353;
        /// <summary>Now Playing over AirPlay 2: pairing takes two PINs, and an AirPlay session runs beside Companion.</summary>
        public bool NowPlaying;
        /// <summary>The Apple TV's AirPlay port (settable for tests).</summary>
        public int AirPlayPort = AirPlay.AirPlayConnection.DefaultPort;
    }
}
