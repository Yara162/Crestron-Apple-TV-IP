using System.Collections.Generic;

namespace AppleTvIp.Core.Controller
{
    /// <summary>The controller's outputs. Every call is made on the scheduler thread.</summary>
    public interface IControllerView
    {
        void Status(StatusCode code, string text);
        void Connected(bool on);
        void DeviceName(string name);
        /// <summary>The credential string in use ("" when unpaired).</summary>
        void Credentials(string text);
        /// <summary>The Apple TV is showing a PIN and waits for <see cref="AppleTvController.SubmitPin"/>.</summary>
        void PinNeeded(bool on);
        void Availability(MediaFlags flags);
        /// <summary>A null text means unchanged.</summary>
        void Keyboard(bool active, string text);
        /// <summary>1-based; an empty name means an empty slot.</summary>
        void AppSlot(int slot, string name);
        /// <summary>Installed app labels in pre-fill order, capped at <see cref="ControllerOptions.AppSlots"/>.</summary>
        void InstalledApps(IReadOnlyList<string> names);
        /// <summary>The number of installed apps, uncapped (sent with <see cref="InstalledApps"/>).</summary>
        void AppCount(int installed);
        /// <summary>The AirPlay credential string in use ("" when not paired for Now Playing).</summary>
        void AirPlayCredentials(string text);
        /// <summary>The AirPlay (Now Playing) session is up.</summary>
        void NowPlayingConnected(bool on);
        void NowPlayingStatus(string text);
        /// <summary>What is playing, already formatted; a new object on each call.</summary>
        void NowPlaying(NowPlayingView view);
    }
}
