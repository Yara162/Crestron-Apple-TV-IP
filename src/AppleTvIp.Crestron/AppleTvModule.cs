using System;
using AppleTvIp.Core.Module;
using AppleTvIp.Core.Platform;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronIO;

namespace AppleTvIp.Simpl
{
    public delegate void DigitalOutput(ushort id, ushort value);
    public delegate void AnalogOutput(ushort id, ushort value);
    public delegate void TextOutput(ushort id, SimplSharpString value);

    /// <summary>
    /// The class a SIMPL+ module instantiates (one per Apple TV). Thin on purpose: it forwards to
    /// <see cref="ModuleHost"/> (AppleTvIp.Core), which holds every behaviour that can be tested off
    /// the processor. No public method throws into SIMPL+.
    /// </summary>
    public class AppleTvModule
    {
        internal const string Version = "1.0.0";

        private readonly object _lock = new object();
        private ModuleHost _host;
        private bool _stopHooked;

        public DigitalOutput OnDigital { get; set; }
        public AnalogOutput OnAnalog { get; set; }
        public TextOutput OnText { get; set; }

        public AppleTvModule()
        {
        }

        /// <summary>
        /// Builds and starts the module. When this returns the controller exists, so inputs that
        /// SIMPL+ raises right afterwards are not lost.
        /// </summary>
        public void Initialize(string ipAddress, string deviceName, ushort nowPlaying, ushort debug)
        {
            try
            {
                lock (_lock)
                {
                    if (_host != null) return;
                    var settings = new ModuleSettings
                    {
                        IpAddress = (ipAddress ?? "").Trim(),
                        DeviceName = (deviceName ?? "").Trim(),
                        NowPlaying = nowPlaying != 0,
                        Debug = debug != 0,
                    };
                    string label = settings.IpAddress.Length > 0 ? settings.IpAddress
                        : settings.DeviceName.Length > 0 ? settings.DeviceName : "?";
                    string directory = StoragePath.Resolve(Directory.GetApplicationRootDirectory());
                    var host = new ModuleHost(settings, new Sink(this), new CrestronLog(label, settings.Debug),
                        new DirectoryFileStore(directory));
                    _host = host;
                    if (!_stopHooked)
                    {
                        _stopHooked = true;
                        CrestronEnvironment.ProgramStatusEventHandler += OnProgramStatus;
                    }
                    host.Start();
                    ErrorLog.Notice("AppleTV-IP[" + label + "]: module " + Version + " started");
                }
            }
            catch (Exception e)
            {
                Fail("Initialize", e);
            }
        }

        public void Digital(ushort id, ushort value)
        {
            try { Host?.Bridge.DigitalIn(id, value != 0); }
            catch (Exception e) { Fail("Digital " + id, e); }
        }

        public void Analog(ushort id, ushort value)
        {
            try { Host?.Bridge.AnalogIn(id, value); }
            catch (Exception e) { Fail("Analog " + id, e); }
        }

        public void Text(ushort id, string value)
        {
            try { Host?.Bridge.TextIn(id, value); }
            catch (Exception e) { Fail("Text " + id, e); } // the message never includes the text: it may be credentials
        }

        private ModuleHost Host
        {
            get { lock (_lock) return _host; }
        }

        private void OnProgramStatus(eProgramStatusEventType type)
        {
            if (type != eProgramStatusEventType.Stopping) return;
            try
            {
                ModuleHost host;
                lock (_lock)
                {
                    host = _host;
                    _host = null;
                }
                host?.Dispose();
            }
            catch (Exception e)
            {
                Fail("Stopping", e);
            }
        }

        private static void Fail(string where, Exception e)
        {
            try { ErrorLog.Error("AppleTV-IP: " + where + " failed: " + e.GetType().Name + ": " + e.Message); }
            catch { /* nothing may escape into SIMPL+ */ }
        }

        /// <summary>The bridge's outputs, forwarded to the SIMPL+ delegates (on the scheduler thread).</summary>
        private sealed class Sink : IJoinSink
        {
            private readonly AppleTvModule _module;
            public Sink(AppleTvModule module) { _module = module; }

            public void Digital(ushort id, bool value)
            {
                try { _module.OnDigital?.Invoke(id, (ushort)(value ? 1 : 0)); }
                catch (Exception e) { Fail("OnDigital " + id, e); }
            }

            public void Analog(ushort id, ushort value)
            {
                try { _module.OnAnalog?.Invoke(id, value); }
                catch (Exception e) { Fail("OnAnalog " + id, e); }
            }

            public void Text(ushort id, string value)
            {
                try { _module.OnText?.Invoke(id, new SimplSharpString(value)); }
                catch (Exception e) { Fail("OnText " + id, e); }
            }
        }
    }
}
