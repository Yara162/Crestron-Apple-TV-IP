using System;

namespace AppleTvIp.Core.Controller
{
    /// <summary>The Q-SYS status codes.</summary>
    public enum StatusCode
    {
        Ok = 0,
        Compromised = 1,
        Fault = 2,
        NotPresent = 3,
        Missing = 4,
        Initializing = 5,
    }

    /// <summary>Media control flags from the Apple TV's _iMC event (pyatv MediaControlFlags).</summary>
    [Flags]
    public enum MediaFlags
    {
        None = 0,
        Play = 0x1,
        Pause = 0x2,
        Next = 0x4,
        Previous = 0x8,
        FastForward = 0x10,
        Rewind = 0x20,
        Volume = 0x100,
        SkipForward = 0x200,
        SkipBackward = 0x400,
        /// <summary>Every defined bit; anything else in _mcF is masked off.</summary>
        All = Play | Pause | Next | Previous | FastForward | Rewind | Volume | SkipForward | SkipBackward,
    }

    /// <summary>Companion HID buttons (_hidC codes).</summary>
    public enum RemoteKey
    {
        Up = 1,
        Down = 2,
        Left = 3,
        Right = 4,
        Menu = 5,
        Select = 6,
        Home = 7,
        VolumeUp = 8,
        VolumeDown = 9,
        PlayPause = 14,
    }
}
