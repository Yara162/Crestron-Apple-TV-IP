using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.AirPlay
{
    // Links, control-link requests, and the RTSP steps up to the data link.
    public sealed partial class AirPlayConnection
    {
        // ================================================================ links

        /// <summary>A TCP link; incoming bytes go through HAP once <see cref="Hap"/> is set, then to Consume.</summary>
        private sealed class Link : ITcpHandler
        {
            private readonly AirPlayConnection _owner;
            private readonly int _generation;
            public readonly string Name;
            public ITcpConnection Connection;
            public Hap Hap;
            public Action Connected;
            public Action<byte[]> Consume;

            public Link(AirPlayConnection owner, string name)
            {
                _owner = owner;
                _generation = owner._generation;
                Name = name;
            }

            public bool Current => _generation == _owner._generation;

            public void OnConnected() => Run(() =>
            {
                _owner.Log(Name + " link connected");
                Connected();
            });

            public void OnData(byte[] data) => Run(() => _owner.OnLinkData(this, data));

            public void OnClosed(string reason) => Run(() => _owner.Fail(Name + " link closed: " + reason, true));

            private void Run(Action action)
            {
                if (Current) _owner.Guard(Name + " link", action);
            }
        }

        private Link Open(string name, int port, Action onConnected, Action<byte[]> consume)
        {
            var l = new Link(this, name) { Connected = onConnected, Consume = consume };
            _links.Add(l);
            Log(string.Format(CultureInfo.InvariantCulture, "connecting {0} link to {1}:{2}", name, _options.Ip, port));
            ITcpConnection c = _tcp.Connect(_options.Ip, port, l);
            l.Connection = c;
            if (!l.Current) c.Close();
            return l;
        }

        private void OnLinkData(Link l, byte[] bytes)
        {
            byte[] plain = bytes;
            if (l.Hap != null)
            {
                try { plain = l.Hap.Receive(bytes); }
                catch (FormatException)
                {
                    Fail(l.Name + " link failed authentication", true);
                    return;
                }
            }
            if (plain.Length > 0) l.Consume(plain);
        }

        /// <summary>Sends on a link (sealed once HAP is on). False if the session failed meanwhile.</summary>
        private bool Write(Link l, byte[] plain)
        {
            int g = _generation;
            if (l == null || !l.Current || l.Connection == null) return false;
            byte[] bytes = l.Hap != null ? l.Hap.Seal(plain) : plain;
            try
            {
                l.Connection.Write(bytes);
            }
            catch (Exception e)
            {
                Fail(l.Name + " write failed: " + e.Message, true);
            }
            return g == _generation;
        }

        // ================================================================ control link

        private sealed class Request
        {
            public string Method, Uri, Protocol;
            public IList<KeyValuePair<string, string>> Headers;
            public byte[] Body;
            public Action<HttpMessage> OnReply;
        }

        private void OpenControl(Action onConnected)
        {
            _queue.Clear();
            _pending = null;
            _controlParser = new HttpParser();
            _control = Open("control", _options.Port, onConnected, OnControl);
        }

        private void SendRequest(string method, string uri, string protocol,
            IList<KeyValuePair<string, string>> headers, byte[] body, Action<HttpMessage> onReply)
        {
            _queue.Enqueue(new Request { Method = method, Uri = uri, Protocol = protocol, Headers = headers, Body = body, OnReply = onReply });
            if (_pending == null) NextRequest();
        }

        private void NextRequest()
        {
            if (_queue.Count == 0) return;
            var r = _queue.Dequeue();
            _pending = r;
            if (!Write(_control, Http.Request(r.Method, r.Uri, r.Protocol, r.Headers, r.Body))) return;
            Cancel(ref _requestTimer);
            _requestTimer = Later(RequestTimeout, "request timeout", () =>
            {
                if (_pending == r) Fail("no reply to " + r.Method + " " + r.Uri, true);
            });
        }

        private void OnControl(byte[] plain)
        {
            int g = _generation;
            _controlParser.Push(plain);
            while (g == _generation)
            {
                HttpMessage msg;
                try
                {
                    if (!_controlParser.TryNext(out msg)) return;
                }
                catch (FormatException e)
                {
                    Fail("control link: " + e.Message, true);
                    return;
                }
                var r = _pending;
                if (r == null)
                {
                    Log("unexpected message on control link: " + msg.Start);
                    continue;
                }
                _pending = null;
                Cancel(ref _requestTimer);
                // Each reply is handled in a callback of its own.
                Later(TimeSpan.Zero, r.Method + " " + r.Uri + " reply", () =>
                {
                    int rg = _generation;
                    r.OnReply(msg);
                    if (rg == _generation && _pending == null) NextRequest();
                });
            }
        }

        private void PostTlv(string path, byte[] body, Action<byte[]> onBody)
        {
            SendRequest("POST", path, "HTTP/1.1", PairHeaders, body, msg =>
            {
                if (msg.Code != 200)
                {
                    // A refused pair-verify means pairing again; anything else may pass.
                    Fail(path + " answered " + msg.Code.ToString(CultureInfo.InvariantCulture), path != "/pair-verify");
                    return;
                }
                onBody(msg.Body);
            });
        }

        // ================================================================ RTSP session

        private void Rtsp(string method, string uri, BplistDict body, Action<BplistDict> onReply)
        {
            var headers = new List<KeyValuePair<string, string>>
            {
                H("CSeq", _cseq.ToString(CultureInfo.InvariantCulture)), H("DACP-ID", _dacpId),
                H("Active-Remote", _activeRemote), H("Client-Instance", _dacpId),
            };
            _cseq++;
            byte[] bytes = null;
            if (body != null)
            {
                headers.Add(H("Content-Type", "application/x-apple-binary-plist"));
                bytes = Bplist.Encode(body);
            }
            SendRequest(method, uri ?? _uri, "RTSP/1.0", headers, bytes, msg =>
            {
                if (msg.Code != 200)
                {
                    Fail(method + " answered " + msg.Code.ToString(CultureInfo.InvariantCulture), true);
                    return;
                }
                BplistDict plist = null;
                if (msg.Body.Length > 0)
                {
                    try { plist = Bplist.Decode(msg.Body) as BplistDict; }
                    catch (FormatException)
                    {
                        Fail(method + " reply is not a plist", true);
                        return;
                    }
                }
                onReply(plist ?? new BplistDict());
            });
        }

        private uint RandomU32()
        {
            byte[] b = _random.Bytes(4);
            return (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
        }

        private ulong RandomU64()
        {
            byte[] b = _random.Bytes(8);
            ulong v = 0;
            for (int i = 7; i >= 0; i--) v = (v << 8) | b[i];
            return v;
        }

        private string HexId(int n)
        {
            var sb = new StringBuilder(n * 2);
            foreach (byte x in _random.Bytes(n)) sb.Append(x.ToString("X2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>A MAC-style device id derived from the pairing id, stable per pairing.</summary>
        internal static string DeviceId(byte[] clientId)
        {
            var h = new StringBuilder();
            foreach (byte c in clientId)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (hex) h.Append(char.ToUpperInvariant((char)c));
            }
            string s = (h + "000000000000").Substring(0, 10);
            return "02:" + s.Substring(0, 2) + ":" + s.Substring(2, 2) + ":" + s.Substring(4, 2) + ":"
                + s.Substring(6, 2) + ":" + s.Substring(8, 2);
        }

        private static int? PortOf(object v)
        {
            long n;
            if (v is long l) n = l;
            else if (v is int i) n = i;
            else return null;
            return n > 0 && n <= 65535 ? (int?)n : null;
        }

        private void StartRtsp()
        {
            _state = AirPlayState.Setup;
            string local = _control?.Connection?.LocalAddress;
            if (string.IsNullOrEmpty(local))
            {
                Fail("no local address on the control link", true);
                return;
            }
            _cseq = 0;
            string sessionId = RandomU32().ToString(CultureInfo.InvariantCulture);
            _dacpId = HexId(8);
            _activeRemote = RandomU32().ToString(CultureInfo.InvariantCulture);
            _uri = "rtsp://" + local + "/" + sessionId;
            string deviceId = DeviceId(_creds.ClientId);

            // Keys in the order plistlib writes them (sorted).
            var body = new BplistDict();
            body.Set("deviceID", deviceId);
            body.Set("isRemoteControlOnly", true);
            body.Set("macAddress", deviceId);
            body.Set("model", "iPhone10,6");
            body.Set("name", Name);
            body.Set("osBuildVersion", "18G82");
            body.Set("osName", "iPhone OS");
            body.Set("osVersion", "14.7.1");
            body.Set("sessionUUID", Mrp.Uuid(_random));
            body.Set("sourceVersion", "550.10");
            body.Set("timingProtocol", "None");

            Rtsp("SETUP", null, body, reply =>
            {
                int? port = PortOf(reply.Get("eventPort"));
                if (port == null)
                {
                    Fail("SETUP gave no event port", true);
                    return;
                }
                // The receiver opens that channel's logic: read/write infos are swapped.
                byte[][] keys = _verifier.Derive("Events-Salt", "Events-Read-Encryption-Key", "Events-Write-Encryption-Key");
                var parser = new HttpParser();
                Link events = null;
                events = Open("events", port.Value, () =>
                {
                    events.Hap = new Hap(keys[0], keys[1]);
                    Rtsp("RECORD", null, null, _ => SetupData());
                }, plain => OnEventLink(events, parser, plain));
            });
        }

        private void SetupData()
        {
            ulong seed = RandomU64() & SeedMask;
            var stream = new BplistDict();
            stream.Set("channelID", Mrp.Uuid(_random));
            stream.Set("clientTypeUUID", ClientTypeUuid);
            stream.Set("clientUUID", Mrp.Uuid(_random));
            stream.Set("controlType", 2L);
            stream.Set("seed", (long)seed);
            stream.Set("type", 130L);
            stream.Set("wantsDedicatedSocket", true);
            var body = new BplistDict();
            body.Set("streams", new BplistArray { stream });

            Rtsp("SETUP", null, body, reply =>
            {
                var streams = reply.Get("streams") as BplistArray;
                var s = streams != null && streams.Count > 0 ? streams[0] as BplistDict : null;
                int? port = PortOf(s?.Get("dataPort"));
                if (port == null)
                {
                    Fail("SETUP gave no data port", true);
                    return;
                }
                byte[][] keys = _verifier.Derive("DataStream-Salt" + seed.ToString(CultureInfo.InvariantCulture),
                    "DataStream-Output-Encryption-Key", "DataStream-Input-Encryption-Key");
                _reader = new DataStreamReader();
                _sendSeqno = 0x100000000UL + RandomU32();
                Link data = null;
                data = Open("data", port.Value, () =>
                {
                    data.Hap = new Hap(keys[0], keys[1]);
                    _data = data;
                    StartMrp();
                }, OnData);
            });
        }
    }
}
