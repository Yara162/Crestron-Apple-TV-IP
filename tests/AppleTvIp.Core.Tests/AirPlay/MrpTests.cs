using System.Text.Json;
using System.Text.RegularExpressions;
using AppleTvIp.Core.AirPlay;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Tests.Fakes;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.AirPlay;

public class MrpTests
{
    private static string Uid(int n) => $"00000000-0000-0000-0000-{n:D12}";

    private static string Pb(string kind) =>
        Vectors.Load("protobuf").First(v => v.GetProperty("kind").GetString() == kind).GetProperty("packed").GetString();

    private static JsonElement[] Capture() => Vectors.Load("mrp_capture");

    private static byte[] Raw(JsonElement v) => Vectors.Bytes(v, "packed");

    [Fact]
    public void DeviceInfo_matches_pyatvs_device_information()
    {
        Assert.Equal(Pb("device_info"),
            Hex.Encode(Mrp.DeviceInfo("The Q-SYS IP Plugin", "0a0b0c0d-1111-2222-3333-444455556666", Uid(1))));
    }

    [Fact]
    public void Startup_messages_match_pyatv()
    {
        Assert.Equal(Pb("connection_state"), Hex.Encode(Mrp.SetConnectionState(Uid(3))));
        Assert.Equal(Pb("updates_config"), Hex.Encode(Mrp.ClientUpdatesConfig(Uid(4))));
    }

    [Fact]
    public void Commands_match_pyatv()
    {
        Assert.Equal(Pb("seek"), Hex.Encode(Mrp.Seek(42.5, Uid(2))));
        Assert.Equal(Pb("repeat_all"), Hex.Encode(Mrp.SetRepeat(Mrp.Repeat.All, Uid(5))));
        Assert.Equal(Pb("shuffle_songs"), Hex.Encode(Mrp.SetShuffle(Mrp.Shuffle.Songs, Uid(6))));
        Assert.Equal(Pb("next"), Hex.Encode(Mrp.Command(Mrp.Cmd.Next, null, Uid(7))));
    }

    [Fact]
    public void Uuid_is_upper_case_8_4_4_4_12_hex()
    {
        var random = new QueueRandom(Enumerable.Range(0xA0, 16).Select(i => (byte)i).ToArray(), new byte[16]);
        string u = Mrp.Uuid(random);
        Assert.Matches("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", u);
        Assert.Equal("A0A1A2A3-A4A5-A6A7-A8A9-AAABACADAEAF", u);
        Assert.Equal("00000000-0000-0000-0000-000000000000", Mrp.Uuid(random));
    }

    [Fact]
    public void Builders_without_a_uid_use_a_random_upper_case_one()
    {
        var uid = Protobuf.Str(Protobuf.Decode(Mrp.Command(Mrp.Cmd.Next)), 85);
        Assert.Matches("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", uid);
    }

    [Fact]
    public void TypeOf_reads_the_message_type()
    {
        Assert.Equal(Mrp.Type.DeviceInfo, Mrp.TypeOf(Hex.Decode(Pb("device_info"))));
        Assert.Null(Mrp.TypeOf(new byte[] { 8 }));
    }

    private static void Check(string label, JsonElement e, NowPlaying np)
    {
        void S(string k, string got) => Assert.True(Str(e, k) == got, $"{label} {k}: want {Str(e, k)} got {got}");
        void I(string k, int? got) => Assert.True(Num(e, k) == got, $"{label} {k}: want {Num(e, k)} got {got}");
        void D(string k, double? got) => Assert.True(Dbl(e, k) == got, $"{label} {k}: want {Dbl(e, k)} got {got}");
        S("app", np.App); S("bundle", np.Bundle); S("title", np.Title); S("artist", np.Artist);
        S("album", np.Album); S("genre", np.Genre); S("series", np.Series);
        I("state", np.State); I("repeat_mode", np.RepeatMode); I("shuffle_mode", np.ShuffleMode);
        D("duration", np.Duration); D("elapsed", np.Elapsed); D("timestamp", np.Timestamp); D("rate", np.Rate);
        var can = e.GetProperty("can");
        Assert.True(can.GetProperty("toggle").GetBoolean() == np.CanToggle, label + " can.toggle");
        Assert.True(can.GetProperty("next").GetBoolean() == np.CanNext, label + " can.next");
        Assert.True(can.GetProperty("previous").GetBoolean() == np.CanPrevious, label + " can.previous");
        Assert.True(can.GetProperty("seek").GetBoolean() == np.CanSeek, label + " can.seek");
        Assert.True(can.GetProperty("repeat").GetBoolean() == np.CanRepeat, label + " can.repeat");
        Assert.True(can.GetProperty("shuffle").GetBoolean() == np.CanShuffle, label + " can.shuffle");
    }

