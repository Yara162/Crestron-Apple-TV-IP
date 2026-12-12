using System;
using System.Collections.Generic;
using AppleTvIp.Core.Codec;

namespace AppleTvIp.Core.AirPlay
{
    /// <summary>
    /// The now-playing model, ported from pyatv 0.18.0 player_state.py as src/airplay/mrp.lua keeps it:
    /// the active client comes from SET_NOW_PLAYING_CLIENT; its active player from
    /// SET_NOW_PLAYING_PLAYER, or else its "MediaRemote-DefaultPlayer". A Paused player reports
    /// Paused only when it has a queue item, and Playing is refined by the playback rate.
    /// </summary>
    public sealed class PlayerState
    {
        private sealed class Item
        {
            public string Id;
            public ProtoFields Md;
        }

        private sealed class Client
        {
            public string Bundle, Name;
            public Player Active;
            public readonly Dictionary<string, Player> Players = new Dictionary<string, Player>();
            public List<ProtoFields> Commands = new List<ProtoFields>();
        }

        private sealed class Player
        {
            public Client Client;
            public string Id, Name;
            public long? State;
            public List<ProtoFields> Commands = new List<ProtoFields>();
            public List<Item> Items = new List<Item>();
            public long Location;
        }

        private readonly Dictionary<string, Client> _clients = new Dictionary<string, Client>();
        private Client _active;

        /// <summary>Number of queue items held for a client's player (test hook).</summary>
        internal int ItemCount(string bundle, string playerId) =>
            _clients.TryGetValue(bundle, out var c) && c.Players.TryGetValue(playerId, out var p) ? p.Items.Count : -1;

        private static readonly ProtoFields Empty = new ProtoFields();

        private static ProtoFields M(ProtoFields f, int n) => Protobuf.Msg(f, n) ?? Empty;

        private static ProtoFields DecodeOrEmpty(object raw)
        {
            try { return raw is byte[] b ? Protobuf.Decode(b) : Empty; }
            catch (FormatException) { return Empty; }
        }

        private Client GetClient(ProtoFields fields)
        {
            string bundle = Protobuf.Str(fields, 2) ?? "";
            if (!_clients.TryGetValue(bundle, out var c))
            {
                c = new Client { Bundle = bundle };
                _clients[bundle] = c;
            }
            string name = Protobuf.Str(fields, 7);
            if (!string.IsNullOrEmpty(name)) c.Name = name;
            return c;
        }

        private static Player GetPlayer(Client c, ProtoFields fields)
        {
            string id = Protobuf.Str(fields, 1) ?? "";
            if (!c.Players.TryGetValue(id, out var p))
            {
                p = new Player { Client = c, Id = id };
                c.Players[id] = p;
            }
            string name = Protobuf.Str(fields, 2);
            if (!string.IsNullOrEmpty(name)) p.Name = name;
            return p;
        }

        private Player PlayerOf(ProtoFields path) => GetPlayer(GetClient(M(path, 2)), M(path, 3));

        private static Player ActivePlayer(Client c) =>
            c.Active ?? (c.Players.TryGetValue(Mrp.DefaultPlayer, out var p) ? p : new Player { Client = c, Id = "" });

        private static List<ProtoFields> Commands(ProtoFields sc)
        {
            var list = new List<ProtoFields>();
            foreach (object raw in Protobuf.All(sc, 1)) list.Add(DecodeOrEmpty(raw));
            return list;
        }

        private static List<Item> Items(List<object> rawList)
        {
            var list = new List<Item>();
            foreach (object raw in rawList)
            {
                var f = DecodeOrEmpty(raw);
                list.Add(new Item { Id = Protobuf.Str(f, 1), Md = Protobuf.Msg(f, 2) ?? new ProtoFields() });
            }
            return list;
        }

