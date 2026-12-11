using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;

namespace AppleTvIp.Core.Tests.Companion;

public class KeyboardTests
{
    private static readonly byte[] SessionId = Enumerable.Repeat((byte)7, 16).ToArray();

    // An Apple-style input archive with the given current text.
    private static byte[] Archive(string text)
    {
        BplistDict D(params (string, object)[] kv)
        {
            var d = new BplistDict();
            foreach (var (k, v) in kv) d.Add(new KeyValuePair<string, object>(k, v));
            return d;
        }
        var objects = new BplistArray();
        objects.AddRange(new object[]
        {
            "$null", SessionId,
            D(("docSt", new BplistUid(3))),
            D(("contextBeforeInput", new BplistUid(4))), text,
        });
        return Bplist.Encode(D(
            ("$version", 100000L), ("$archiver", "RTIKeyedArchiver"),
            ("$top", D(("sessionUUID", new BplistUid(1)), ("documentState", new BplistUid(2)))),
            ("$objects", objects)));
    }

    /// <summary>
    /// A fake Apple TV on the far end of a loopback: answers _tiStop/_tiStart at once and applies
    /// _tiC events to its own text, the way the Apple TV's field would change.
    /// </summary>
    private sealed class FakeField
    {
        public string Text;
        public readonly bool Focused;
        public readonly List<string> Requests = new();
        public int Events;
        public readonly Session Ours;
        private readonly Session _theirs;
        private readonly List<byte[]> _toTheirs = new(), _toOurs = new();

        public FakeField(bool focused, string text)
        {
            Focused = focused; Text = text;
            byte[] Key(char c) { var k = new byte[32]; k[0] = (byte)c; return k; }
            Ours = new Session(Key('A'), Key('B'), f => _toTheirs.Add(f));
            _theirs = new Session(Key('B'), Key('A'), f => _toOurs.Add(f));
            _theirs.OnMessage = OnTheirs;
        }

        private void OnTheirs(OpackDict m)
        {
            string name = (string)m["_i"];
            long t = (long)m["_t"];
            if (t == 2)
            {
                Requests.Add(name);
                var reply = new OpackDict { ["_x"] = m["_x"], ["_t"] = 3L };
                var c = new OpackDict();
                if (name == "_tiStart" && Focused) c["_tiD"] = Archive(Text);
                reply["_c"] = c;
                _theirs.Send(reply);
            }
            else if (t == 1)
            {
                Assert.Equal("_tiC", name);
                Events++;
                var a = Bplist.Decode((byte[])((OpackDict)m["_c"])["_tiD"]);
                if (Bplist.ArchiveGet(a, "textOperations", "textToAssert") != null) Text = "";
                if (Bplist.ArchiveGet(a, "textOperations", "keyboardOutput", "insertionText") is string ins) Text += ins;
            }
        }

        private static void Deliver(List<byte[]> list, Session to)
        {
            while (list.Count > 0)
            {
                var f = list[0]; list.RemoveAt(0);
                var r = new FrameReader();
                r.Push(f);
                Assert.True(r.TryNext(out var type, out var header, out var payload));
                Assert.True(to.Receive(type, header, payload));
            }
        }

        public (string Result, string Err) Run(KeyboardOp op, string arg)
        {
            string result = null, err = null;
            Keyboard.Run(Ours, op, arg, (t, e) => { result = t; err = e; });
            for (int i = 0; i < 10; i++) { Deliver(_toTheirs, _theirs); Deliver(_toOurs, Ours); }
            return (result, err);
        }
    }

    [Fact]
    public void Append_adds_to_the_fields_current_text()
    {
        var s = new FakeField(true, "Pl");
        Assert.Equal(("Plex", null), s.Run(KeyboardOp.Append, "ex"));
        Assert.Equal("Plex", s.Text);
        Assert.Equal("_tiStop,_tiStart", string.Join(",", s.Requests));
    }

    [Fact]
    public void Set_replaces_clear_empties_backspace_drops_one_character()
    {
        var s = new FakeField(true, "old");
        Assert.Equal(("café", null), s.Run(KeyboardOp.Set, "café")); Assert.Equal("café", s.Text);
        Assert.Equal(("caf", null), s.Run(KeyboardOp.Backspace, null)); Assert.Equal("caf", s.Text);
        Assert.Equal(("", null), s.Run(KeyboardOp.Clear, null)); Assert.Equal("", s.Text);
    }

    [Fact]
    public void No_text_field_sends_nothing()
    {
        var s = new FakeField(false, "");
        Assert.Equal((null, "no text field"), s.Run(KeyboardOp.Append, "x"));
        Assert.Equal(0, s.Events);
    }

    [Fact]
    public void Payloads_and_state_match_the_vectors()
    {
        foreach (var v in Vectors.Load("bplist"))
        {
            string kind = v.GetProperty("kind").GetString()!;
            if (kind == "clear")
                Assert.Equal(Vectors.Bytes(v, "packed"), Keyboard.ClearPayload(Vectors.Bytes(v, "session")));
            else if (kind == "insert")
            {
                string text = v.GetProperty("text").GetString()!;
                byte[] session = Vectors.Bytes(v, "session");
                byte[] packed = Vectors.Bytes(v, "packed");
                Assert.Equal(packed, Keyboard.InsertPayload(session, text));
                var a = Bplist.Decode(packed);
                Assert.Equal(text, Bplist.ArchiveGet(a, "textOperations", "keyboardOutput", "insertionText"));
                Assert.Equal(session, Bplist.ArchiveGet(a, "textOperations", "targetSessionUUID", "NS.uuidbytes"));
            }
            else if (kind == "archive")
            {
                Assert.True(Keyboard.ReadState(Vectors.Bytes(v, "packed"), out var uuid, out var text));
                Assert.Equal(Vectors.Bytes(v, "session"), uuid);
                Assert.Equal(v.GetProperty("text").GetString(), text);
                Assert.Equal("Plex seaérch", text);
            }
        }
    }

    [Fact]
    public void ReadState_rejects_garbage()
    {
        Assert.False(Keyboard.ReadState(new byte[] { 1, 2, 3 }, out _, out _));
    }

    [Fact]
    public void Backspace_removes_one_whole_character()
    {
        Assert.Equal("caf", Keyboard.DropLastChar("café"));
        Assert.Equal("tea ", Keyboard.DropLastChar("tea ☕"));
        Assert.Equal("", Keyboard.DropLastChar("a"));
        Assert.Equal("", Keyboard.DropLastChar(""));
    }

    [Fact]
    public void Backspace_keeps_surrogate_pairs_whole()
    {
        Assert.Equal("a", Keyboard.DropLastChar("a🎵"));
    }
}
