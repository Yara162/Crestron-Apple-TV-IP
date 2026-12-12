using System;
using System.Globalization;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Net;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Controller
{
    // Discovery (mDNS), the TCP connection and incoming frames.
    public sealed partial class AppleTvController
    {
        private const string MulticastAddress = "224.0.0.251";

        private sealed class Target
        {
            public string Ip;
            public int Port;
            public string Name;
        }

        private IUdpEndpoint _udp;
        private ushort _mdnsId;
        private Action _discovered;
        private Target _found;

        private ITcpConnection _connection;
        private SocketHandler _handler;
        private FrameReader _reader;
        private Action _onConnected;

        // ------------------------------------------------------------ discovery

        /// <summary>Lower case, with a curly apostrophe made straight, so "Yara\u2019s TV" matches "Yara's TV".</summary>
        private static string NormalizeName(string name) => (name ?? "").ToLowerInvariant().Replace('\u2019', '\'');

        private string MdnsTarget() => _ipAddress != "" ? _ipAddress : MulticastAddress;

        /// <summary>
        /// Asks for the Companion service up to 4 times, 1.5 s apart (to the IP if set, else
        /// multicast), then reports "Apple TV not found" and tries again 15 s later. Runs
        /// <paramref name="next"/> once the Apple TV answers with its port.
        /// </summary>
        private void Discover(Action next)
        {
            _state = State.Discovering;
            _discovered = next;
            _found = null;
            Status(StatusCode.Initializing, "Discovering…");
            if (_udp == null)
            {
                _udp = _udpFactory.Open((fromIp, data) => Guard("mDNS", () => OnMdns(fromIp, data)));
            }
            byte[] id = _random.Bytes(2);
            _mdnsId = (ushort)(id[0] | (id[1] << 8));
            string target = MdnsTarget();
            int tries = 0;
            Action ask = null;
            ask = () =>
            {
                if (_state != State.Discovering) return;
                tries++;
                if (tries > DiscoveryTries)
                {
                    Status(StatusCode.NotPresent, "Apple TV not found");
                    _state = State.Idle;
                    After(NotFoundRetry, "discovery", () => Discover(next));
                    return;
                }
                Log("mDNS query to " + target);
                _udp.Send(target, _mdnsPort, Mdns.Query(_mdnsId, new[] { Mdns.Service }));
                After(DiscoveryInterval, "discovery", ask);
            };
            ask();
        }

        private void OnMdns(string fromIp, byte[] data)
        {
            if (_state != State.Discovering) return;
            System.Collections.Generic.List<CompanionService> services;
            try
            {
                services = Mdns.Services(Mdns.Parse(data));
            }
            catch (Exception)
            {
                return; // not a packet we understand (any device may answer)
            }
            bool byIp = _ipAddress != "";
            string want = NormalizeName(_deviceName);
            foreach (var svc in services)
            {
                string ip = svc.Ip ?? fromIp;
                // With an IP set, the Apple TV at that address is the one, whatever its name;
                // without one, the device name picks it (blank: the first).
                bool match = byIp
                    ? ip == _ipAddress || fromIp == _ipAddress
                    : want == "" || NormalizeName(svc.Name) == want;
                if (!match) continue;
                if (svc.Port.HasValue)
                {
                    Log(string.Format(CultureInfo.InvariantCulture, "found {0} at {1}:{2}", svc.Name, ip, svc.Port.Value));
                    _found = new Target { Ip = ip, Port = svc.Port.Value, Name = svc.Name };
                    if (byIp)
                    {
                        _deviceName = svc.Name;
                        ToView("DeviceName", v => v.DeviceName(svc.Name));
                    }
                    _discovered();
                    return;
                }
                // Ask for the SRV record of this instance.
                try
                {
                    _udp.Send(MdnsTarget(), _mdnsPort, Mdns.Query(_mdnsId, new[] { svc.FullName }, Mdns.Type.Srv));
                }
                catch (ArgumentException e)
                {
                    Log("mDNS: cannot ask for " + svc.FullName + ": " + e.Message);
                }
            }
        }

        // ------------------------------------------------------------ connection

        /// <summary>Receives one connection's events; those of a replaced connection are ignored.</summary>
        private sealed class SocketHandler : ITcpHandler
        {
            private readonly AppleTvController _owner;

            public SocketHandler(AppleTvController owner) { _owner = owner; }

            public void OnConnected() => _owner.Guard("TCP connect", () =>
            {
                if (_owner._handler == this) _owner.OnSocketConnected();
            });

            public void OnData(byte[] data) => _owner.Guard("TCP data", () =>
            {
                if (_owner._handler == this) _owner.OnSocketData(this, data);
            });

            public void OnClosed(string reason) => _owner.Guard("TCP close", () =>
            {
                if (_owner._handler == this) _owner.OnSocketClosed(reason);
            });
        }

        private void Connect(Action onConnected)
        {
            CloseSocket();
            _reader = new FrameReader();
            _onConnected = onConnected;
            var handler = new SocketHandler(this);
            _handler = handler;
            Log(string.Format(CultureInfo.InvariantCulture, "connecting to {0}:{1}", _found.Ip, _found.Port));
            var connection = _tcp.Connect(_found.Ip, _found.Port, handler);
            if (_handler == handler) _connection = connection;
            else connection.Close();
        }

        private void CloseSocket()
        {
            _handler = null;
            if (_connection == null) return;
            var old = _connection;
            _connection = null;
            try { old.Close(); }
            catch (Exception e) { Log("TCP close failed: " + e.Message); }
        }

        private void Write(byte[] bytes)
        {
            if (_connection == null) return;
            try { _connection.Write(bytes); }
            catch (Exception e) { Log("write failed: " + e.Message); }
        }

        private void OnSocketConnected()
        {
            Log("TCP connected");
            _onConnected();
        }

        private void OnSocketData(SocketHandler handler, byte[] data)
        {
            var reader = _reader;
            reader.Push(data);
            while (_handler == handler && reader.TryNext(out byte type, out byte[] header, out byte[] payload))
            {
                HandleFrame(type, header, payload);
            }
        }

        private void OnSocketClosed(string reason)
        {
            Log("TCP closed: " + reason);
            if (_state == State.Pairing)
            {
                EndPairing();
                Fail("Pairing interrupted", false);
                Status(StatusCode.Fault, "Pairing interrupted; press Pair to try again");
                FallBackLater();
            }
            else
            {
                Fail("Connection lost", true);
            }
        }

        private void HandleFrame(byte type, byte[] header, byte[] payload)
        {
            if (_state == State.Pairing) PairFrame(type, payload);
            else if (_state == State.Verifying) VerifyFrame(type, payload);
            else if (_session != null) SessionFrame(type, header, payload);
        }

        /// <summary>The OPACK dictionary in a pairing frame, or null.</summary>
        private static OpackDict DecodeAuth(byte[] payload)
        {
            try
            {
                return Opack.Decode(payload, out _) as OpackDict;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The pairing state (TLV 6) of a pairing message, or null.</summary>
        private static int? AuthState(OpackDict msg)
        {
            if (!(msg["_pd"] is byte[] pd)) return null;
            try
            {
                var items = Tlv8.Decode(pd);
                return items.TryGetValue(Tlv8Type.State, out var s) && s.Length > 0 ? s[0] : (int?)null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static string StateText(int? state) =>
            state.HasValue ? state.Value.ToString(CultureInfo.InvariantCulture) : "nil";
    }
}