        /// <summary>True if the message is one the model follows. Never throws.</summary>
        public bool Handle(byte[] raw)
        {
            try
            {
                if (raw == null) return false;
                var f = Protobuf.Decode(raw);
                long? type = Protobuf.Int(f, 1);
                if (!type.HasValue || type.Value < 0 || type.Value > int.MaxValue) return false;
                int t = (int)type.Value;
                switch (t)
                {
                    case Mrp.Type.SetState:
                    case Mrp.Type.UpdateContentItem:
                    case Mrp.Type.SetNowPlayingClient:
                    case Mrp.Type.SetNowPlayingPlayer:
                    case Mrp.Type.RemoveClient:
                    case Mrp.Type.RemovePlayer:
                    case Mrp.Type.SetDefaultSupportedCommands:
                    case Mrp.Type.UpdateClient:
                        Dispatch(t, M(f, Mrp.ExtensionField(t)));
                        return true;
                    default:
                        return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Dispatch(int type, ProtoFields m)
        {
            switch (type)
            {
                case Mrp.Type.SetState:
                    {
                        var p = PlayerOf(M(m, 9));
                        long? st = Protobuf.Int(m, 6);
                        if (st.HasValue) p.State = st;
                        var sc = Protobuf.Msg(m, 2);
                        if (sc != null) p.Commands = Commands(sc);
                        var q = Protobuf.Msg(m, 3);
                        if (q != null)
                        {
                            p.Items = Items(Protobuf.All(q, 2));
                            p.Location = Protobuf.Int(q, 1) ?? 0;
                        }
                        break;
                    }
                case Mrp.Type.UpdateContentItem:
                    {
                        var p = PlayerOf(M(m, 2));
                        foreach (var upd in Items(Protobuf.All(m, 1)))
                            foreach (var existing in p.Items)
                                if (upd.Id == existing.Id)
                                    foreach (var kv in upd.Md)
                                        if (kv.Value.Count > 0)
                                            existing.Md[kv.Key] = new List<object> { kv.Value[kv.Value.Count - 1] };
                        break;
                    }
                case Mrp.Type.SetNowPlayingClient:
                    _active = GetClient(M(m, 1));
                    break;
                case Mrp.Type.SetNowPlayingPlayer:
                    {
                        var path = M(m, 1);
                        var c = GetClient(M(path, 2));
                        c.Active = GetPlayer(c, M(path, 3));
                        break;
                    }
                case Mrp.Type.RemoveClient:
                    {
                        string bundle = Protobuf.Str(M(m, 1), 2) ?? "";
                        if (_clients.TryGetValue(bundle, out var c))
                        {
                            _clients.Remove(bundle);
                            if (c == _active) _active = null;
                        }
                        break;
                    }
                case Mrp.Type.RemovePlayer:
                    {
                        var p = PlayerOf(M(m, 1));
                        if (p.Id != "")
                        {
                            var c = p.Client;
                            c.Players.Remove(p.Id);
                            if (ActivePlayer(c).Id == p.Id) c.Active = null;
                        }
                        break;
                    }
                case Mrp.Type.SetDefaultSupportedCommands:
                    {
                        var c = GetClient(M(M(m, 9), 2));
                        c.Commands = Commands(M(m, 2));
                        break;
                    }
                case Mrp.Type.UpdateClient:
                    GetClient(M(m, 1));
                    break;
            }
        }

        private static ProtoFields CommandInfo(Player p, int cmd)
        {
            foreach (var list in new[] { p.Commands, p.Client.Commands })
                foreach (var info in list)
                    if (Protobuf.Int(info, 1) == cmd) return info;
            return null;
        }

        private static int? PlaybackState(Player p, ProtoFields md)
        {
            if (!p.State.HasValue) return null;
            long s = p.State.Value;
            if (s == Mrp.State.Paused) return md != null ? (int?)s : null;
            if (s != Mrp.State.Playing) return (int)s;
            float? rate = md != null ? Protobuf.Float(md, 39) : null;
            if (!rate.HasValue || rate.Value == 0 || Math.Abs((double)rate.Value - 1) <= 1e-9) return Mrp.State.Playing;
            return Mrp.State.Seeking;
        }

        public NowPlaying Current()
        {
            var c = _active;
            var p = c != null ? ActivePlayer(c) : new Player { Client = new Client { Bundle = "" }, Id = "" };
            Item item = p.Location >= 0 && p.Location < p.Items.Count ? p.Items[(int)p.Location] : null;
            ProtoFields md = item?.Md;
            bool Can(int cmd) => CommandInfo(p, cmd) is ProtoFields info && Protobuf.Bool(info, 2) == true;
            var rep = CommandInfo(p, Mrp.Cmd.ChangeRepeat);
            var shu = CommandInfo(p, Mrp.Cmd.ChangeShuffle);
            return new NowPlaying
            {
                App = c?.Name,
                Bundle = c?.Bundle,
                State = PlaybackState(p, md),
                Title = Protobuf.Str(md, 1),
                Artist = Protobuf.Str(md, 7),
                Album = Protobuf.Str(md, 6),
                Genre = Protobuf.Str(md, 36),
                Series = Protobuf.Str(md, 63),
                Duration = Protobuf.Double(md, 14),
                Elapsed = Protobuf.Double(md, 35),
                Timestamp = Protobuf.Double(md, 74),
                Rate = Protobuf.Float(md, 39),
                RepeatMode = rep != null ? (int?)Protobuf.Int(rep, 10) : null,
                ShuffleMode = shu != null ? (int?)Protobuf.Int(shu, 11) : null,
                CanToggle = Can(Mrp.Cmd.Toggle),
                CanNext = Can(Mrp.Cmd.Next),
                CanPrevious = Can(Mrp.Cmd.Previous),
                CanSeek = Can(Mrp.Cmd.Seek),
                CanRepeat = Can(Mrp.Cmd.ChangeRepeat),
                CanShuffle = Can(Mrp.Cmd.ChangeShuffle),
            };
        }
    }
}
