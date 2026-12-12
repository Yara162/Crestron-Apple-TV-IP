namespace AppleTvIp.Core.Controller
{
    /// <summary>
    /// What is playing, formatted for the outputs: texts are "" when unknown; the clock texts are
    /// m:ss (h:mm:ss from an hour); <see cref="Position"/> and <see cref="Duration"/> are whole
    /// seconds; <see cref="Progress"/> runs 0–65535 over the duration; <see cref="RepeatState"/> is
    /// 0 off, 1 one, 2 all; <see cref="Shuffle"/> is on for Albums or Songs.
    /// </summary>
    public sealed class NowPlayingView
    {
        public string App = "", Title = "", Artist = "", Album = "", Genre = "", State = "", PositionText = "", DurationText = "";
        public bool Playing;
        public int Position, Duration, Progress, RepeatState;
        public bool Shuffle, CanSeek;

        internal bool SameAs(NowPlayingView o) =>
            o != null && App == o.App && Title == o.Title && Artist == o.Artist && Album == o.Album && Genre == o.Genre
            && State == o.State && PositionText == o.PositionText && DurationText == o.DurationText && Playing == o.Playing
            && Position == o.Position && Duration == o.Duration && Progress == o.Progress && RepeatState == o.RepeatState
            && Shuffle == o.Shuffle && CanSeek == o.CanSeek;
    }
}
