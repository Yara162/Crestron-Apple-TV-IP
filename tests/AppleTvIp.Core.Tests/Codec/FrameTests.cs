using System.Text;
using AppleTvIp.Core.Codec;

namespace AppleTvIp.Core.Tests.Codec;

public class FrameTests
{
    [Fact]
    public void Header_is_type_then_3_byte_big_endian_length()
    {
        Assert.Equal(new byte[] { 8, 0x12, 0x34, 0x56 }, Frame.Header(8, 0x123456));
        Assert.Equal(new byte[] { 3, 0, 0, 0 }, Frame.Header(FrameType.PsStart, 0));
    }

    [Fact]
    public void Header_rejects_length_over_0xFFFFFF() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Frame.Header(8, 0x1000000));

    [Fact]
    public void Frame_type_constants_match_pyatv()
    {
        Assert.Equal(3, FrameType.PsStart); Assert.Equal(4, FrameType.PsNext);
        Assert.Equal(5, FrameType.PvStart); Assert.Equal(6, FrameType.PvNext);
        Assert.Equal(8, FrameType.EOpack); Assert.Equal(1, FrameType.Noop);
        Assert.Equal(7, FrameType.UOpack); Assert.Equal(9, FrameType.POpack);
    }

    private static readonly (byte Type, byte[] Payload)[] Frames =
    {
        (3, Array.Empty<byte>()),
        (8, Encoding.ASCII.GetBytes("hello")),
        (6, Encoding.ASCII.GetBytes(new string('x', 300))),
    };

    private static readonly byte[] Stream = Frames.SelectMany(f => Frame.Header(f.Type, f.Payload.Length).Concat(f.Payload)).ToArray();

    private static List<(byte, byte[], byte[])> Drain(FrameReader r)
    {
        var got = new List<(byte, byte[], byte[])>();
        while (r.TryNext(out byte t, out byte[] h, out byte[] p)) got.Add((t, h, p));
        return got;
    }

    private static void Check(List<(byte Type, byte[] Header, byte[] Payload)> got)
    {
        Assert.Equal(Frames.Length, got.Count);
        for (int i = 0; i < Frames.Length; i++)
        {
            Assert.Equal(Frames[i].Type, got[i].Type);
            Assert.Equal(Frame.Header(Frames[i].Type, Frames[i].Payload.Length), got[i].Header);
            Assert.Equal(Frames[i].Payload, got[i].Payload);
        }
    }

    [Fact]
    public void All_frames_pushed_at_once()
    {
        var r = new FrameReader();
        r.Push(Stream);
        Check(Drain(r));
    }

    [Fact]
    public void One_byte_at_a_time()
    {
        var r = new FrameReader();
        var got = new List<(byte, byte[], byte[])>();
        foreach (byte b in Stream) { r.Push(new[] { b }); got.AddRange(Drain(r)); }
        Check(got);
    }

    [Fact]
    public void Split_at_every_offset()
    {
        for (int cut = 0; cut <= Stream.Length; cut++)
        {
            var r = new FrameReader();
            var got = new List<(byte, byte[], byte[])>();
            r.Push(Stream.Take(cut).ToArray()); got.AddRange(Drain(r));
            r.Push(Stream.Skip(cut).ToArray()); got.AddRange(Drain(r));
            Check(got);
        }
    }

    [Fact]
    public void Partial_header_yields_nothing_until_completed()
    {
        var r = new FrameReader();
        r.Push(new byte[] { 8, 0 });
        Assert.False(r.TryNext(out _, out _, out _));
        r.Push(new byte[] { 0, 2, (byte)'a', (byte)'b' });
        Assert.True(r.TryNext(out byte t, out _, out byte[] p));
        Assert.Equal(8, t); Assert.Equal("ab"u8.ToArray(), p);
        Assert.False(r.TryNext(out _, out _, out _));
    }

    [Fact]
    public void Buffered_reports_bytes_waiting()
    {
        var r = new FrameReader();
        r.Push(new byte[] { 8, 0, 0, 5, (byte)'a', (byte)'b', (byte)'c' });
        Assert.False(r.TryNext(out _, out _, out _));
        Assert.Equal(7, r.Buffered);
    }

    [Fact]
    public void Many_frames_through_one_reader_keep_buffer_small()
    {
        var r = new FrameReader();
        for (int i = 0; i < 10000; i++)
        {
            r.Push(Stream);
            Assert.Equal(3, Drain(r).Count);
        }
        Assert.Equal(0, r.Buffered);
    }
}
