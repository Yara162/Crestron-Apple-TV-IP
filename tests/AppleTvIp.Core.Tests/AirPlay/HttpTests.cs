using System.Text;
using AppleTvIp.Core.AirPlay;

namespace AppleTvIp.Core.Tests.AirPlay;

public class HttpTests
{
    private static KeyValuePair<string, string> H(string k, string v) => new KeyValuePair<string, string>(k, v);
    private static byte[] B(string s) => Encoding.GetEncoding(28591).GetBytes(s);
    private static string S(byte[] b) => Encoding.GetEncoding(28591).GetString(b);

    [Fact]
    public void Request_is_formatted_like_pyatvs_format_message()
    {
        var bytes = Http.Request("POST", "/pair-setup", "HTTP/1.1", new List<KeyValuePair<string, string>>
        {
            H("User-Agent", "AirPlay/320.20"), H("Connection", "keep-alive"),
            H("X-Apple-HKP", "3"), H("Content-Type", "application/octet-stream"),
        }, new byte[] { 0, 1, 0, 6, 1, 1 });
        Assert.Equal("POST /pair-setup HTTP/1.1\r\nContent-Length: 6\r\nUser-Agent: AirPlay/320.20\r\n"
            + "Connection: keep-alive\r\nX-Apple-HKP: 3\r\nContent-Type: application/octet-stream\r\n\r\n\0\u0001\0\u0006\u0001\u0001", S(bytes));
    }

    [Fact]
    public void Request_without_a_body_has_no_Content_Length_and_the_default_User_Agent()
    {
        Assert.Equal("RECORD rtsp://10.0.0.2/42 RTSP/1.0\r\nUser-Agent: AirPlay/550.10\r\nCSeq: 1\r\n\r\n",
            S(Http.Request("RECORD", "rtsp://10.0.0.2/42", "RTSP/1.0", new[] { H("CSeq", "1") }, null)));
    }

    [Fact]
    public void Parser_waits_for_the_whole_body_then_splits_messages()
    {
        var p = new HttpParser();
        var a = B("RTSP/1.0 200 OK\r\nCSeq: 3\r\nContent-Length: 4\r\nServer: AirTunes\r\n\r\nbody");
        var b = B("POST /command RTSP/1.0\r\nCSeq: 7\r\n\r\n");
        p.Push(a.Take(30).ToArray());
        Assert.False(p.TryNext(out _));
        p.Push(a.Skip(30).Take(a.Length - 31).ToArray());
        Assert.False(p.TryNext(out _));
        p.Push(a.Skip(a.Length - 1).Concat(b).ToArray());
        Assert.True(p.TryNext(out var m));
        Assert.Equal(200, m.Code); Assert.Equal("RTSP/1.0", m.Protocol); Assert.Equal("OK", m.Reason);
        Assert.Equal("3", m.Headers["cseq"]); Assert.Equal("body", S(m.Body));
        Assert.True(p.TryNext(out var r));
        Assert.Equal("POST", r.Method); Assert.Equal("/command", r.Path); Assert.Equal("7", r.Headers["cseq"]);
        Assert.Empty(r.Body);
        Assert.False(p.TryNext(out _));
    }

    [Fact]
    public void Response_for_the_event_channel()
    {
        Assert.Equal("RTSP/1.0 200 OK\r\nContent-Length: 0\r\nCSeq: 7\r\n\r\n",
            S(Http.Response("RTSP/1.0", 200, "OK", new[] { H("Content-Length", "0"), H("CSeq", "7") })));
    }

    [Fact]
    public void A_bad_first_line_is_an_error()
    {
        var p = new HttpParser();
        p.Push(B("hello\r\n\r\n"));
        Assert.Throws<FormatException>(() => p.TryNext(out _));
    }

    [Theory]
    [InlineData("1048577")]
    [InlineData("99999999999999999999")]
    [InlineData("-1")]
    [InlineData("abc")]
    public void Oversized_or_bad_content_length_throws(string len)
    {
        var p = new HttpParser();
        p.Push(B("RTSP/1.0 200 OK\r\nContent-Length: " + len + "\r\n\r\n"));
        Assert.Throws<FormatException>(() => p.TryNext(out _));
    }

    [Fact]
    public void Header_without_terminator_over_64k_throws()
    {
        var p = new HttpParser();
        p.Push(new byte[70000]);
        Assert.Throws<FormatException>(() => p.TryNext(out _));
    }

    [Fact]
    public void Binary_body_round_trips()
    {
        var body = new byte[] { 0xff, 0, 13, 10, 13, 10, 0x80 };
        var p = new HttpParser();
        p.Push(Http.Request("POST", "/x", "RTSP/1.0", null, body));
        Assert.True(p.TryNext(out var m));
        Assert.Equal(body, m.Body);
    }
}
