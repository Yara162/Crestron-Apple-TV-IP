using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AppleTvIp.Core.AirPlay
{
    /// <summary>
    /// HTTP/RTSP messages on AirPlay 2 connections, formatted like pyatv's support/http.py
    /// (_format_message) and parsed incrementally. Port of src/airplay/http.lua.
    /// </summary>
    public static class Http
    {
        public const string UserAgent = "AirPlay/550.10";

        /// <summary>
        /// Request line, User-Agent (unless given), Content-Length (only with a body), then the
        /// given headers in order.
        /// </summary>
        public static byte[] Request(string method, string uri, string protocol,
            IList<KeyValuePair<string, string>> headers, byte[] body)
        {
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(uri).Append(' ').Append(protocol);
            bool hasUa = false;
            if (headers != null)
                foreach (var h in headers)
                    if (string.Equals(h.Key, "user-agent", StringComparison.OrdinalIgnoreCase)) hasUa = true;
            if (!hasUa) sb.Append("\r\nUser-Agent: ").Append(UserAgent);
            if (body != null && body.Length > 0)
                sb.Append("\r\nContent-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture));
            AppendHeaders(sb, headers);
            sb.Append("\r\n\r\n");
            byte[] head = Encoding.UTF8.GetBytes(sb.ToString());
            if (body == null || body.Length == 0) return head;
            var all = new byte[head.Length + body.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(body, 0, all, head.Length, body.Length);
            return all;
        }

        /// <summary>Response without a body.</summary>
        public static byte[] Response(string protocol, int code, string reason,
            IList<KeyValuePair<string, string>> headers)
        {
            var sb = new StringBuilder();
            sb.Append(protocol).Append(' ').Append(code.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason);
            AppendHeaders(sb, headers);
            sb.Append("\r\n\r\n");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static void AppendHeaders(StringBuilder sb, IList<KeyValuePair<string, string>> headers)
        {
            if (headers == null) return;
            foreach (var h in headers) sb.Append("\r\n").Append(h.Key).Append(": ").Append(h.Value);
        }
    }

    public sealed class HttpMessage
    {
        public string Start, Protocol, Reason, Method, Path;
        public int Code;
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public byte[] Body = new byte[0];
    }

    /// <summary>Incremental parser: Push bytes, then TryNext until false.</summary>
    public sealed class HttpParser
    {
        private const int MaxHeader = 65536;
        private const int MaxBody = 1024 * 1024;

        private static readonly Regex ResponseLine =
            new Regex(@"^([A-Z]+/[0-9.]+) ([0-9]+) ?(.*)$", RegexOptions.CultureInvariant);
        private static readonly Regex RequestLine =
            new Regex(@"^([A-Z_]+) (\S+) ([A-Z]+/[0-9.]+)$", RegexOptions.CultureInvariant);

        private byte[] _buf = new byte[1024];
        private int _len;

        public void Push(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            if (_len + bytes.Length > _buf.Length)
            {
                int size = Math.Max(_buf.Length * 2, _len + bytes.Length);
                Array.Resize(ref _buf, size);
            }
            Buffer.BlockCopy(bytes, 0, _buf, _len, bytes.Length);
            _len += bytes.Length;
        }

        public bool TryNext(out HttpMessage message)
        {
            message = null;
            int stop = IndexOfHeaderEnd();
            if (stop < 0)
            {
                if (_len > MaxHeader) throw new FormatException("http: header too long");
                return false;
            }
            if (stop > MaxHeader) throw new FormatException("http: header too long");

            string head = Encoding.UTF8.GetString(_buf, 0, stop);
            var msg = new HttpMessage();
            string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            msg.Start = lines[0];
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c <= 0) continue;
                msg.Headers[lines[i].Substring(0, c).ToLowerInvariant()] = lines[i].Substring(c + 1).Trim();
            }

            long clen = 0;
            string clv;
            if (msg.Headers.TryGetValue("content-length", out clv))
            {
                if (!long.TryParse(clv, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out clen) || clen < 0)
                    throw new FormatException("http: bad Content-Length");
                if (clen > MaxBody) throw new FormatException("http: Content-Length too large");
            }

            Match m = ResponseLine.Match(msg.Start);
            if (m.Success)
            {
                int code;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out code))
                    throw new FormatException("http: bad first line: " + msg.Start);
                msg.Protocol = m.Groups[1].Value;
                msg.Code = code;
                msg.Reason = m.Groups[3].Value;
            }
            else
            {
                m = RequestLine.Match(msg.Start);
                if (!m.Success) throw new FormatException("http: bad first line: " + msg.Start);
                msg.Method = m.Groups[1].Value;
                msg.Path = m.Groups[2].Value;
                msg.Protocol = m.Groups[3].Value;
            }

            int bodyStart = stop + 4;
            int len = (int)clen;
            if (_len < bodyStart + len) return false;
            msg.Body = new byte[len];
            Buffer.BlockCopy(_buf, bodyStart, msg.Body, 0, len);
            int rest = _len - bodyStart - len;
            Buffer.BlockCopy(_buf, bodyStart + len, _buf, 0, rest);
            _len = rest;
            message = msg;
            return true;
        }

        private int IndexOfHeaderEnd()
        {
            for (int i = 0; i + 3 < _len; i++)
                if (_buf[i] == 13 && _buf[i + 1] == 10 && _buf[i + 2] == 13 && _buf[i + 3] == 10) return i;
            return -1;
        }
    }
}
