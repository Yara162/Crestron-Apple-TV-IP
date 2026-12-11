using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Codec;

public class ProtobufTests
{
    private static byte[] V(string kind) =>
        Vectors.Bytes(Vectors.Load("protobuf").First(v => v.GetProperty("kind").GetString() == kind), "packed");

    private static List<ProtoItem> Header(int type, string uid) => new()
    {
        new ProtoItem(1, ProtoKind.Varint, (long)type),
        new ProtoItem(4, ProtoKind.Varint, 0L),
        new ProtoItem(85, ProtoKind.String, uid),
    };

    private static List<ProtoItem> With(List<ProtoItem> items, params ProtoItem[] extra) { items.AddRange(extra); return items; }

    [Fact]
    public void Varint_encodes_small_multi_byte_and_negative_values()
    {
        Assert.Equal(new byte[] { 0 }, Protobuf.Varint(0));
        Assert.Equal(new byte[] { 127 }, Protobuf.Varint(127));
        Assert.Equal(new byte[] { 172, 2 }, Protobuf.Varint(300));
        Assert.Equal(10, Protobuf.Varint(-1).Length);
        Assert.Equal(-1L, Protobuf.ReadVarint(Protobuf.Varint(-1), 0, out int next));
        Assert.Equal(10, next);
    }

    [Fact]
    public void Seek_to_position_encodes_byte_identical_to_pyatv() =>
        Assert.Equal(Hex.Encode(V("seek")), Hex.Encode(Protobuf.Encode(With(Header(1, "00000000-0000-0000-0000-000000000002"),
            new ProtoItem(6, ProtoKind.Msg, new List<ProtoItem>
            {
                new(1, ProtoKind.Varint, 45L),
                new(2, ProtoKind.Msg, new List<ProtoItem> { new(9, ProtoKind.Double, 42.5) }),
            })))));

    [Fact]
    public void Set_connection_state_encodes_byte_identical_to_pyatv() =>
        Assert.Equal(Hex.Encode(V("connection_state")), Hex.Encode(Protobuf.Encode(With(Header(38, "00000000-0000-0000-0000-000000000003"),
            new ProtoItem(42, ProtoKind.Msg, new List<ProtoItem> { new(1, ProtoKind.Varint, 2L) })))));

    [Fact]
    public void Client_updates_config_encodes_byte_identical_to_pyatv() =>
        Assert.Equal(Hex.Encode(V("updates_config")), Hex.Encode(Protobuf.Encode(With(Header(16, "00000000-0000-0000-0000-000000000004"),
            new ProtoItem(21, ProtoKind.Msg, new List<ProtoItem>
            {
                new(1, ProtoKind.Varint, true), new(2, ProtoKind.Varint, false), new(3, ProtoKind.Varint, true),
                new(4, ProtoKind.Varint, true), new(5, ProtoKind.Varint, true),
            })))));

    [Fact]
    public void Decode_reads_the_seek_command_back()
    {
        var f = Protobuf.Decode(V("seek"));
        Assert.Equal(1L, Protobuf.Int(f, 1));
        Assert.Equal("00000000-0000-0000-0000-000000000002", Protobuf.Str(f, 85));
        var cmd = Protobuf.Msg(f, 6);
        Assert.Equal(45L, Protobuf.Int(cmd, 1));
        Assert.Equal(42.5, Protobuf.Double(Protobuf.Msg(cmd, 2), 9));
    }

    [Fact]
    public void Decode_reads_the_device_info_message()
    {
        var f = Protobuf.Decode(V("device_info"));
        Assert.Equal(15L, Protobuf.Int(f, 1));
        var d = Protobuf.Msg(f, 20);
        Assert.Equal("0a0b0c0d-1111-2222-3333-444455556666", Protobuf.Str(d, 1));
        Assert.Equal("The Q-SYS IP Plugin", Protobuf.Str(d, 2));
        Assert.Equal("18G82", Protobuf.Str(d, 4));
        Assert.True(Protobuf.Bool(d, 9));
        Assert.Equal(108L, Protobuf.Int(d, 8));
    }