    private static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;
    private static int? Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetInt32() : null;
    private static double? Dbl(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDouble() : null;

    [Fact]
    public void The_captured_message_sequence_follows_pyatvs_PlayerStateManager()
    {
        var s = new PlayerState();
        int i = 0;
        foreach (var v in Capture())
        {
            i++;
            Assert.True(s.Handle(Raw(v)), $"message {i} handled");
            Check($"message {i} ({v.GetProperty("name").GetString()})", v.GetProperty("expect"), s.Current());
        }
        Assert.Equal(28, i);
    }

    [Fact]
    public void The_Plex_step_shows_the_paused_episode()
    {
        var s = new PlayerState();
        foreach (var v in Capture().Take(11)) s.Handle(Raw(v));
        var np = s.Current();
        Assert.Equal("Plex", np.App);
        Assert.Equal("What It Takes", np.Title);
        Assert.Equal("Succession", np.Artist);
        Assert.Equal(Mrp.State.Paused, np.State);
        Assert.Equal(3527.84, np.Duration);
    }

    [Fact]
    public void Music_Set_State_decodes_with_a_6_KB_blob()
    {
        var s = new PlayerState();
        Assert.True(s.Handle(Hex.Decode(Pb("set_state"))));
        // Not active until SET_NOW_PLAYING_CLIENT names com.apple.TVMusic.
        Assert.Null(s.Current().Title);
        Assert.True(s.ItemCount("com.apple.TVMusic", "Music") >= 1);
    }

    [Fact]
    public void Unknown_and_malformed_messages_are_ignored()
    {
        var s = new PlayerState();
        Assert.False(s.Handle(Hex.Decode(Pb("device_info"))));
        Assert.False(s.Handle(new byte[] { 8 }));
        Assert.False(s.Handle(null));
        Assert.False(s.Handle(new byte[0]));
        // known type with a wrong-wire-type payload and truncated body must not throw
        Assert.True(s.Handle(new byte[] { 0x08, 0x04, 0x4a, 0x01, 0xff }));
        Assert.False(s.Handle(new byte[] { 0x08, 0x04, 0x4a, 0x10, 0x01 }));
        Assert.True(s.Handle(Protobuf.Encode(new[]
        {
            new ProtoItem(1, ProtoKind.Varint, 4L),
            new ProtoItem(9, ProtoKind.Msg, new[] { new ProtoItem(3, ProtoKind.Varint, 1L), new ProtoItem(2, ProtoKind.Varint, 7L) }),
        })));
        Assert.Null(s.Current().Title);
    }

    [Fact]
    public void Position_advances_with_the_rate_only_while_playing()
    {
        var np = new NowPlaying { Timestamp = 1000, Elapsed = 10, Rate = 1, State = Mrp.State.Playing };
        Assert.Equal(15.5, Mrp.Position(np, Mrp.CocoaEpoch + 1005.5));
        np.State = Mrp.State.Paused;
        Assert.Equal(10, Mrp.Position(np, Mrp.CocoaEpoch + 1005.5));
        Assert.Null(Mrp.Position(new NowPlaying { Elapsed = 3 }, 0));
    }

    [Fact]
    public void Switching_to_an_app_without_metadata_blanks_the_fields()
    {
        var s = new PlayerState();
        foreach (var v in Capture().Take(11)) s.Handle(Raw(v));
        Assert.Equal("What It Takes", s.Current().Title);

        const string bundle = "com.example.bare";
        var client = new[] { new ProtoItem(2, ProtoKind.String, bundle), new ProtoItem(7, ProtoKind.String, "Bare") };
        byte[] Msg(int type, int ext, IList<ProtoItem> inner) => Protobuf.Encode(new[]
        {
            new ProtoItem(1, ProtoKind.Varint, (long)type), new ProtoItem(ext, ProtoKind.Msg, inner),
        });

        Assert.True(s.Handle(Msg(Mrp.Type.SetNowPlayingClient, 50, new[] { new ProtoItem(1, ProtoKind.Msg, client) })));
        var path = new[]
        {
            new ProtoItem(2, ProtoKind.Msg, client),
            new ProtoItem(3, ProtoKind.Msg, new[] { new ProtoItem(1, ProtoKind.String, Mrp.DefaultPlayer) }),
        };
        Assert.True(s.Handle(Msg(Mrp.Type.SetState, 9, new[]
        {
            new ProtoItem(6, ProtoKind.Varint, (long)Mrp.State.Playing),
            new ProtoItem(9, ProtoKind.Msg, path),
        })));

        var np = s.Current();
        Assert.Equal("Bare", np.App);
        Assert.Equal(bundle, np.Bundle);
        Assert.Equal(Mrp.State.Playing, np.State);
        Assert.Null(np.Title);
        Assert.Null(np.Artist);
        Assert.Null(np.Album);
        Assert.Null(np.Duration);
        Assert.Null(np.Elapsed);
        Assert.Null(np.Timestamp);
        Assert.Null(Mrp.Position(np, 1e9));
    }
}
