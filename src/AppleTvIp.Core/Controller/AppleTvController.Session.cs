using System;
using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Controller
{
    // The encrypted session: the startup requests and incoming session frames.
    public sealed partial class AppleTvController
    {
        private Session _session;

        private sealed class StartupStep
        {
            public string Name;
            public OpackDict Content;
            public bool Optional;
        }

        /// <summary>Runs the startup requests one after another, as pyatv does, then reports Connected.</summary>
        private void StartSession(Credentials creds)
        {
            _state = State.Starting;
            var session = new Session(_verify.OutKey, _verify.InKey, Write);
            _session = session;
            OnSessionCreated(session);
            int g = _generation;

            var steps = new[]
            {
                new StartupStep { Name = "_systemInfo", Content = SystemInfo(creds) },
                new StartupStep
                {
                    Name = "_touchStart",
                    Content = Dict("_height", 1000.0, "_tFl", 0L, "_width", 1000.0),
                },
                new StartupStep
                {
                    Name = "_sessionStart",
                    Content = Dict("_srvT", "com.apple.tvremoteservices", "_sid", (long)LittleEndianUInt32(_random.Bytes(4))),
                },
                new StartupStep { Name = "TVRCSessionStart", Content = Dict("ProtocolVersionKey", "1.2"), Optional = true },
                new StartupStep { Name = "_tiStart", Content = new OpackDict(), Optional = true },
            };

            int i = -1;
            Action next = null;
            next = () =>
            {
                if (g != _generation) return;
                i++;
                if (i == steps.Length)
                {
                    session.Event("_interest", Dict("_regEvents", new OpackArray { "_iMC" }));
                    SessionReady();
                    return;
                }
                var step = steps[i];
                bool answered = false;
                ICancelable timeout = null;
                session.Request(step.Name, step.Content, (reply, err) =>
                {
                    answered = true;
                    timeout?.Cancel();
                    if (g != _generation) return;
                    if (err != null && !step.Optional)
                    {
                        Fail(step.Name + " failed: " + err, true);
                        return;
                    }
                    if (err != null) Log(step.Name + " not supported: " + err);
                    next();
                });
                timeout = After(RequestTimeout, "request timeout", () =>
                {
                    if (!answered) Fail(step.Name + " timed out", true);
                });
            };
            next();
        }

        private void SessionReady()
        {
            _state = State.Ready;
            _unstable = true;
            // Only a session that stays up for 30 s resets the backoff (a drop bumps the generation).
            After(TimeSpan.FromSeconds(30), "stable", () =>
            {
                if (_state != State.Ready) return;
                _attempt = 0;
                _unstable = false;
            });
            Status(StatusCode.Ok, "Connected");
            ShowConnected(true);
            FetchApps();
            NpGuard("AirPlay start", NpStart); // an AirPlay failure must not drop the remote
        }

        private void SessionFrame(byte type, byte[] header, byte[] payload)
        {
            var session = _session;
            bool ok;
            string err;
            try
            {
                ok = session.Receive(type, header, payload);
                err = session.Error;
            }
            catch (Exception e)
            {
                // A message handler threw: treat it like a broken session.
                ok = false;
                err = e.Message;
            }
            if (ok) return;
            if (_session == session) Fail("session error: " + err, true);
            else Log("session error: " + err);
        }

        private static OpackDict SystemInfo(Credentials creds)
        {
            // _i: the first 12 hex digits of our pairing id, lower case.
            var id = new StringBuilder();
            foreach (byte b in creds.ClientId)
            {
                char c = (char)b;
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (hex && id.Length < 12) id.Append(char.ToLowerInvariant(c));
            }
            return Dict(
                "_bf", 0L,
                "_cf", 512L,
                "_clFl", 128L,
                "_i", id.ToString(),
                "_idsID", creds.ClientId,
                "_pubID", "02:51:53:59:53:00",
                "_sf", 256L,
                "_sv", "170.18",
                "model", "iPhone10,6",
                "name", PairSetup.DisplayName);
        }

        /// <summary>An ordered OPACK dictionary from key, value pairs.</summary>
        private static OpackDict Dict(params object[] keyValues)
        {
            var d = new OpackDict();
            for (int i = 0; i < keyValues.Length; i += 2) d[keyValues[i]] = keyValues[i + 1];
            return d;
        }

        private static uint LittleEndianUInt32(byte[] b) =>
            (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
    }
}
