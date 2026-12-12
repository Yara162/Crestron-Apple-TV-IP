using System;
using System.Collections.Generic;
using System.Text;

namespace AppleTvIp.Core.AirPlay
{
    // The event link and the data link with its MRP startup and feedback.
    public sealed partial class AirPlayConnection
    {
        // ================================================================ event link

        /// <summary>Requests the Apple TV sends on the event link are answered with 200.</summary>
        private void OnEventLink(Link l, HttpParser parser, byte[] plain)
        {
            int g = _generation;
            parser.Push(plain);
            while (g == _generation)
            {
                HttpMessage msg;
                try
                {
                    if (!parser.TryNext(out msg)) return;
                }
                catch (FormatException e)
                {
                    Fail("events link: " + e.Message, true);
                    return;
                }
                if (msg.Method == null) continue;
                Log("event link: " + msg.Start);
                var headers = new List<KeyValuePair<string, string>> { H("Content-Length", "0"), H("Audio-Latency", "0") };
                if (msg.Headers.TryGetValue("server", out var server)) headers.Add(H("Server", server));
                if (msg.Headers.TryGetValue("cseq", out var cseq)) headers.Add(H("CSeq", cseq));
                Write(l, Http.Response(msg.Protocol, 200, "OK", headers));
            }
        }

        // ================================================================ data link and MRP

        private void OnData(byte[] plain)
        {
            int g = _generation;
            _reader.Push(plain);
            while (g == _generation)
            {
                DataFrame f;
                try
                {
                    if (!_reader.TryNext(out f)) return;
                }
                catch (FormatException e)
                {
                    Fail("data link: " + e.Message, true);
                    return;
                }
                if (f.Type == "sync" && !Write(_data, DataStream.EncodeReply(f.Seqno))) return;
                byte[] payload = f.Payload;
                // Unpack and handle each frame in a callback of its own.
                Later(TimeSpan.Zero, "data frame", () =>
                {
                    int fg = _generation;
                    foreach (byte[] raw in DataStream.Protobufs(payload))
                    {
                        if (fg != _generation) return;
                        OnProtobuf(raw);
                    }
                });
            }
        }

        private bool SendRaw(byte[] protobuf) =>
            Write(_data, DataStream.EncodeSync(_sendSeqno, new List<byte[]> { protobuf }));

        private void StartMrp()
        {
            _awaitingDeviceInfo = true;
            Log("data link up, sending device info");
            string clientId = Encoding.UTF8.GetString(_creds.ClientId);
            if (!SendRaw(Mrp.DeviceInfo(Name, clientId, null, Mrp.Uuid(_random)))) return;
            _deviceInfoTimer = Later(RequestTimeout, "device info timeout", () =>
            {
                if (_awaitingDeviceInfo) Fail("no device info from the Apple TV", true);
            });
        }

        private void OnProtobuf(byte[] raw)
        {
            int g = _generation;
            if (_awaitingDeviceInfo && Mrp.TypeOf(raw) == Mrp.Type.DeviceInfo)
            {
                _awaitingDeviceInfo = false;
                Cancel(ref _deviceInfoTimer);
                if (!SendRaw(Mrp.SetConnectionState())) return;
                if (!SendRaw(Mrp.ClientUpdatesConfig(null, Mrp.Uuid(_random)))) return;
                _state = AirPlayState.Ready;
                Log("Now Playing session ready");
                Feedback();
                Emit("ready", e => e.OnReady());
                if (g != _generation) return;
                Emit("now playing", e => e.OnNowPlaying(_model.Current()));
                return;
            }
            if (_model.Handle(raw) && _state == AirPlayState.Ready)
                Emit("now playing", e => e.OnNowPlaying(_model.Current()));
        }

        private void Feedback()
        {
            _feedbackTimer = Later(FeedbackInterval, "feedback", () =>
            {
                _feedbackTimer = null;
                if (_state != AirPlayState.Ready) return;
                int g = _generation;
                Rtsp("POST", "/feedback", null, _ => { });
                if (g == _generation) Feedback();
            });
        }
    }
}
