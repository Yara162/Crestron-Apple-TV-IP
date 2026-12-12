using System;
using System.Collections.Generic;
using System.Text;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.AirPlay
{
    /// <summary>
    /// MRP (Media Remote Protocol) messages over the AirPlay 2 data stream, ported from
    /// src/airplay/mrp.lua (pyatv 0.18.0 messages.py). Field numbers are from pyatv's .proto files.
    /// </summary>
    public static class Mrp
    {
        public static class Type
        {
            public const int SendCommand = 1, SetState = 4, DeviceInfo = 15, ClientUpdatesConfig = 16,
                SetConnectionState = 38, SetNowPlayingClient = 46, SetNowPlayingPlayer = 47,
                RemoveClient = 53, RemovePlayer = 54, UpdateClient = 55, UpdateContentItem = 56,
                SetDefaultSupportedCommands = 72;
        }

        public static class Cmd
        {
            public const int Toggle = 3, Next = 5, Previous = 6, Seek = 45, ChangeRepeat = 46, ChangeShuffle = 47;
        }

        public static class State
        {
            public const int Playing = 1, Paused = 2, Stopped = 3, Interrupted = 4, Seeking = 5;
        }

        public static class Repeat { public const int Off = 1, One = 2, All = 3; }

        public static class Shuffle { public const int Off = 1, Albums = 2, Songs = 3; }

        public const string DefaultPlayer = "MediaRemote-DefaultPlayer";

        /// <summary>Unix time of 2001-01-01, the MRP timestamp origin.</summary>
        public const double CocoaEpoch = 978307200;

        /// <summary>Message type to the field number of its extension in ProtocolMessage; -1 if unknown.</summary>
        internal static int ExtensionField(int type)
        {
            switch (type)
            {
                case Type.SendCommand: return 6;
                case Type.SetState: return 9;
                case Type.DeviceInfo: return 20;
                case Type.ClientUpdatesConfig: return 21;
                case Type.SetConnectionState: return 42;
                case Type.SetNowPlayingClient: return 50;
                case Type.SetNowPlayingPlayer: return 51;
                case Type.RemoveClient: return 57;
                case Type.RemovePlayer: return 58;
                case Type.UpdateClient: return 59;
                case Type.UpdateContentItem: return 60;
                case Type.SetDefaultSupportedCommands: return 75;
                default: return -1;
            }
        }

        public static string Uuid(IRandomSource random)
        {
            byte[] b = random.Bytes(16);
            var sb = new StringBuilder();
            foreach (byte x in b) sb.Append(x.ToString("X2"));
            string h = sb.ToString();
            return h.Substring(0, 8) + "-" + h.Substring(8, 4) + "-" + h.Substring(12, 4) + "-" + h.Substring(16, 4) + "-" + h.Substring(20);
        }

        private static ProtoItem V(int f, long v) => new ProtoItem(f, ProtoKind.Varint, v);
        private static ProtoItem B(int f, bool v) => new ProtoItem(f, ProtoKind.Varint, v);
        private static ProtoItem S(int f, string v) => new ProtoItem(f, ProtoKind.String, v);

        // identifier (field 2) marks a request whose reply carries it back, as pyatv's send_and_receive does.
        // The uniqueIdentifier is a random GUID (upper-case 8-4-4-4-12) when msgUid is null.
        private static byte[] Message(int type, IList<ProtoItem> inner, string msgUid, string identifier)
        {
            var items = new List<ProtoItem> { V(1, type) };
            if (identifier != null) items.Add(S(2, identifier));
            items.Add(V(4, 0));
            items.Add(S(85, msgUid ?? Guid.NewGuid().ToString().ToUpperInvariant()));
            items.Add(new ProtoItem(ExtensionField(type), ProtoKind.Msg, inner));
            return Protobuf.Encode(items);
        }

        /// <summary>pyatv messages.device_information with its default InfoSettings (an iPhone running the TV Remote app), and our name.</summary>
        public static byte[] DeviceInfo(string name, string deviceUid, string msgUid = null, string identifier = null)
        {
            return Message(Type.DeviceInfo, new List<ProtoItem>
            {
                S(1, deviceUid), S(2, name), S(3, "iPhone"),
                S(4, "18G82"), S(5, "com.apple.TVRemote"), S(6, "344.28"),
                V(7, 1), V(8, 108), B(9, true), B(10, true),
                S(12, "com.apple.TVMusic"), B(13, true), B(14, true),
                B(15, true), V(17, 2), V(21, 1), V(22, 1),
            }, msgUid, identifier);
        }

        public static byte[] SetConnectionState(string msgUid = null) =>
            Message(Type.SetConnectionState, new List<ProtoItem> { V(1, 2) }, msgUid, null); // Connected

        public static byte[] ClientUpdatesConfig(string msgUid = null, string identifier = null) =>
            Message(Type.ClientUpdatesConfig, new List<ProtoItem> { B(1, true), B(2, false), B(3, true), B(4, true), B(5, true) }, msgUid, identifier);

        /// <summary>options: CommandOptions fields as encode items, or null.</summary>
        public static byte[] Command(int cmd, IList<ProtoItem> options = null, string msgUid = null)
        {
            var inner = new List<ProtoItem> { V(1, cmd) };
            if (options != null) inner.Add(new ProtoItem(2, ProtoKind.Msg, options));
            return Message(Type.SendCommand, inner, msgUid, null);
        }

        public static byte[] Seek(double seconds, string msgUid = null) =>
            Command(Cmd.Seek, new List<ProtoItem> { new ProtoItem(9, ProtoKind.Double, seconds) }, msgUid);

        /// <summary>mode: a Repeat value (pyatv messages.repeat, sendOptions 0).</summary>
        public static byte[] SetRepeat(int mode, string msgUid = null) =>
            Command(Cmd.ChangeRepeat, new List<ProtoItem> { V(10, mode), V(17, 0) }, msgUid);

        /// <summary>mode: a Shuffle value (pyatv messages.shuffle).</summary>
        public static byte[] SetShuffle(int mode, string msgUid = null) =>
            Command(Cmd.ChangeShuffle, new List<ProtoItem> { V(11, mode), V(17, 0) }, msgUid);

        /// <summary>The type of an encoded ProtocolMessage, or null.</summary>
        public static int? TypeOf(byte[] raw)
        {
            try
            {
                long? t = Protobuf.Int(Protobuf.Decode(raw), 1);
                return t.HasValue && t.Value >= 0 && t.Value <= int.MaxValue ? (int?)t.Value : null;
            }
            catch (FormatException) { return null; }
        }

        /// <summary>pyatv MrpMetadata.position: elapsed time advanced by the playback rate since the timestamp, while playing.</summary>
        public static double? Position(NowPlaying np, double nowUnix)
        {
            if (!np.Timestamp.HasValue || np.Timestamp.Value == 0) return null;
            double elapsed = np.Elapsed ?? 0;
            if (np.State == State.Playing && np.Rate.HasValue && np.Rate.Value != 0)
                elapsed += np.Rate.Value * (nowUnix - CocoaEpoch - np.Timestamp.Value);
            return elapsed;
        }
    }
}
