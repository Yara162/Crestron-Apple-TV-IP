using AppleTvIp.Core.Platform;
using Crestron.SimplSharp;

namespace AppleTvIp.Simpl
{
    /// <summary>
    /// The controller's log lines go to the console while Debug is on, prefixed with the module's
    /// address or name. Unexpected exceptions go to the error log with the same prefix (Core's
    /// ErrorLimitedLog, which ModuleHost puts in front of this, rate-limits them).
    /// </summary>
    internal sealed class CrestronLog : ILog
    {
        private readonly string _prefix;
        private readonly bool _debug;

        public CrestronLog(string label, bool debug)
        {
            _prefix = "AppleTV-IP[" + label + "]: ";
            _debug = debug;
        }

        public void Debug(string message)
        {
            if (_debug) CrestronConsole.PrintLine(_prefix + message);
        }

        public void Error(string message)
        {
            ErrorLog.Error(_prefix + message);
        }
    }
}
