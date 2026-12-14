using System;

namespace AppleTvIp.Core.Platform
{
    /// <summary>
    /// One module's log, with its <see cref="ILog.Error"/> lines rate-limited: at most
    /// <see cref="MaxErrors"/> in an hour, then one line saying further errors are suppressed, so a
    /// peer that makes the module fail every few seconds cannot flood the processor's error log.
    /// Debug lines pass unchanged (the console sees every failure while Debug is on).
    /// </summary>
    public sealed class ErrorLimitedLog : ILog
    {
        public const int MaxErrors = 5;
        public static readonly TimeSpan Window = TimeSpan.FromHours(1);
        public const string SuppressedText = "further errors are suppressed for up to an hour (turn Debug on to see them)";

        private readonly ILog _inner;
        private readonly Func<DateTime> _utcNow;
        private readonly object _lock = new object();
        private bool _windowOpen;
        private DateTime _windowStart;
        private int _count;

        /// <param name="utcNow">The clock (a test replaces it); null means the system clock.</param>
        public ErrorLimitedLog(ILog inner, Func<DateTime> utcNow = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public void Debug(string message) => _inner.Debug(message);

        public void Error(string message)
        {
            string line;
            lock (_lock)
            {
                DateTime now = _utcNow();
                if (!_windowOpen || now - _windowStart >= Window || now < _windowStart)
                {
                    _windowOpen = true;
                    _windowStart = now;
                    _count = 0;
                }
                _count++;
                if (_count <= MaxErrors) line = message;
                else if (_count == MaxErrors + 1) line = SuppressedText;
                else return;
            }
            _inner.Error(line);
        }
    }

    /// <summary>How an unexpected exception is written to the error log: one line, short.</summary>
    internal static class ErrorText
    {
        private const int MaxLength = 300;

        /// <summary>
        /// "Type: message (at the throwing frame)". Exception messages in Core never carry
        /// credentials (credential parse errors name only the field), so this is safe to log.
        /// </summary>
        public static string Describe(Exception e)
        {
            if (e == null) return "";
            string text = e.GetType().Name + ": " + e.Message;
            string trace = e.StackTrace;
            if (!string.IsNullOrEmpty(trace))
            {
                int end = trace.IndexOf('\n');
                text += " (" + (end >= 0 ? trace.Substring(0, end) : trace).Trim() + ")";
            }
            text = text.Replace('\r', ' ').Replace('\n', ' ');
            return text.Length <= MaxLength ? text : text.Substring(0, MaxLength) + "...";
        }
    }
}