    [Fact]
    public void Decode_reads_a_Music_SET_STATE_with_a_6_KB_blob()
    {
        var f = Protobuf.Decode(V("set_state"));
        Assert.Equal(4L, Protobuf.Int(f, 1));
        var s = Protobuf.Msg(f, 9);
        Assert.Equal("Music", Protobuf.Str(s, 5));
        Assert.Equal(1L, Protobuf.Int(s, 6));
        var cmds = Protobuf.All(Protobuf.Msg(s, 2), 1);
        Assert.Equal(6, cmds.Count);
        var seen = cmds.Select(raw => Protobuf.Decode((byte[])raw)).ToDictionary(c => Protobuf.Int(c, 1)!.Value);
        Assert.True(Protobuf.Bool(seen[45], 2));
        Assert.False(Protobuf.Bool(seen[18], 2));
        Assert.Equal(3L, Protobuf.Int(seen[47], 11));
        Assert.Equal(1L, Protobuf.Int(seen[46], 10));
        var item = Protobuf.Decode((byte[])Protobuf.All(Protobuf.Msg(s, 3), 2)[0]);
        Assert.Equal("T9SWJRMan::rL5cNctRi", Protobuf.Str(item, 1));
        var md = Protobuf.Msg(item, 2);
        Assert.Equal("Acid Pogo (feat. Sofiloud)", Protobuf.Str(md, 1));
        Assert.Equal("Acid Pogo (feat. Sofiloud) - Single", Protobuf.Str(md, 6));
        Assert.Equal("Steve Aoki & Reinier Zonneveld", Protobuf.Str(md, 7));
        Assert.Equal("Techno", Protobuf.Str(md, 36));
        Assert.Equal(122.32394557823129, Protobuf.Double(md, 14));
        Assert.Equal(29.698187047, Protobuf.Double(md, 35));
        Assert.Equal(1.0f, Protobuf.Float(md, 39));
        Assert.Equal(818387898.642222, Protobuf.Double(md, 74));
        var path = Protobuf.Msg(s, 9);
        Assert.Equal("com.apple.TVMusic", Protobuf.Str(Protobuf.Msg(path, 2), 2));
        Assert.Equal("Music", Protobuf.Str(Protobuf.Msg(path, 3), 1));
    }

    [Fact]
    public void Helpers_return_null_for_missing_or_wrong_typed_fields()
    {
        var f = Protobuf.Decode(V("seek"));
        Assert.Null(Protobuf.Str(f, 99));
        Assert.Null(Protobuf.Int(f, 85));
        Assert.Null(Protobuf.Double(f, 1));
        Assert.Null(Protobuf.Msg(f, 1));
        Assert.Empty(Protobuf.All(f, 99));
    }

    [Theory]
    [InlineData(new byte[] { 8 })]
    [InlineData(new byte[] { 10, 5, (byte)'a', (byte)'b' })]
    [InlineData(new byte[] { 9, (byte)'a', (byte)'b', (byte)'c' })]
    [InlineData(new byte[] { 11 })]
    [InlineData(new byte[] { 0, 0 })]
    [InlineData(new byte[] { 10, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1 })]
    public void Decode_rejects_truncated_or_unsupported_input(byte[] data) =>
        Assert.Throws<FormatException>(() => Protobuf.Decode(data));

    [Fact]
    public void Every_truncation_of_device_info_throws()
    {
        var data = V("device_info");
        // A prefix that ends exactly between top-level fields is a valid shorter message.
        var boundaries = new HashSet<int> { 0 };
        int pos = 0;
        while (pos < data.Length)
        {
            long key = Protobuf.ReadVarint(data, pos, out pos);
            int wire = (int)(key & 7);
            if (wire == 0) Protobuf.ReadVarint(data, pos, out pos);
            else if (wire == 2) { long size = Protobuf.ReadVarint(data, pos, out pos); pos += (int)size; }
            else pos += wire == 1 ? 8 : 4;
            boundaries.Add(pos);
        }
        for (int p = 1; p < data.Length; p++)
        {
            var prefix = data.Take(p).ToArray();
            if (boundaries.Contains(p)) Protobuf.Decode(prefix);
            else Assert.Throws<FormatException>(() => Protobuf.Decode(prefix));
        }
    }

    [Fact]
    public void Non_ascii_text_round_trips_as_utf8()
    {
        const string text = "Beyoncé – Café ✓";
        var f = Protobuf.Decode(Protobuf.Encode(new[] { new ProtoItem(1, ProtoKind.String, text) }));
        Assert.Equal(text, Protobuf.Str(f, 1));
    }
}
