namespace AppleTvIp.Core.Module
{
    /// <summary>
    /// The numeric ids of the module's joins. The names and meanings are the design spec's join list
    /// ("Module interface"); the numbers exist only between the bridge and the SIMPL+ file. Digital,
    /// analog and string ids are separate number spaces. "In*" ids are inputs (SIMPL+ to the
    /// controller); the others are outputs.
    /// </summary>
    public static class Joins
    {
        /// <summary>The number of app slots (App_Launch, App_Slot$, App_Name$, Installed_App$).</summary>
        public const int AppSlotCount = 50;

        // ---------------------------------------------------------------- digital outputs
        public const ushort Connected = 1;
        public const ushort PinNeeded = 2;
        public const ushort AvailPlay = 10;
        public const ushort AvailPause = 11;
        public const ushort AvailNext = 12;
        public const ushort AvailPrevious = 13;
        public const ushort AvailFastForward = 14;
        public const ushort AvailRewind = 15;
        public const ushort AvailVolume = 16;
        public const ushort AvailSkipForward = 17;
        public const ushort AvailSkipBack = 18;
        public const ushort KeyboardActive = 20;
        public const ushort NpConnected = 30;
        public const ushort NpPlaying = 31;
        public const ushort NpShuffleOn = 32;

        // ---------------------------------------------------------------- analog outputs
        public const ushort StatusCode = 1;
        public const ushort AppCount = 2;
        public const ushort NpPosition = 10;
        public const ushort NpDuration = 11;
        public const ushort NpProgress = 12;
        public const ushort NpRepeatState = 13;

        // ---------------------------------------------------------------- string outputs
        public const ushort Status = 1;
        public const ushort CredentialsOut = 2;
        public const ushort AirPlayCredentialsOut = 3;
        public const ushort DeviceNameOut = 4;
        public const ushort KeyboardText = 5;
        public const ushort NpStatus = 10;
        public const ushort NpApp = 11;
        public const ushort NpTitle = 12;
        public const ushort NpArtist = 13;
        public const ushort NpAlbum = 14;
        public const ushort NpGenre = 15;
        public const ushort NpState = 16;
        public const ushort NpPositionText = 17;
        public const ushort NpDurationText = 18;
        /// <summary>App_Name$[n] is <c>AppNameBase + n</c>, n = 1..50.</summary>
        public const ushort AppNameBase = 100;
        /// <summary>Installed_App$[n] is <c>InstalledAppBase + n</c>, n = 1..50.</summary>
        public const ushort InstalledAppBase = 200;

        // ---------------------------------------------------------------- digital inputs
        public const ushort InPair = 1;
        public const ushort InUnpair = 2;
        // Held keys: press on rise, release on fall.
        public const ushort InKeyUp = 10;
        public const ushort InKeyDown = 11;
        public const ushort InKeyLeft = 12;
        public const ushort InKeyRight = 13;
        public const ushort InKeySelect = 14;
        public const ushort InKeyMenu = 15;
        public const ushort InKeyHome = 16;
        public const ushort InKeyPlayPause = 17;
        public const ushort InKeyVolumeUp = 18;
        public const ushort InKeyVolumeDown = 19;
        public const ushort InKeyRewind = 20;
        public const ushort InKeyFastForward = 21;
        public const ushort InPrevious = 30;
        public const ushort InNext = 31;
        public const ushort InSkipBack = 32;
        public const ushort InSkipForward = 33;
        public const ushort InKeyboardBackspace = 40;
        public const ushort InKeyboardClear = 41;
        public const ushort InRefreshApps = 50;
        public const ushort InNpPlayPause = 60;
        public const ushort InNpPrevious = 61;
        public const ushort InNpNext = 62;
        public const ushort InNpRepeat = 63;
        public const ushort InNpShuffle = 64;
        /// <summary>App_Launch[n] is <c>InAppLaunchBase + n</c>, n = 1..50.</summary>
        public const ushort InAppLaunchBase = 100;

        // ---------------------------------------------------------------- analog inputs
        public const ushort InNpSeek = 1;
        public const ushort InNpSeekProgress = 2;

        // ---------------------------------------------------------------- string inputs
        public const ushort InPin = 1;
        public const ushort InCredentials = 2;
        public const ushort InAirPlayCredentials = 3;
        public const ushort InKeyboardSet = 4;
        public const ushort InKeyboardAppend = 5;
        /// <summary>App_Slot$[n] is <c>InAppSlotBase + n</c>, n = 1..50.</summary>
        public const ushort InAppSlotBase = 100;
    }
}
