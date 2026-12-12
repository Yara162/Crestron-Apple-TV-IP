using AppleTvIp.Core.Platform;
using Crestron.SimplSharp;

namespace AppleTvIp.Simpl
{
    /// <summary>
    /// The controller's log lines go to the console while Debug is on, prefixed with the module's
    /// address or name. The error log is not used for them.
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
    }
}
