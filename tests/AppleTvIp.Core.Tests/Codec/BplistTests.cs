using System.Buffers.Binary;
using System.Text.Json;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests.Codec;

public class BplistTests
{
    private static JsonElement Vector(string kind) => Vectors.Load("bplist").First(v => v.GetProperty("kind").GetString() == kind);

    public static IEnumerable<object[]> AllCases => Vectors.Load("bplist").Select(v => new object[] { v });
    public static IEnumerable<object[]> InsertCases =>
        Vectors.Load("bplist").Where(v => v.GetProperty("kind").GetString() == "insert").Select(v => new object[] { v });

    [Fact]
    public void Plistlib_values_of_every_size_decode()
    {
        var x = (BplistDict)Bplist.Decode(Vectors.Bytes(Vector("misc"), "packed"));
        var a = (BplistArray)x.Get("a");
        Assert.Equal(new object[] { 0L, 255L, 256L, 65536L, 4294967296L, -1L, 1.5, true, false }, a.ToArray());
        Assert.Equal(19L, ((BplistDict)x.Get("b")).Get("k19"));
        Assert.Equal(Enumerable.Repeat((byte)'x', 20).ToArray(), x.Get("c"));
        Assert.Equal(new string('y', 300), x.Get("d"));
    }

    [Fact]
    public void Plistlib_values_of_every_size_encode_byte_identically()
    {
        var b = new BplistDict();
        for (int k = 0; k < 20; k++) b.Add(new KeyValuePair<string, object>("k" + k, (long)k));
        var root = new BplistDict
        {
            new("a", new BplistArray { 0L, 255L, 256L, 65536L, 4294967296L, -1L, 1.5, true, false }),
            new("b", b),
            new("c", Enumerable.Repeat((byte)'x', 20).ToArray()),
            new("d", new string('y', 300)),
        };
        Assert.Equal(Hex.Encode(Vectors.Bytes(Vector("misc"), "packed")), Hex.Encode(Bplist.Encode(root)));
    }

    [Theory, MemberData(nameof(AllCases))]
    public void Decode_then_encode_is_byte_identical(JsonElement v)
    {
        var packed = Vectors.Bytes(v, "packed");
        Assert.Equal(Hex.Encode(packed), Hex.Encode(Bplist.Encode(Bplist.Decode(packed))));
    }

    [Theory, MemberData(nameof(InsertCases))]
    public void Insert_payload_archive_gives_the_text(JsonElement v)
    {
        var archive = Bplist.Decode(Vectors.Bytes(v, "packed"));
        Assert.Equal(v.GetProperty("text").GetString(),
            Bplist.ArchiveGet(archive, "textOperations", "keyboardOutput", "insertionText"));
        Assert.Equal(Vectors.Bytes(v, "session"),
            Bplist.ArchiveGet(archive, "textOperations", "targetSessionUUID", "NS.uuidbytes"));
    }

    [Fact]
    public void ArchiveGet_returns_null_for_a_missing_path() =>
        Assert.Null(Bplist.ArchiveGet(Bplist.Decode(Vectors.Bytes(Vector("clear"), "packed")), "nope", "nothing"));

    [Fact]
    public void Decode_rejects_garbage_truncation_and_bad_offsets()
    {
        Assert.Throws<FormatException>(() => Bplist.Decode("not a plist"u8.ToArray()));
        var packed = Vectors.Bytes(Vectors.Load("bplist")[0], "packed");
        Assert.Throws<FormatException>(() => Bplist.Decode(packed.Take(packed.Length - 40).ToArray()));
        var bad = (byte[])packed.Clone();
        BinaryPrimitives.WriteUInt64BigEndian(bad.AsSpan(bad.Length - 8), (ulong)packed.Length + 100);
        Assert.Throws<FormatException>(() => Bplist.Decode(bad));
    }

    [Fact]
    public void Every_truncation_throws()
    {
        var packed = Vectors.Bytes(Vector("misc"), "packed");
        for (int p = 0; p < packed.Length; p++)
            Assert.Throws<FormatException>(() => Bplist.Decode(packed.Take(p).ToArray()));
    }

    [Fact]
    public void Self_referencing_container_throws_instead_of_overflowing_the_stack()
    {
        // A one-element array whose element is itself (object 0 refers to object 0).
        var data = "bplist00"u8.ToArray().Concat(new byte[] { 0xA1, 0x00, 0x08 })
            .Concat(new byte[] { 0, 0, 0, 0, 0, 0, 1, 1 })
            .Concat(BE(1)).Concat(BE(0)).Concat(BE(10)).ToArray();
        Assert.Throws<FormatException>(() => Bplist.Decode(data));
    }

    private static byte[] BE(ulong v) { var b = new byte[8]; BinaryPrimitives.WriteUInt64BigEndian(b, v); return b; }

    [Fact]
    public void Non_ascii_text_round_trips_as_utf16()
    {
        const string text = "Beyoncé – Café ✓ 🎵";
        var packed = Bplist.Encode(new BplistDict { new("t", text) });
        Assert.Equal(text, ((BplistDict)Bplist.Decode(packed)).Get("t"));
    }

    [Fact]
    public void Uid_round_trips()
    {
        var packed = Bplist.Encode(new BplistArray { new BplistUid(5), new BplistUid(300) });
        var a = (BplistArray)Bplist.Decode(packed);
        Assert.Equal(5, ((BplistUid)a[0]).Value);
        Assert.Equal(300, ((BplistUid)a[1]).Value);
    }
}
