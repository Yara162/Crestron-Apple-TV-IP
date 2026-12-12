namespace AppleTvIp.Core.AirPlay
{
    /// <summary>The now-playing model of the active MRP client and player; absent values are null.</summary>
    public sealed class NowPlaying
    {
        public string App, Bundle, Title, Artist, Album, Genre, Series;
        public int? State, RepeatMode, ShuffleMode;
        public double? Duration, Elapsed, Timestamp, Rate;
        public bool CanToggle, CanNext, CanPrevious, CanSeek, CanRepeat, CanShuffle;
    }
}
